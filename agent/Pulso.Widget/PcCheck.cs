using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace Pulso.Widget;

/// <summary>One finding of «Revisión del PC»: ok, warn (it costs performance and is worth changing) or info (good to
/// know, your call); what it is, and where it is changed.</summary>
public sealed record CheckItem(string Status, string Title, string Text);

/// <summary>
/// «Revisión del PC»: the Windows and hardware settings that quietly cost performance, read once (nothing is changed:
/// each finding says where to change it). The widget reads what belongs to your session (the screens' refresh rate,
/// Game Mode) and the system's settings anyone may read (power plan, GPU scheduling, memory integrity); the agent says
/// how the graphics card is connected (PCIe link, Resizable BAR), which only NVML knows.
/// </summary>
public static partial class PcCheck
{
    private static readonly HttpClient Http = new(AgentPipe.Handler, disposeHandler: false) { BaseAddress = AgentPipe.Base, Timeout = TimeSpan.FromSeconds(8) };

    public static async Task<List<CheckItem>> Run(string? cpuName, string? gpuName)
    {
        var list = new List<CheckItem>();
        if (Program.Demo) return Demo();
        void Try(Func<IEnumerable<CheckItem>> check) { try { list.AddRange(check()); } catch { /* that check could not be read: left out */ } }
        Try(Screens);
        Try(() => Power(cpuName));
        Try(() => GameMode(cpuName));
        Try(() => Scheduling(gpuName));
        Try(MemoryIntegrity);
        Try(Recording);
        Try(() => ShaderCache(gpuName));
        Try(() => Utilities(System.Diagnostics.Process.GetProcesses().Select(p => { using (p) return p.ProcessName; }).ToList()));
        Try(PageFile);
        list.AddRange(await Gpu());
        // the ones to change first, then the ones to know, then what is fine
        return list.OrderBy(i => i.Status switch { "warn" => 0, "info" => 1, _ => 2 }).ToList();
    }

    /// <summary>A dual-CCD Ryzen X3D (7900X3D, 7950X3D, 9900X3D, 9950X3D): only one of its two halves has the V-Cache.</summary>
    public static bool DualCcdX3D(string? cpu) => cpu is not null && System.Text.RegularExpressions.Regex.IsMatch(cpu, @"\b[79]9[05]0X3D\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // ---------------------------------------------------------------- screens
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DevMode
    {
        public fixed char DeviceName[32];
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        public fixed char FormName[32];
        public ushort LogPixels;
        public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency, IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DisplayDevice
    {
        public uint Cb;
        public fixed char DeviceName[32];
        public fixed char DeviceString[128];
        public uint StateFlags;
        public fixed char DeviceId[128];
        public fixed char DeviceKey[128];
    }

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice dd, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumDisplaySettings(string device, int mode, ref DevMode dm);

    /// <summary>Each screen's refresh rate against the highest it offers at the same resolution (a 144 Hz monitor left
    /// at 60 is very common: Windows picks 60 for many monitors).</summary>
    private static unsafe IEnumerable<CheckItem> Screens()
    {
        var list = new List<CheckItem>();
        var n = 0;
        for (uint i = 0; i < 16; i++)
        {
            var dd = new DisplayDevice { Cb = (uint)sizeof(DisplayDevice) };
            if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
            if ((dd.StateFlags & 1) == 0) continue; // not part of the desktop
            var name = new string(dd.DeviceName);
            var cur = new DevMode { Size = (ushort)sizeof(DevMode) };
            if (!EnumDisplaySettings(name, -1, ref cur) || cur.DisplayFrequency <= 1) continue;
            uint best = cur.DisplayFrequency;
            var m = new DevMode { Size = (ushort)sizeof(DevMode) };
            for (var k = 0; k < 2000 && EnumDisplaySettings(name, k, ref m); k++)
                if (m.PelsWidth == cur.PelsWidth && m.PelsHeight == cur.PelsHeight && (m.DisplayFlags & 2) == 0 && m.DisplayFrequency > best) best = m.DisplayFrequency;
            n++;
            var which = $"Pantalla {n} ({cur.PelsWidth}×{cur.PelsHeight})";
            list.Add(best > cur.DisplayFrequency + 1
                ? new("warn", $"{which} a {cur.DisplayFrequency} Hz", $"Admite {best} Hz a esa resolución. Por encima de {cur.DisplayFrequency} FPS no verías la diferencia. Se cambia en Configuración › Sistema › Pantalla › Pantalla avanzada › Frecuencia de actualización.")
                : new("ok", $"{which} a {cur.DisplayFrequency} Hz", "La frecuencia más alta que ofrece a esa resolución."));
        }
        return list;
    }

    // ---------------------------------------------------------------- power
    [LibraryImport("powrprof.dll")] private static partial uint PowerGetActiveScheme(nint root, out nint scheme);
    [LibraryImport("powrprof.dll")] private static partial uint PowerGetEffectiveOverlayScheme(out Guid overlay);
    [LibraryImport("kernel32.dll")] private static partial nint LocalFree(nint memory);

    private static readonly Guid Saver = new("a1841308-3541-4fab-bc81-f71556f20b4a"), Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e"),
        High = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid BestEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a"), BetterBattery = new("3af9b8d9-7c97-431d-ad78-34a8bfea439f");

    private static IEnumerable<CheckItem> Power(string? cpu)
    {
        if (PowerGetActiveScheme(0, out var ptr) != 0 || ptr == 0) return [];
        Guid plan;
        try { plan = Marshal.PtrToStructure<Guid>(ptr); } finally { LocalFree(ptr); }
        Guid? overlay = null;
        try { if (PowerGetEffectiveOverlayScheme(out var o) == 0) overlay = o; } catch (EntryPointNotFoundException) { }
        var x3d = DualCcdX3D(cpu);
        const string where = "Se cambia en Configuración › Sistema › Inicio/apagado y batería › Modo de energía (o en el Panel de control › Opciones de energía).";
        if (plan == Saver) return [new("warn", "Plan de energía: Economizador", "Baja la frecuencia de la CPU para gastar menos. " + where)];
        if (overlay == BestEfficiency || overlay == BetterBattery) return [new("warn", "Modo de energía: más eficiencia", "Windows recorta la CPU para gastar menos. Para jugar, «Equilibrado» o «Máximo rendimiento». " + where)];
        if (x3d && (plan == High || plan == Ultimate))
            return [new("warn", $"Plan de energía: {(plan == High ? "Alto rendimiento" : "Máximo rendimiento")}", "En un Ryzen X3D de dos CCD, AMD pide el plan «Equilibrado»: con este, los núcleos del CCD sin V-Cache no se aparcan y el juego puede caer en ellos. " + where)];
        var name = plan == Balanced ? "Equilibrado" : plan == High ? "Alto rendimiento" : plan == Ultimate ? "Máximo rendimiento" : "personalizado";
        return [new("ok", $"Plan de energía: {name}", x3d ? "El que AMD recomienda para tu X3D: deja aparcar el CCD sin V-Cache mientras juegas." : "No recorta la CPU para ahorrar.")];
    }

    // ---------------------------------------------------------------- Windows' gaming settings
    private static IEnumerable<CheckItem> GameMode(string? cpu)
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar");
        var on = k?.GetValue("AutoGameModeEnabled") is not int v || v != 0; // missing: on (Windows' default)
        if (on) return [new("ok", "Modo de juego activado", "Windows da prioridad al juego y no instala actualizaciones mientras juegas.")];
        return [new("warn", "Modo de juego desactivado", (DualCcdX3D(cpu)
            ? "En tu X3D de dos CCD hace falta: es lo que avisa al driver de AMD de que hay un juego, para llevarlo al CCD con V-Cache. "
            : "Con él, Windows da prioridad al juego y no instala actualizaciones mientras juegas. ") + "Se activa en Configuración › Juegos › Modo de juego.")];
    }

    private static IEnumerable<CheckItem> Scheduling(string? gpu)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
        if (k?.GetValue("HwSchMode") is not int mode) return [];
        var frameGen = gpu is not null && System.Text.RegularExpressions.Regex.IsMatch(gpu, @"RTX\s*[45]0\d0", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        const string where = "Se cambia en Configuración › Sistema › Pantalla › Gráficos › Configuración de gráficos predeterminada, y pide reiniciar.";
        return mode == 2
            ? [new("ok", "Programación de GPU por hardware activada", frameGen ? "La necesita la generación de frames de DLSS en tu gráfica." : "La gráfica organiza su propia memoria; algo menos de latencia.")]
            : [new(frameGen ? "warn" : "info", "Programación de GPU por hardware desactivada", (frameGen ? "Sin ella no funciona la generación de frames de DLSS en tu gráfica. " : "Con ella, la gráfica organiza su propia memoria y hay algo menos de latencia. ") + where)];
    }

    private static IEnumerable<CheckItem> MemoryIntegrity()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity");
        if (k?.GetValue("Enabled") is not int on) return [];
        return on == 1
            ? [new("info", "Integridad de memoria activada", "Protege el núcleo de Windows de drivers maliciosos. En algunos juegos cuesta unos pocos FPS; Microsoft recomienda dejarla, y quitarla es decisión tuya: Seguridad de Windows › Seguridad del dispositivo › Aislamiento del núcleo.")]
            : [new("ok", "Integridad de memoria desactivada", "No resta rendimiento (tampoco protege el núcleo de Windows de drivers maliciosos).")];
    }

    /// <summary>Xbox Game Bar recording in the background («grabar lo que acaba de pasar»): it encodes video all the time.</summary>
    private static IEnumerable<CheckItem> Recording()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR");
        return k?.GetValue("HistoricalCaptureEnabled") is int v && v == 1
            ? [new("warn", "Xbox Game Bar graba en segundo plano", "Graba sin parar lo último que pasa en el juego, y eso cuesta rendimiento. Si no lo usas, se quita en Configuración › Juegos › Capturas › «Grabar lo que ha pasado».")]
            : [new("ok", "Sin grabación en segundo plano de Xbox", "Xbox Game Bar no está grabando mientras juegas.")];
    }

    /// <summary>NVIDIA's shader cache: when it reaches its size limit the driver throws old shaders away, and games compile
    /// them again (stutters). Its folder's size is all that can be read; the limit is in NVIDIA's control panel.</summary>
    private static IEnumerable<CheckItem> ShaderCache(string? gpu)
    {
        if (gpu is null || !gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) && !gpu.Contains("RTX", StringComparison.OrdinalIgnoreCase) && !gpu.Contains("GTX", StringComparison.OrdinalIgnoreCase)) return [];
        var dir = new System.IO.DirectoryInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NVIDIA", "DXCache"));
        if (!dir.Exists) return [];
        var gb = dir.EnumerateFiles("*", System.IO.SearchOption.AllDirectories).Sum(f => f.Length) / 1073741824.0;
        return [new("info", $"Caché de shaders de NVIDIA: {Palette.Num(gb, 1)} GB", "Ahí guarda el driver los shaders ya compilados de tus juegos. Si llega a su tope, borra los viejos y el juego los vuelve a compilar, con tirones. En el Panel de control de NVIDIA › Administrar la configuración 3D › «Tamaño de la caché del sombreador», con 10 GB o más (o «Ilimitado») no pasa.")];
    }

    /// <summary>RGB and motherboard utilities: they read sensors or drive the lights all the time, and on some PCs cause
    /// stutters (driver spikes). Process name → what it is.</summary>
    private static readonly Dictionary<string, string> Utility = new(StringComparer.OrdinalIgnoreCase)
    {
        ["iCUE"] = "Corsair iCUE", ["MSI.CentralServer"] = "MSI Center", ["MSI Center"] = "MSI Center", ["MSI_Central_Service"] = "MSI Center",
        ["ArmouryCrate.Service"] = "Armoury Crate", ["ArmouryCrateService"] = "Armoury Crate", ["LightingService"] = "ASUS Aura",
        ["NZXT CAM"] = "NZXT CAM", ["SignalRgb"] = "SignalRGB", ["RazerAppEngine"] = "Razer Synapse", ["Razer Synapse 3"] = "Razer Synapse",
        ["lghub"] = "Logitech G HUB", ["lghub_agent"] = "Logitech G HUB", ["SteelSeriesGG"] = "SteelSeries GG", ["GCC"] = "Gigabyte Control Center",
        ["RGBFusion"] = "Gigabyte RGB Fusion", ["WallpaperEngine"] = "Wallpaper Engine", ["wallpaper64"] = "Wallpaper Engine",
    };

    public static IEnumerable<CheckItem> Utilities(IReadOnlyList<string> processes)
    {
        var found = processes.Where(Utility.ContainsKey).Select(p => Utility[p]).Distinct().Order().ToList();
        if (found.Count == 0) return [new("ok", "Sin programas de RGB ni de la placa", "Ninguno de los que a veces causan tirones está en marcha.")];
        var names = found.Count == 1 ? found[0] : string.Join(", ", found.SkipLast(1)) + " y " + found[^1];
        return [new("info", $"En marcha: {names}", $"Algunos programas de RGB, de la placa o de periféricos leen sensores o cambian las luces sin parar, y en algunos PC causan tirones. Si tienes tirones sin causa clara, ciérralos unas partidas con una nota («sin {found[0]}») y mira «Tus pruebas».")];
    }

    /// <summary>The paging file: without one, or a small fixed one, a game that fills the committed memory is closed,
    /// however much RAM is free.</summary>
    private static IEnumerable<CheckItem> PageFile()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
        if (k?.GetValue("PagingFiles") is not string[] files) return [];
        return PageFileItems(files);
    }

    public static IEnumerable<CheckItem> PageFileItems(string[] files)
    {
        const string where = "Se cambia en Configuración avanzada del sistema › Rendimiento › Configuración › Opciones avanzadas › Memoria virtual.";
        var list = files.Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        if (list.Count == 0) return [new("warn", "Sin archivo de paginación", "Aunque sobre RAM, algunos juegos se cierran al llenarse la memoria comprometida, que sin él no puede crecer. Mejor dejarlo administrado por Windows. " + where)];
        var fixedMb = 0L;
        foreach (var f in list)
        {
            var parts = f.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.StartsWith("?:", StringComparison.Ordinal) || parts.Length < 3 || parts[2] == "0") return [new("ok", "Archivo de paginación administrado por Windows", "Crece cuando hace falta.")];
            if (long.TryParse(parts[2], out var max)) fixedMb += max;
        }
        return fixedMb < 8192
            ? [new("info", $"Archivo de paginación fijo de {Palette.Num(fixedMb / 1024.0, 0)} GB", "Si un juego llena la memoria comprometida, se cierra: no puede crecer más. Administrado por Windows crece cuando hace falta. " + where)]
            : [new("ok", $"Archivo de paginación de {Palette.Num(fixedMb / 1024.0, 0)} GB", "Margen de sobra para la memoria comprometida.")];
    }

    // ---------------------------------------------------------------- the graphics card's connection (the agent)
    private static async Task<List<CheckItem>> Gpu()
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync("api/pc-check"));
            return GpuItems(doc.RootElement.O("gpu"));
        }
        catch { return []; }
    }

    public static List<CheckItem> GpuItems(JsonElement g)
    {
        var list = new List<CheckItem>();
        if (g.ValueKind != JsonValueKind.Object) return list;
        int? I(string k) => g.N(k) is { } v ? (int)v : null;
        int? width = I("width"), maxWidth = I("maxWidth"), maxGen = I("maxGen"), gpuMaxGen = I("gpuMaxGen");
        if (width is { } w && maxWidth is { } mw)
        {
            if (w < mw) list.Add(new("warn", $"Gráfica a PCIe x{w} de x{mw}", "Va con menos líneas de las que admiten la gráfica y la ranura. Suele pasar al usar un SSD M.2 que comparte líneas con ella, o con la gráfica mal asentada. El manual de la placa dice qué ranuras comparten."));
            else if (maxGen is { } g2 && gpuMaxGen is { } gg && g2 < gg) list.Add(new("warn", $"Gráfica a PCIe {g2}.0 de {gg}.0", $"La gráfica admite PCIe {gg}.0 pero la ranura o la placa la dejan en {g2}.0. Mira en la BIOS que la ranura no esté forzada a una versión anterior."));
            else list.Add(new("ok", $"Gráfica a PCIe{(maxGen is { } mg ? $" {mg}.0" : "")} x{w}", "Todas las líneas que admite."));
        }
        if (g.N("bar1Mb") is { } bar && g.N("vramMb") is { } vram)
            list.Add(bar > 300
                ? new("ok", "Resizable BAR activado", "La CPU puede usar toda la memoria de la gráfica de una vez.")
                : new("info", "Resizable BAR desactivado", $"La CPU llega a la memoria de la gráfica por una ventana de {Palette.Num(bar, 0)} MB, de {Palette.Num(vram / 1024, 0)} GB. Algunos juegos ganan unos FPS con él: se activa en la BIOS («Resizable BAR» y «Above 4G Decoding»)."));
        return list;
    }

    private static List<CheckItem> Demo() =>
    [
        new("warn", "Pantalla 2 (1920×1080) a 60 Hz", "Admite 144 Hz a esa resolución. Por encima de 60 FPS no verías la diferencia. Se cambia en Configuración › Sistema › Pantalla › Pantalla avanzada › Frecuencia de actualización."),
        new("info", "En marcha: MSI Center y Razer Synapse", "Algunos programas de RGB, de la placa o de periféricos leen sensores o cambian las luces sin parar, y en algunos PC causan tirones. Si tienes tirones sin causa clara, ciérralos unas partidas con una nota («sin MSI Center») y mira «Tus pruebas»."),
        new("info", "Caché de shaders de NVIDIA: 8,4 GB", "Ahí guarda el driver los shaders ya compilados de tus juegos. Si llega a su tope, borra los viejos y el juego los vuelve a compilar, con tirones. En el Panel de control de NVIDIA › Administrar la configuración 3D › «Tamaño de la caché del sombreador», con 10 GB o más (o «Ilimitado») no pasa."),
        new("info", "Integridad de memoria activada", "Protege el núcleo de Windows de drivers maliciosos. En algunos juegos cuesta unos pocos FPS; Microsoft recomienda dejarla, y quitarla es decisión tuya: Seguridad de Windows › Seguridad del dispositivo › Aislamiento del núcleo."),
        new("ok", "Pantalla 1 (2560×1440) a 165 Hz", "La frecuencia más alta que ofrece a esa resolución."),
        new("ok", "Plan de energía: Equilibrado", "El que AMD recomienda para tu X3D: deja aparcar el CCD sin V-Cache mientras juegas."),
        new("ok", "Modo de juego activado", "Windows da prioridad al juego y no instala actualizaciones mientras juegas."),
        new("ok", "Gráfica a PCIe 4.0 x16", "Todas las líneas que admite."),
        new("ok", "Resizable BAR activado", "La CPU puede usar toda la memoria de la gráfica de una vez."),
        new("ok", "Sin grabación en segundo plano de Xbox", "Xbox Game Bar no está grabando mientras juegas."),
        new("ok", "Archivo de paginación administrado por Windows", "Crece cuando hace falta."),
    ];
}
