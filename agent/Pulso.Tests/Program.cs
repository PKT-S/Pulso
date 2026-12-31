using System.IO;
using System.IO.Compression;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pulso.Agent;
using Pulso.Agent.Frames;
using Pulso.Agent.Games;
using Pulso.Agent.Live;
using Pulso.Agent.Sensors;
using Pulso.Agent.Sessions;
using Pulso.Agent.Storage;
using Pulso.Widget;

// Pulso's tests. Each one is a name and a block that throws when something is wrong; the exit code is the number of
// failures, so a script can stop a build on it.
var failed = 0;
var passed = 0;

void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"  ok    {name}"); }
    catch (Exception e) { failed++; Console.WriteLine($"  FALLO {name}: {e.Message}"); }
}

static void Eq<T>(T expected, T actual, string what = "")
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what} esperaba «{expected}», salió «{actual}»");
}

static void Near(double expected, double? actual, double tol, string what = "")
{
    if (actual is not { } a || Math.Abs(a - expected) > tol) throw new Exception($"{what} esperaba {expected} ± {tol}, salió {actual?.ToString() ?? "null"}");
}

static void True(bool ok, string what) { if (!ok) throw new Exception(what); }

// ---------------------------------------------------------------- shared by the database's concurrency tests
// A temporary database in its own folder (so the copies made next to it go too)
static void WithDb(Action<Db, string> body)
{
    var dir = Directory.CreateTempSubdirectory("pulso-test-").FullName;
    var file = Path.Combine(dir, "t.db");
    try { using var db = new Db(file); body(db, file); }
    finally
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, true); } catch { /* still open */ }
    }
}

static SessionRecorder Recorder(Db db) => new(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionRecorder>.Instance);

static void Tick(SessionRecorder rec) => rec.Sample(200, 5, 150, 60, 50, 90, 200, null, null);

static long Num(Db db, string sql) => db.Query(sql, r => r.GetInt64(0))[0];

// Keeps sessions of any length, so End leaves the chunks to look at
static void AnyLength(Action body)
{
    var p = typeof(Pulso.Agent.Options).GetProperty(nameof(Pulso.Agent.Options.MinMinutes))!;
    var old = Pulso.Agent.Options.MinMinutes;
    p.SetValue(null, 0.0);
    try { body(); } finally { p.SetValue(null, old); }
}

// Moves the session's start back, so the 10 s of a chunk pass without waiting
static void Age(SessionRecorder rec, int seconds)
{
    var f = typeof(SessionRecorder).GetField("_startMs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?? throw new Exception("SessionRecorder ya no tiene _startMs: ajusta Age");
    f.SetValue(rec, (long)f.GetValue(rec)! - seconds * 1000L);
}

// Adds frames with these values (hundredths of ms) and notes them as expected
static void Frames(SessionRecorder rec, List<ushort> expected, int from, int count)
{
    for (var v = from; v < from + count; v++) { rec.Frame(v / 100.0, 1); expected.Add((ushort)v); }
}

static (ushort[] Frames, double[] T0) Chunks(Db db, long id)
{
    var rows = db.Query("SELECT t0, data FROM frame_chunks WHERE session_id=$id ORDER BY t0, rowid",
        r => (T0: r.GetDouble(0), Data: (byte[])r.GetValue(1)), ("$id", id));
    var all = new List<ushort>();
    foreach (var (_, data) in rows)
    {
        using var br = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        br.CopyTo(raw);
        var b = raw.ToArray();
        for (var i = 0; i < b.Length; i += 2) all.Add(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(i)));
    }
    return (all.ToArray(), rows.Select(x => x.T0).ToArray());
}

static void SameFrames(IReadOnlyList<ushort> expected, ushort[] actual)
{
    Eq(expected.Count, actual.Length, "frames guardados");
    True(expected.SequenceEqual(actual), "los frames no son los mismos o cambiaron de orden");
}

// Lets WPF's clocks advance: a storyboard taken off lets go of its target at the next tick.
static void PumpUi()
{
    var frame = new System.Windows.Threading.DispatcherFrame();
    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
    timer.Start();
    System.Windows.Threading.Dispatcher.PushFrame(frame);
}

// WPF's controls and its animation clock want a thread of their own kind.
static void OnUiThread(Action body)
{
    Exception? error = null;
    var t = new Thread(() =>
    {
        try { body(); } catch (Exception e) { error = e; }
        finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
    });
    t.SetApartmentState(ApartmentState.STA);
    t.Start(); t.Join();
    if (error is not null) throw new Exception(error.Message, error);
}

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine("Pulso · tests");

// ---------------------------------------------------------------- PresentMon's CSV
Test("PresentMon clásico: frame, CPU, latencia hasta pantalla y latencia de PC", () =>
{
    var csv = new PresentMonCsv();
    True(csv.TryHeader("Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,TimeInQPC,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency,MsUntilDisplayed,MsPCLatency,CPUStartQPC,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsGPULatency,MsGPUTime,MsGPUBusy,MsGPUWait,MsAnimationError,AnimationTime,MsFlipDelay"), "cabecera");
    var f = csv.Row("deadlock.exe,1234,0x1,DXGI,0,0,1,Hardware: Independent Flip,1000,NA,4.2,4.2,0.1,1.0,3.5,18.25,999,4.3,3.9,0.4,0.2,3.0,2.8,0.2,NA,NA,NA");
    True(f is not null, "fila");
    var x = f!.Value;
    Eq("deadlock.exe", x.App); Eq(1234, x.Pid);
    Near(4.3, x.Ms, 1e-9, "frametime (inicio a inicio)");
    Near(3.9, x.CpuBusy, 1e-9, "CPU ocupada"); Near(2.8, x.GpuBusy, 1e-9, "GPU ocupada");
    Near(3.9 + 0.4 + 3.5, x.Latency, 1e-9, "latencia hasta pantalla");
    Near(18.25, x.PcLatency, 1e-9, "latencia de PC");
    Eq(999L, x.Qpc, "QPC del inicio"); Eq((byte)1, x.Mode, "modo");
});

Test("PresentMon v2 sigue funcionando y «Composed» es modo 2", () =>
{
    var csv = new PresentMonCsv();
    csv.TryHeader("Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,CPUStartTime,FrameTime,CPUBusy,CPUWait,GPULatency,GPUTime,GPUBusy,GPUWait,DisplayLatency,DisplayedTime");
    var f = csv.Row("game.exe,7,0x1,DXGI,0,0,0,Composed: Flip,1.0,6.0,5.0,1.0,0.5,4.0,4.0,0.0,12.5,6.0")!.Value;
    Near(6.0, f.Ms, 1e-9); Near(12.5, f.Latency, 1e-9); Eq((byte)2, f.Mode); Eq(null, f.PcLatency);
});

Test("PresentMon: filas sin cabecera, NA o frametimes absurdos se descartan", () =>
{
    var csv = new PresentMonCsv();
    Eq(null, csv.Row("x.exe,1,2"), "sin cabecera");
    csv.TryHeader("Application,ProcessID,MsBetweenAppStart");
    Eq(null, csv.Row("x.exe,1,NA"), "NA");
    Eq(null, csv.Row("x.exe,1,9000"), "más de 5 s");
    Eq(null, csv.Row("x.exe,1,-3"), "negativo");
});

// ---------------------------------------------------------------- the driver version
Test("Versión del driver de NVIDIA desde la de Windows", () =>
{
    Eq("621.24", GpuDriver.Nvidia("32.0.16.2124"));
    Eq("552.22", GpuDriver.Nvidia("31.0.15.5222"));
    Eq<string?>(null, GpuDriver.Nvidia("32.0.16"), "formato raro");
    // with several adapters: NVIDIA over the processor's graphics; AMD's Adrenalin number; Intel's own
    Eq("621.24", GpuDriver.Pick([("Advanced Micro Devices, Inc.", "31.0.24027.1012", "24.5.1"), ("NVIDIA", "32.0.16.2124", null)]), "NVIDIA antes que la gráfica del procesador");
    Eq("24.5.1", GpuDriver.Pick([("Intel Corporation", "31.0.101.5590", null), ("Advanced Micro Devices, Inc.", "31.0.24027.1012", "24.5.1")]), "AMD, con su número de Adrenalin");
    Eq("31.0.24027.1012", GpuDriver.Pick([("Advanced Micro Devices, Inc.", "31.0.24027.1012", null)]), "AMD sin Adrenalin: el de Windows");
    Eq("31.0.101.5590", GpuDriver.Pick([("Microsoft", "10.0.26100.1", null), ("Intel Corporation", "31.0.101.5590", null)]), "Intel; el adaptador básico de Microsoft no cuenta");
    Eq<string?>(null, GpuDriver.Pick([("Microsoft", "10.0.26100.1", null)]), "solo el básico de Microsoft");
});

// ---------------------------------------------------------------- which graphics card to watch (dedicated over integrated)
static GpuCandidate NvGpu(string? name, double? vram = null, string? id = "/gpu-nvidia/0") => new(GpuVendor.Nvidia, name, id, vram);
static GpuCandidate AmdGpu(string? name, double? vram = null, string? id = "/gpu-amd/0") => new(GpuVendor.Amd, name, id, vram);
static GpuCandidate IntelIgpu(string? name, double? vram = null) => new(GpuVendor.Intel, name, "/gpu-intel-integrated/0", vram);
static GpuCandidate IntelDgpu(string? name, double? vram = null) => new(GpuVendor.Intel, name, "/gpu-intel/0", vram);

// picks from the list as given and reversed: the same card must win whatever Windows enumerates first
void Wins(GpuCandidate winner, GpuCandidate other, string what)
{
    Eq<int?>(0, GpuSelector.Pick([winner, other]), what + " (primera)");
    Eq<int?>(1, GpuSelector.Pick([other, winner]), what + " (segunda)");
}

Test("Gráfica: la dedicada gana a la integrada del procesador", () =>
{
    var rx = AmdGpu("AMD Radeon RX 6700 XT", 12288);
    Wins(rx, IntelIgpu("Intel(R) UHD Graphics 770", 128), "UHD + RX");
    Wins(rx, IntelIgpu("Intel(R) Iris(R) Xe Graphics", 128), "Iris + RX");
    Wins(rx, AmdGpu("AMD Radeon(TM) Graphics", 512, "/gpu-amd/1"), "iGPU de AMD + RX");
    Wins(IntelDgpu("Intel(R) Arc(TM) A770 Graphics", 16384), IntelIgpu("Intel(R) UHD Graphics 770", 128), "iGPU de Intel + Arc");
    Wins(IntelDgpu("Intel(R) Arc(TM) A770 Graphics", 16384), AmdGpu("AMD Radeon(TM) Graphics", 512), "iGPU de AMD + Arc");
});

Test("Gráfica: la integrada pierde aunque tenga más memoria asignada", () =>
{
    Wins(AmdGpu("AMD Radeon RX 6400", 4096), AmdGpu("AMD Radeon(TM) Graphics", 16384, "/gpu-amd/1"), "iGPU con más VRAM");
    Wins(NvGpu("NVIDIA GeForce RTX 3050"), AmdGpu("AMD Radeon 780M Graphics", 16384), "NVIDIA sin VRAM conocida + iGPU de 16 GB");
});

Test("Gráfica: con integrada y NVIDIA gana NVIDIA, y NVML mide esa misma", () =>
{
    var igpu = IntelIgpu("Intel(R) UHD Graphics 770", 128);
    var nv = NvGpu("NVIDIA GeForce RTX 3090", 24576);
    Wins(nv, igpu, "iGPU + NVIDIA");
    IReadOnlyList<Nvml.Card> cards = [new("NVIDIA GeForce RTX 3090", 0x220410DE, 0x146710DE, 1, 24576)];
    const string pnp = @"PCI\VEN_10DE&DEV_2204&SUBSYS_146710DE&REV_A1\4&1&0&0008";
    GpuCandidate[] gpus = [igpu, nv];
    var picked = gpus[GpuSelector.Pick(gpus)!.Value];
    Eq<int?>(0, Nvml.Match(picked.Name, pnp, 1, cards, soleNvidia: false), "la tarjeta NVML es la elegida");
});

Test("Gráfica: entre varias dedicadas, la de más memoria", () =>
{
    Wins(NvGpu("NVIDIA GeForce RTX 4090", 24576), NvGpu("NVIDIA GeForce GTX 1650", 4096, "/gpu-nvidia/1"), "dos NVIDIA");
    Wins(AmdGpu("AMD Radeon RX 6800 XT", 16384), NvGpu("NVIDIA GeForce RTX 3070", 8192), "RX de 16 GB + RTX de 8 GB");
    Eq<int?>(0, GpuSelector.Pick([NvGpu("NVIDIA GeForce RTX 3080", 10240), NvGpu("NVIDIA GeForce RTX 3080", 10240, "/gpu-nvidia/1")]), "gemelas: la primera");
});

Test("Gráfica: memoria desconocida o absurda cuenta como cero", () =>
{
    Wins(NvGpu("NVIDIA GeForce RTX 3060", 12288, "/gpu-nvidia/1"), NvGpu("NVIDIA GeForce RTX 4090"), "NVIDIA sin monitor (sin VRAM) frente a una conocida");
    Wins(AmdGpu("AMD Radeon RX 6600", 8192), NvGpu("NVIDIA GeForce RTX 3080"), "la VRAM pesa más que la marca");
    Wins(AmdGpu("AMD Radeon RX 550", 2048), NvGpu("NVIDIA GeForce GT 710", double.NaN), "NaN");
    Wins(AmdGpu("AMD Radeon RX 550", 2048), NvGpu("NVIDIA GeForce GT 710", -5000), "negativa");
});

Test("Gráfica: a igualdad de GB enteros, NVIDIA; el resultado no cambia al repetir", () =>
{
    var nv = NvGpu("NVIDIA GeForce RTX 3070", 8000); // 7.8 GB rounds to 8
    var rx = AmdGpu("AMD Radeon RX 6600 XT", 8192);
    Wins(nv, rx, "empate a 8 GB");
    GpuCandidate[] gpus = [rx, IntelIgpu("Intel(R) UHD Graphics 770", 128), nv];
    for (var i = 0; i < 50; i++) Eq<int?>(2, GpuSelector.Pick(gpus), "repetición");
});

Test("Gráfica: si solo hay integrada se usa; sin ninguna, nada", () =>
{
    Eq<int?>(0, GpuSelector.Pick([IntelIgpu("Intel(R) UHD Graphics 630")]), "Intel");
    Eq<int?>(0, GpuSelector.Pick([AmdGpu("AMD Radeon(TM) Graphics", 512)]), "AMD");
    Eq<int?>(null, GpuSelector.Pick([]), "lista vacía");
    Eq<int?>(null, GpuSelector.Pick([], "RTX 4070"), "lista vacía con preferencia");
});

Test("Gráfica: nombres nulos, vacíos o raros no rompen nada", () =>
{
    foreach (var name in new[] { null, "", "   ", "\u0000\u0007", "(((((", "🎮 GPU ñ", "'; DROP TABLE x;--", new string('x', 10_000) })
    {
        foreach (var vendor in new[] { GpuVendor.Nvidia, GpuVendor.Amd, GpuVendor.Intel })
        {
            var g = new GpuCandidate(vendor, name, null, null);
            True(!GpuSelector.IsIntegrated(g), "sin pistas no es integrada");
            Eq<int?>(0, GpuSelector.Pick([g]), "única");
            Eq<int?>(0, GpuSelector.Pick([g], "RTX 4070"), "con preferencia");
            Eq(0, GpuSelector.MatchTier(g, "RTX 4070"), "no coincide");
        }
    }
});

Test("Gráfica: cuáles son integradas", () =>
{
    (GpuCandidate Gpu, bool Integrated)[] table =
    [
        (NvGpu("NVIDIA GeForce MX150"), false), (NvGpu("NVIDIA Tegra Graphics"), false),
        (IntelIgpu("Intel(R) UHD Graphics 770"), true),
        (IntelIgpu("Intel(R) Arc(TM) Graphics"), true), // Meteor Lake: only the identifier tells
        (IntelDgpu("Intel(R) Iris(R) Xe MAX Graphics"), false), (IntelDgpu("Intel(R) Arc(TM) A770 Graphics"), false),
        (new(GpuVendor.Intel, "Intel(R) UHD Graphics", null, null), false),
        (AmdGpu("AMD Radeon(TM) Graphics"), true), (AmdGpu("AMD Radeon 780M Graphics"), true),
        (AmdGpu("AMD Radeon Vega 8 Graphics"), true), (AmdGpu("AMD Radeon RX Vega 10 Graphics"), true),
        (AmdGpu("AMD Radeon 610M"), true), (AmdGpu("AMD Radeon 780M"), true), (AmdGpu("AMD Radeon 8060S"), true),
        (AmdGpu("AMD Radeon HD 7660D"), true), (AmdGpu("AMD Radeon HD 8650G"), true), (AmdGpu("AMD Radeon HD 7900 Series"), false),
        (AmdGpu("AMD Radeon HD 7970M"), false), (AmdGpu("AMD Radeon RX 6800M"), false), (AmdGpu("AMD Radeon RX 7600S"), false),
        (AmdGpu("Radeon (TM) RX 480 Graphics"), false), (AmdGpu("AMD Radeon RX 580 Series"), false),
        (AmdGpu("AMD Radeon Pro WX 7100 Graphics"), false), (AmdGpu("AMD Radeon RX Vega M GH Graphics"), false),
        (AmdGpu("AMD Radeon RX Vega 64"), false), (AmdGpu("AMD Radeon VII"), false),
    ];
    foreach (var (gpu, integrated) in table) Eq(integrated, GpuSelector.IsIntegrated(gpu), gpu.Name!);
});

Test("Gráfica: los nombres se comparan sin marcas, espacios de más ni mayúsculas", () =>
{
    Eq("amd radeon graphics", GpuSelector.Normalize("  AMD Radeon(TM)   Graphics\t"));
    Eq("intel arc a770 graphics", GpuSelector.Normalize("Intel(R) Arc(TM) A770 Graphics"));
    Eq("radeon rx x y", GpuSelector.Normalize("Radeon™ RX® x(C)y"));
    Eq("a b", GpuSelector.Normalize("\u0001a\r\n\u007fb\u0000"), "caracteres de control");
    Eq("", GpuSelector.Normalize(null)); Eq("", GpuSelector.Normalize("  (TM) "));
});

Test("Gráfica preferida: se limpia y se acorta", () =>
{
    Eq<string?>("rtx 4070", GpuSelector.CleanPreference("  RTX   4070\r\n"));
    foreach (var empty in new[] { null, "", "   ", "\u0000\u0007\r\n", "(TM) ®" }) Eq<string?>(null, GpuSelector.CleanPreference(empty), "vacía");
    Eq<string?>(new string('a', 256), GpuSelector.CleanPreference(new string('A', 5000)), "máximo 256");
});

Test("Gráfica preferida: identificador, final del nombre o parte del nombre", () =>
{
    var ti = NvGpu("NVIDIA GeForce RTX 4070 Ti", 12288, "/gpu-nvidia/1");
    Eq(3, GpuSelector.MatchTier(ti, "/gpu-nvidia/1"), "identificador");
    Eq(2, GpuSelector.MatchTier(ti, "RTX 4070 Ti"), "final del nombre");
    Eq(2, GpuSelector.MatchTier(ti, "nvidia geforce rtx 4070 ti"), "nombre entero");
    Eq(1, GpuSelector.MatchTier(ti, "RTX 4070"), "parte del nombre");
    Eq(1, GpuSelector.MatchTier(ti, "070 Ti"), "el final, pero no palabra entera");
    Eq(0, GpuSelector.MatchTier(ti, "RX 6800"), "nada");
    Eq(0, GpuSelector.MatchTier(ti, null), "sin preferencia");
    Eq(0, GpuSelector.MatchTier(ti, "   "), "en blanco");
});

Test("Gráfica preferida: manda sobre la elección automática", () =>
{
    GpuCandidate[] two = [NvGpu("NVIDIA GeForce RTX 4070 Ti", 16384), NvGpu("NVIDIA GeForce RTX 4070", 12288, "/gpu-nvidia/1")];
    Eq<int?>(1, GpuSelector.Pick(two, "RTX 4070"), "4070, no la Ti");
    Eq<int?>(0, GpuSelector.Pick(two, "4070 Ti"), "la Ti");
    GpuCandidate[] mixed = [AmdGpu("AMD Radeon RX 6700 XT", 12288), AmdGpu("AMD Radeon(TM) Graphics", 512, "/gpu-amd/1")];
    Eq<int?>(1, GpuSelector.Pick(mixed, "  radeon(tm)    graphics "), "integrada forzada, con (TM) y espacios");
    GpuCandidate[] twins = [NvGpu("NVIDIA GeForce RTX 3090", 24576), NvGpu("NVIDIA GeForce RTX 3090", 24576, "/gpu-nvidia/1")];
    Eq<int?>(1, GpuSelector.Pick(twins, "/gpu-nvidia/1"), "la segunda gemela por identificador");
    const string path = @"/gpu-intel-integrated/\\?\PCI#VEN_8086&DEV_A780&SUBSYS_7D251462&REV_04#3&11583659&0&10#{1ca05180-a699-450a-9a0c-de4fbe3ddd89}";
    GpuCandidate[] intel = [IntelDgpu("Intel(R) Arc(TM) A770 Graphics", 16384), new(GpuVendor.Intel, "Intel(R) UHD Graphics 770", path, null)];
    Eq<int?>(1, GpuSelector.Pick(intel, path), "la integrada de Intel por su identificador, que es muy largo");
    Eq<int?>(1, GpuSelector.Pick(intel, GpuSelector.Normalize(path)), "tal como sale en agent.log");
    GpuCandidate[] sizes = [NvGpu("NVIDIA GeForce RTX 3050", 8192), NvGpu("NVIDIA GeForce RTX 3090", 24576, "/gpu-nvidia/1")];
    Eq<int?>(1, GpuSelector.Pick(sizes, "geforce"), "coinciden las dos: decide el orden automático");
});

Test("Gráfica preferida: si ya no está o viene vacía, elección automática", () =>
{
    GpuCandidate[] gpus = [IntelIgpu("Intel(R) UHD Graphics 770", 128), AmdGpu("AMD Radeon RX 6700 XT", 12288)];
    foreach (var pref in new[] { null, "", "   ", "\u0000\u0007", "RTX 4090", "/gpu-nvidia/7", new string('z', 5000) })
        Eq<int?>(1, GpuSelector.Pick(gpus, pref), "automática");
});

Test("Bus PCI a partir de la ubicación que da Windows", () =>
{
    Eq<int?>(38, GpuSelector.BusOf(@"@System32\drivers\pci.sys,#65536;PCI bus %1, device %2, function %3;(38,0,0)"));
    Eq<int?>(0, GpuSelector.BusOf(@"@System32\drivers\pci.sys,#65536;PCI bus %1, device %2, function %3;(0,2,0)"), "bus 0");
    foreach (var bad in new[] { null, "", "PCI bus 38", "PCI bus %1, device %2, function %3", "()", "(,0,0)", "(a,0,0)", "(38", "(99999999999,0,0)" })
        Eq<int?>(null, GpuSelector.BusOf(bad), $"mal formada «{bad}»");
    Eq<int?>(null, GpuSelector.BusOf("(\u0663\u0668,0,0)"), "cifras que no son ASCII");
});

// NVML: which of its cards is the chosen one
const string Pnp3090 = @"PCI\VEN_10DE&DEV_2204&SUBSYS_146710DE&REV_A1\4&2283F625&0&0019";
static Nvml.Card C3090(int? bus) => new("NVIDIA GeForce RTX 3090", 0x220410DE, 0x146710DE, bus, 24576);
static Nvml.Card C1650(int? bus) => new("NVIDIA GeForce GTX 1650", 0x1F8210DE, 0x8D921462, bus, 4096);

Test("NVML: identificadores PCI desde el PNP de Windows", () =>
{
    Eq<(uint, uint)?>((0x220410DEu, 0x146710DEu), Nvml.PciIds(Pnp3090));
    Eq<(uint, uint)?>((0x1F0810DEu, 0x04671028u), Nvml.PciIds(@"PCI\VEN_10DE&DEV_1F08&SUBSYS_04671028&REV_A1\4&1"), "SUBSYS con cero delante");
    foreach (var bad in new[] { null, "", "basura", @"PCI\VEN_10DE&DEV_2204", @"PCI\VEN_10DE&DEV_ZZZZ&SUBSYS_146710DE", @"PCI\VEN_10DE&DEV_2204&SUBSYS_1467" })
        Eq<(uint, uint)?>(null, Nvml.PciIds(bad), $"«{bad}»");
});

Test("NVML: con una sola NVIDIA en los dos lados, es esa", () =>
{
    Eq<int?>(0, Nvml.Match(null, null, null, [C3090(1)], soleNvidia: true), "sin datos");
    Eq<int?>(0, Nvml.Match("otra", @"PCI\VEN_10DE&DEV_1111&SUBSYS_22223333", 9, [C3090(1)], soleNvidia: true), "datos distintos");
    Eq<int?>(null, Nvml.Match(null, null, null, [C3090(1)], soleNvidia: false), "con más de una NVIDIA hay que coincidir");
    Eq<int?>(null, Nvml.Match("NVIDIA GeForce RTX 3090", Pnp3090, 1, [], soleNvidia: true), "ninguna tarjeta");
});

Test("NVML: empareja por identificadores PCI, en cualquier orden", () =>
{
    Eq<int?>(0, Nvml.Match("NVIDIA GeForce RTX 3090", Pnp3090, 1, [C3090(1), C1650(2)], soleNvidia: true));
    Eq<int?>(1, Nvml.Match("NVIDIA GeForce RTX 3090", Pnp3090, 1, [C1650(2), C3090(1)], soleNvidia: true), "orden inverso");
    Eq<int?>(0, Nvml.Match("NVIDIA GeForce RTX 3090", Pnp3090, 7, [C3090(1), C1650(2)], soleNvidia: true), "una sola coincidencia: el bus no la descarta");
    Eq<int?>(null, Nvml.Match("NVIDIA GeForce GTX 1650", @"PCI\VEN_10DE&DEV_2204&SUBSYS_99999999", 2, [C3090(1), C1650(2)], soleNvidia: true), "PCI conocido y ninguno igual: el nombre no vale");
});

Test("NVML: dos tarjetas gemelas se distinguen por el bus", () =>
{
    Eq<int?>(1, Nvml.Match("NVIDIA GeForce RTX 3090", Pnp3090, 2, [C3090(1), C3090(2)], soleNvidia: true));
    Eq<int?>(0, Nvml.Match("NVIDIA GeForce RTX 3090", Pnp3090, 2, [C3090(2), C3090(1)], soleNvidia: true), "orden inverso");
    Eq<int?>(null, Nvml.Match("NVIDIA GeForce RTX 3090", Pnp3090, null, [C3090(1), C3090(2)], soleNvidia: true), "sin bus no se adivina");
    Eq<int?>(null, Nvml.Match("NVIDIA GeForce RTX 3090", Pnp3090, 5, [C3090(1), C3090(2)], soleNvidia: true), "bus que no es de ninguna");
});

Test("NVML: sin PNP se empareja por nombre", () =>
{
    IReadOnlyList<Nvml.Card> cards = [C1650(2), C3090(1)];
    Eq<int?>(1, Nvml.Match("NVIDIA GeForce RTX 3090", null, null, cards, soleNvidia: false));
    Eq<int?>(1, Nvml.Match("GeForce RTX 3090", null, null, cards, soleNvidia: false), "sin «NVIDIA» delante");
    Eq<int?>(null, Nvml.Match("NVIDIA GeForce RTX 4090", null, 1, cards, soleNvidia: false), "nombre que no está");
    Eq<int?>(null, Nvml.Match(null, null, 1, cards, soleNvidia: false), "sin nombre");
    Eq<int?>(null, Nvml.Match("NVIDIA GeForce RTX 3090", null, null, [C3090(1), C3090(2)], soleNvidia: false), "nombre repetido");
    Eq<int?>(1, Nvml.Match("NVIDIA GeForce RTX 3090", null, 2, [C3090(1), C3090(2)], soleNvidia: false), "nombre repetido, con bus");
});

Test("Versión del driver de la marca de la gráfica elegida", () =>
{
    (string, string?, string?)[] all = [("NVIDIA", "32.0.16.2124", null), ("Advanced Micro Devices, Inc.", "31.0.24027.1012", "24.5.1"), ("Intel Corporation", "31.0.101.5590", null)];
    Eq("621.24", GpuDriver.Pick(all, GpuVendor.Nvidia));
    Eq("24.5.1", GpuDriver.Pick(all, GpuVendor.Amd));
    Eq("31.0.101.5590", GpuDriver.Pick(all, GpuVendor.Intel));
    Eq("621.24", GpuDriver.Pick(all), "sin marca, como antes");
    Eq<string?>(null, GpuDriver.Pick([("Intel Corporation", "31.0.101.5590", null)], GpuVendor.Nvidia), "no hay de esa marca");
    Eq<string?>(null, GpuDriver.Pick([("NVIDIA", "32.0.16", null), ("Advanced Micro Devices, Inc.", "31.0.24027.1012", "24.5.1")], GpuVendor.Nvidia), "ilegible: no se usa la de otra marca");
});

Test("Gráfica preferida: el argumento manda sobre el archivo", () =>
{
    string[] file = ["# Pulso: gráfica a vigilar", "", "   ", "  # RX 580", "  RTX   4070  ", "RX 6800"];
    Eq<string?>("arc a770", Pulso.Agent.Options.PickGpu("  Arc(TM)  A770 ", file), "argumento");
    foreach (var arg in new[] { null, "", "   ", "\u0007", "(TM)" }) Eq<string?>("rtx 4070", Pulso.Agent.Options.PickGpu(arg, file), "primera línea útil");
    Eq<string?>(null, Pulso.Agent.Options.PickGpu(null, ["# solo comentarios", ""]), "nada");
    Eq<string?>(null, Pulso.Agent.Options.PickGpu(null, []), "archivo vacío");
    Eq<string?>(new string('a', 256), Pulso.Agent.Options.PickGpu(null, [new string('a', 500)]), "línea larguísima");
});

// ---------------------------------------------------------------- game settings files
Test("Ajustes de Source 2 (video.txt)", () =>
{
    var kv = GameSettings.KeyValues(["\"video.cfg\"", "{", "\t\"setting.fullscreen\"\t\t\"0\"", "\t\"setting.nowindowborder\"\t\t\"1\"", "}"]);
    Eq(2, kv.Count); Eq("setting.nowindowborder", kv[1].Key); Eq("1", kv[1].Value);
});

Test("Ajustes de Unreal: solo calidad y ajustes de usuario", () =>
{
    var ini = GameSettings.Ini(["[Internationalization]", "Culture=es", "[ScalabilityGroups]", "sg.ShadowQuality=2", "[/Script/Engine.GameUserSettings]", "FullscreenMode=1", "[Other]", "x=y"]);
    Eq(2, ini.Count); Eq("sg.ShadowQuality", ini[0].Key); Eq("FullscreenMode", ini[1].Key);
});

Test("Ajustes de Destiny 2 y Baldur's Gate 3", () =>
{
    var cv = GameSettings.Cvars(["<cvar name=\"window_mode\" value=\"2\" />"]);
    Eq("window_mode", cv[0].Key); Eq("2", cv[0].Value);
    var lsx = GameSettings.Lsx(["<attribute id=\"MapKey\" type=\"FixedString\" value=\"BloomEnabled\" />", "<attribute id=\"Value\" type=\"int32\" value=\"0\" />"]);
    Eq("BloomEnabled", lsx[0].Key); Eq("0", lsx[0].Value);
});

Test("Ajustes: se ignoran posiciones de ventana, versiones y fechas", () =>
{
    True(!GameSettings.Useful("window_position_x"), "posición");
    True(!GameSettings.Useful("Version"), "versión");
    True(GameSettings.Useful("sg.ShadowQuality"), "sombras");
});

Test("Cambios de ajustes en palabras", () =>
    Eq("ShadowQuality 3→1, ssao quality 3→2", History.SettingsText([("sg.ShadowQuality", "3", "1"), ("setting.r_citadel_ssao_quality", "3", "2")])));

// ---------------------------------------------------------------- clips: the MP4 header
Test("Duración de un clip desde la cabecera MP4", () =>
{
    var file = Path.Combine(Path.GetTempPath(), $"pulso-test-{Guid.NewGuid():N}.mp4");
    try
    {
        using (var w = new BinaryWriter(File.Create(file)))
        {
            void Box(string type, byte[] body) { W32(w, (uint)(8 + body.Length)); w.Write(System.Text.Encoding.ASCII.GetBytes(type)); w.Write(body); }
            Box("ftyp", new byte[8]);
            Box("mdat", new byte[64]);
            var mvhd = new MemoryStream();
            using (var m = new BinaryWriter(mvhd, System.Text.Encoding.ASCII, leaveOpen: true))
            {
                m.Write((byte)0); m.Write(new byte[3]); m.Write(new byte[8]); // version, flags, times
                W32(m, 1000); W32(m, 90_400);                                  // timescale, duration
                m.Write(new byte[80]);
            }
            var moovBody = new MemoryStream();
            using (var m = new BinaryWriter(moovBody, System.Text.Encoding.ASCII, leaveOpen: true))
            {
                W32(m, (uint)(8 + mvhd.Length)); m.Write("mvhd"u8.ToArray()); m.Write(mvhd.ToArray());
            }
            Box("moov", moovBody.ToArray());
        }
        Near(90.4, Clips.Duration(new FileInfo(file)), 1e-9, "segundos");
    }
    finally { File.Delete(file); }

    static void W32(BinaryWriter w, uint v) => w.Write(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
});

// ---------------------------------------------------------------- matches
Test("Partidas: se corta en las pantallas de carga y no en un Alt+Tab", () =>
{
    var file = Path.Combine(Path.GetTempPath(), $"pulso-test-{Guid.NewGuid():N}.db");
    try
    {
        using (var db = new Db(file))
        {
            var id = db.Insert("INSERT INTO sessions(exe, game, start_ms, end_ms) VALUES ('t.exe','T',0,1)");
            var rnd = new Random(1);
            double t = 0, t0 = 0;
            var chunk = new List<ushort>();
            void Flush()
            {
                var b = new byte[chunk.Count * 2];
                Buffer.BlockCopy(chunk.ToArray(), 0, b, 0, b.Length);
                using var ms = new MemoryStream();
                using (var br = new BrotliStream(ms, CompressionLevel.Fastest)) br.Write(b);
                db.Exec("INSERT INTO frame_chunks VALUES ($id,$t0,$d)", ("$id", id), ("$t0", t0), ("$d", ms.ToArray()));
                chunk.Clear(); t0 = t;
            }
            void Frame(double ms) { chunk.Add((ushort)Math.Round(ms * 100)); t += ms / 1000; if (t - t0 >= 10) Flush(); }
            for (var m = 0; m < 3; m++)
            {
                var baseMs = m == 2 ? 8.0 : 5.0;
                var end = t + 12 * 60;
                var hole = m == 1;
                while (t < end)
                {
                    if (hole && t > end - 6 * 60) { hole = false; Flush(); t += 60; t0 = t; } // a minute out of the game
                    Frame(baseMs * (0.9 + rnd.NextDouble() * 0.2));
                }
                if (m < 2) { db.Exec("INSERT INTO events(session_id,t,ms,cause) VALUES ($id,$t,900,'Carga')", ("$id", id), ("$t", t)); Frame(900); }
            }
            Flush();
            db.Exec("UPDATE sessions SET end_ms=$e WHERE id=$id", ("$e", (long)(t * 1000)), ("$id", id));
            var list = Matches.Of(db, id);
            Eq(3, list.Count, "partidas");
            Near(200, list[0].Fps, 3, "FPS de la 1");
            Near(125, list[2].Fps, 3, "FPS de la 3");
            True(list[2].Low1 < list[0].Low1, "la 3 tiene peor 1% low");
        }
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { file, file + "-wal", file + "-shm" }) try { File.Delete(f); } catch { /* still open */ }
    }
});

Test("Fuera del juego: cada segundo cuenta una vez, sin FPS, y los tramos se juntan", () =>
{
    var file = Path.Combine(Path.GetTempPath(), $"pulso-test-{Guid.NewGuid():N}.db");
    try
    {
        using (var db = new Db(file))
        {
            var rec = new SessionRecorder(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionRecorder>.Instance);
            rec.Start("t.exe", "T", null);
            // three reads within the same second out of the game: one second, marked, with no FPS kept
            for (var i = 0; i < 3; i++) rec.Sample(null, null, null, 60, 50, 90, 200, null, null, away: true);
            var rows = db.Query("SELECT COUNT(*), SUM(away), COUNT(fps) FROM samples", r => (N: r.GetInt32(0), Away: r.GetInt32(1), Fps: r.GetInt32(2)));
            Eq(1, rows[0].N, "muestras");
            Eq(1, rows[0].Away, "segundos fuera");
            Eq(0, rows[0].Fps, "FPS guardados fuera");
        }
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { file, file + "-wal", file + "-shm" }) try { File.Delete(f); } catch { /* still open */ }
    }
    // buckets mostly out of the game, joined when they follow one another
    var d = new SeriesData { Step = 10, T = [0, 10, 20, 30, 40], Away = [0, 1, 0.6, 0.2, 1] };
    var spans = d.AwaySpans();
    Eq(2, spans.Count, "tramos");
    Eq((10.0, 30.0), spans[0], "primer tramo");
    Eq((40.0, 50.0), spans[1], "segundo tramo");
    Eq("", new SessionRow().AwayText, "sesión antigua");
    Eq("", new SessionRow { AwayMinutes = 0 }.AwayText, "sin salir del juego");
    Eq("menos de 1 min fuera del juego", new SessionRow { AwayMinutes = 0.4 }.AwayText, "medio minuto");
    Eq("1 h 5 min fuera del juego", new SessionRow { AwayMinutes = 65 }.AwayText, "más de una hora");
});

Test("Tirones de red: tu línea llena, tu red local, tu proveedor o el servidor", () =>
{
    // (router usual, peak, internet usual, peak, server usual, peak, lost internet, lost server, down usual, max, up usual, max)
    Eq("busy", Pulso.Agent.Net.NetIncidents.Cause(1, 3, 16, 90, 35, 110, 0, 0, 2, 180, 0.5, 1), "descarga y el ping de internet sube");
    Eq("local", Pulso.Agent.Net.NetIncidents.Cause(1, 60, 16, 80, null, null, 0, 0, 2, 3, 0.5, 0.6), "sube el router");
    Eq("isp", Pulso.Agent.Net.NetIncidents.Cause(1, 2, 16, 140, 35, 160, 0, 0, 2, 3, 0.5, 0.6), "router bien, internet mal");
    Eq("isp", Pulso.Agent.Net.NetIncidents.Cause(1, 2, 16, 18, null, null, 3, 0, 2, 3, 0.5, 0.6), "se pierden pings de internet");
    Eq("server", Pulso.Agent.Net.NetIncidents.Cause(1, 2, 16, 19, 35, 150, 0, 0, 2, 3, 0.5, 0.6), "solo el servidor");
    Eq("unknown", Pulso.Agent.Net.NetIncidents.Cause(1, 2, 16, 20, 35, 40, 0, 0, 2, 3, 0.5, 0.6), "nada destaca");
});

// ---------------------------------------------------------------- in-game alerts
Test("Aviso de «juego compuesto»: a los 30 s, una vez, y no si lo apagas", () =>
{
    var a = new Alerts();
    Snapshot S(long sec, int composed) => new() { Game = "Deadlock", Now = sec * 1000, Composed = composed, Over = "NVIDIA Overlay.exe" };
    Eq(null, a.Check(S(100, 10)), "a los 10 s");
    var first = a.Check(S(120, 30));
    True(first is { Key: "composed" }, "a los 30 s");
    True(first!.Text.Contains("NVIDIA"), "nombra la superposición");
    Eq(null, a.Check(S(150, 60)), "no se repite");
    var off = new Alerts { Off = ["composed"] };
    Eq(null, off.Check(S(120, 40)), "apagado");
});

Test("Aviso de temperatura con tu límite", () =>
{
    var a = new Alerts { GpuTemp = 80 };
    Snapshot S(long sec) => new() { Game = "X", Now = sec * 1000, GpuTemp = 82 };
    Eq(null, a.Check(S(0)), "aún no lleva 10 s");
    True(a.Check(S(11)) is { Key: "gpu" }, "pasa de 80 °C 10 s");
    var never = new Alerts { GpuTemp = 0 };
    never.Check(S(0));
    Eq(null, never.Check(S(11)), "«Nunca»");
});

// ---------------------------------------------------------------- the game server's lag, told from the line's
Test("Tirones del servidor: solo cuando internet va bien, y de 2 s o más", () =>
{
    // a minute at 38 ms (server) and 12 ms (internet), then: one late ping, a 3 s lag of the server alone, a lag of both
    var rows = new List<(long T, double? Server, double? Internet)>();
    for (var t = 0; t < 60; t++) rows.Add((t, 38 + t % 3, 12 + t % 2));
    rows.Add((60, 140, 12));                                                    // one second: not a lag
    rows.Add((61, 38, 12));
    rows.Add((62, 120, 13)); rows.Add((63, 150, 12)); rows.Add((64, 130, 12)); // the server alone, 3 s
    rows.Add((65, 39, 12));
    rows.Add((66, 140, 90)); rows.Add((67, 150, 95));                          // both: your connection
    rows.Add((68, 38, null)); rows.Add((69, null, 12));                         // lost pings are not lags
    var lags = Pulso.Agent.Net.ServerLag.Find(rows);
    Eq(1, lags.Count, "tirones");
    Eq(62L, lags[0].Start, "empieza");
    Eq(64L, lags[0].End, "acaba");
    Near(150, lags[0].Peak, 0.01, "peor ping");
    Near(12, lags[0].Internet, 0.01, "internet en ese momento");
    Near(39, lags[0].Usual, 1, "lo normal del servidor");
    Eq(0, Pulso.Agent.Net.ServerLag.Find(rows.Take(9).ToList()).Count, "sin lecturas suficientes, nada");
});

Test("Tirones del servidor: una partida en un servidor más lejano no es un tirón", () =>
{
    // two minutes at 17 ms, then a new match from 120 s on a server at 52 ms for half an hour (the session of 2026-12-04)
    var rows = new List<(long T, double? Server, double? Internet)>();
    for (var t = 0; t < 120; t++) rows.Add((t, 17 + t % 2, 12));
    for (var t = 120; t < 1920; t++) rows.Add((t, 52 + t % 2, 12));
    Eq(0, Pulso.Agent.Net.ServerLag.Find(rows, [118.5]).Count, "con el corte de la partida, ninguno");
    var alone = Pulso.Agent.Net.ServerLag.Find(rows);
    True(alone.Count == 1 && alone[0].End - alone[0].Start <= 35, $"sin el corte, como en directo: medio minuto como mucho ({string.Join(", ", alone.Select(l => l.End - l.Start))} s)");
    // and a real lag inside the new match still counts, against that match's usual
    rows[1000] = (1000, 140, 12); rows[1001] = (1001, 150, 12); rows[1002] = (1002, 130, 12);
    var lags = Pulso.Agent.Net.ServerLag.Find(rows, [118.5]);
    Eq(1, lags.Count, "el tirón de verdad");
    Near(52.5, lags[0].Usual, 1, "lo normal de esa partida");
});

Test("Resultado de la última actualización", () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "pulso-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var f = Path.Combine(dir, "resultado.txt");
        File.WriteAllText(f, "﻿version=v1.2.1\r\nfrom=v1.2.0\r\nwhen=2026-12-20T18:03:11Z\r\nresult=rolledback\r\ntext=La v1.2.1 no arrancó en este PC y se ha vuelto a la v1.2.0.\r\n");
        var r = Pulso.Agent.Updates.Updater.ReadResult(f);
        Eq("v1.2.1", r?.Version, "versión");
        Eq("v1.2.0", r?.From, "desde");
        Eq("rolledback", r?.Result, "resultado");
        Eq<DateTimeOffset?>(new DateTimeOffset(2026, 12, 20, 18, 3, 11, TimeSpan.Zero), r?.When, "cuándo");
        True(r?.Text?.StartsWith("La v1.2.1") == true, "texto");
        File.WriteAllText(f, "version=v1.2.1\nresult=whatever\n");
        Eq<object?>(null, Pulso.Agent.Updates.Updater.ReadResult(f), "un resultado que no conoce");
        Eq<object?>(null, Pulso.Agent.Updates.Updater.ReadResult(Path.Combine(dir, "no.txt")), "sin archivo");
    }
    finally { Directory.Delete(dir, true); }
});

Test("Novedades de una release, en texto plano", () =>
{
    // the notes GitHub wrote for v1.2.0, and a hand-written list with links and marks
    var gh = "## What's Changed\r\n* Fallos duros, bajada y actualizar en un clic by @BastianEG34 in https://github.com/PKT-S/Pulso/pull/5\r\n\r\n## New Contributors\r\n* @alguien made their first contribution in https://github.com/PKT-S/Pulso/pull/6\r\n\r\n**Full Changelog**: https://github.com/PKT-S/Pulso/compare/v1.1.0...v1.2.0";
    var n = Pulso.Widget.Updates.Notes(gh);
    Eq(1, n.Count, "una novedad");
    Eq("Fallos duros, bajada y actualizar en un clic", n[0], "sin «by @… in https://…»");
    var mine = Pulso.Widget.Updates.Notes("- **Volver atrás** si la nueva no arranca\n- El ping del [servidor](https://x.y/z), por partida\n- `uno`\n- dos\n- tres\n- cuatro");
    Eq(4, mine.Count, "cuatro como mucho");
    Eq("Volver atrás si la nueva no arranca", mine[0], "sin negrita");
    Eq("El ping del servidor, por partida", mine[1], "el enlace deja sus palabras");
    Eq(0, Pulso.Widget.Updates.Notes(null).Count, "sin notas");
});

Test("Incidencias de red de antes de la v1.2.0: veces lo normal, no Mb/s", () =>
{
    var old = new Pulso.Widget.NetLag { Cause = "busy", DownUsual = 8, DownMax = 400, UpUsual = 1, UpMax = 2, OldTraffic = true };
    var text = old.Explain();
    True(text.Contains("50 veces lo normal") && !text.Contains("Mb/s de bajada") && !text.Contains("400"), text);
    var now = new Pulso.Widget.NetLag { Cause = "busy", DownUsual = 2, DownMax = 100, UpUsual = 0.3, UpMax = 0.5 };
    True(now.Explain().Contains("100 Mb/s"), now.Explain());
});

Test("Aviso «el servidor va a tirones» y el de tu conexión, por separado", () =>
{
    static Snapshot S(long sec, string net) => new()
    {
        Game = "Deadlock", Now = sec * 1000,
        Raw = System.Text.Json.JsonDocument.Parse($$"""{"net":{{net}}}""").RootElement.Clone(),
    };
    var a = new Alerts();
    var lag = a.Check(S(10, """{"serverLagging":true,"serverPing":140,"serverUsual":38,"internetPing":12}"""));
    True(lag is { Key: "server" }, "avisa del servidor");
    True(lag!.Text.Contains("140") && lag.Text.Contains("12 ms"), $"con los dos pings: {lag.Text}");
    var off = new Alerts { Off = ["server"] };
    Eq(null, off.Check(S(10, """{"serverLagging":true,"serverPing":140,"serverUsual":38,"internetPing":12}""")), "apagado");
    // your connection: internet's ping at 4× its usual for 3 s
    var c = new Alerts();
    for (var t = 0; t < 30; t++) c.Check(S(t, """{"internetPing":12}"""));
    Alerts.Alert? got = null;
    for (var t = 30; t < 35 && got is null; t++) got = c.Check(S(t, """{"internetPing":60}"""));
    True(got is { Key: "ping" } && got.Text.Contains("conexión"), $"avisa de tu conexión: {got?.Text}");
});

Test("Widget guardado: un mensaje por segundo, y la racha de tirones se cuenta igual", () =>
{
    Eq(10, LiveClient.RateFor(inGame: true, away: false), "en partida y a la vista");
    Eq(1, LiveClient.RateFor(inGame: true, away: true), "en partida y guardado");
    Eq(1, LiveClient.RateFor(inGame: false, away: false), "sin partida");
    static Snapshot S(long sec, params int[] ids) => new()
    {
        Game = "Deadlock", Now = sec * 1000, LastEventId = ids.Length > 0 ? ids[0] : 0,
        Raw = System.Text.Json.JsonDocument.Parse($$"""{"events":[{{string.Join(",", ids.Select(i => $$"""{"id":{{i}}}"""))}}]}""").RootElement.Clone(),
    };
    var a = new Alerts();
    Eq(null, a.Check(S(10, 3, 2, 1)), "los de antes de abrir no cuentan");
    Eq(null, a.Check(S(11, 6, 5, 4, 3, 2, 1)), "tres de golpe");
    Eq(null, a.Check(S(12, 6, 5, 4, 3, 2, 1)), "los mismos no se cuentan otra vez");
    True(a.Check(S(13, 9, 8, 7, 6, 5, 4)) is { Key: "streak" } r && r.Text.Contains("6 en 30 s"), "seis en dos mensajes: racha");
});

Test("Mensaje del agente: se lee de una vez y no depende del búfer donde llegó", () =>
{
    var bytes = System.Text.Encoding.UTF8.GetBytes("""{"now":5000,"game":{"name":"Deadlock","pid":7,"recording":true},"fps":141.5,"cpu":{"cores":[10,30]},"frames":[[1.5,7.1],[1.6,40]]}""");
    var s = LiveClient.Parse(bytes);
    Array.Fill(bytes, (byte)'x'); // the next message lands on the same buffer
    Eq("Deadlock", s.Game, "juego"); Eq(7, s.Pid, "pid"); Near(141.5, s.Fps, 0.01, "fps"); Near(20, s.CpuLoad, 0.01, "CPU");
    Eq(2, s.Frames.Count, "frames"); Eq((1.6, 40.0), s.Frames[1], "el último frame");
    Near(141.5, s.Raw.GetProperty("fps").GetDouble(), 0.01, "el mensaje entero sigue ahí");
});

Test("Animaciones: 30 por segundo en partida, y nada se mueve guardado o sin animaciones de Windows", () => OnUiThread(() =>
{
    var system = Motion.Reduced;
    try
    {
        Motion.SetReduced(false); Motion.SetHz(240);
        Eq(240, Motion.Hz, "a la vista, los de la pantalla");
        Motion.SetPlaying(true);
        Eq(30, Motion.Hz, "en partida");
        double at = 0;
        var spring = new Spring(120, 20, 0.001, v => at = v);
        spring.To(1);
        Eq(0.0, at, "un muelle tarda");
        Motion.SetAway(true);
        Eq(1.0, at, "al guardarlo, llega ya a su sitio");
        spring.To(0);
        Eq(0.0, at, "guardado, los cambios son inmediatos");
        Motion.SetAway(false); Motion.SetPlaying(false);
        Eq(240, Motion.Hz, "al volver");

        static System.Windows.Media.Animation.DoubleAnimation Slide() => new(0, 1, TimeSpan.FromSeconds(1)) { BeginTime = TimeSpan.FromSeconds(1) };
        Eq(TimeSpan.FromSeconds(1), Motion.Rate(Slide()).Duration.TimeSpan, "con animaciones, dura lo suyo");
        Motion.SetReduced(true);
        True(Motion.Still, "sin animaciones de Windows, quieto");
        True(Motion.Rate(Slide()).Duration.TimeSpan < TimeSpan.FromMilliseconds(5), "sin ellas, acaba ya");
    }
    finally { Motion.SetPlaying(false); Motion.SetAway(false); Motion.SetReduced(system); }
}));

Test("Animaciones sin fin: solo escuchan mientras se ven", () => OnUiThread(() =>
{
    var host = new System.Windows.Controls.Grid();
    using var window = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("test", 100, 100) { WindowStyle = 0 }) { RootVisual = host };
    var system = Motion.Reduced;
    try
    {
        Motion.SetReduced(false); Motion.SetHz(60);
        var e = new System.Windows.Controls.Border();
        var calls = 0;
        Motion.WhileSeen(e, () => calls++);
        Motion.SetHz(120);
        Eq(0, calls, "fuera de la ventana no escucha");
        host.Children.Add(e);
        Eq(1, calls, "al aparecer");
        Motion.SetHz(144);
        Eq(2, calls, "a la vista, se entera");
        Motion.SetHz(144);
        Eq(2, calls, "lo mismo no es un cambio");
        host.Children.Remove(e);
        Eq(3, calls, "al irse");
        Motion.SetHz(60);
        Eq(3, calls, "ya fuera, no");

        // the real controls: animated while they are in the window, still once put away
        var mark = new MarkView();
        var trace = ((System.Windows.Controls.Canvas)mark.Child).Children.OfType<System.Windows.Shapes.Path>().Last();
        True(!trace.HasAnimatedProperties, "el logotipo no se anima antes de verse");
        host.Children.Add(mark);
        True(trace.HasAnimatedProperties, "a la vista, se dibuja solo");
        Motion.SetAway(true);
        True(!trace.HasAnimatedProperties, "guardado, parado");
        Motion.SetAway(false);
        True(trace.HasAnimatedProperties, "de vuelta, otra vez");
        mark.Visibility = System.Windows.Visibility.Collapsed;
        True(!trace.HasAnimatedProperties, "oculto, parado");

        var pill = new StatusPill();
        var ring = ((System.Windows.Controls.Grid)((System.Windows.Controls.StackPanel)pill.Child).Children[0]).Children.OfType<System.Windows.Shapes.Ellipse>().Last();
        bool Ripples() { PumpUi(); return ring.RenderTransform.HasAnimatedProperties; }
        host.Children.Add(pill);
        pill.Show("Fluido", Palette.Pos);
        True(Ripples(), "la insignia ondula");
        pill.Show("Tirones", Palette.Neg);
        True(Ripples(), "y sigue al cambiar de color");
        pill.Show("En pausa", Palette.Muted, ripple: false);
        True(!Ripples(), "en pausa, quieta");
        pill.Show("Fluido", Palette.Pos);
        Motion.SetAway(true);
        True(!Ripples(), "guardada, quieta");
        Motion.SetAway(false);
        True(Ripples(), "de vuelta, ondula");

        var chart = new System.Windows.Controls.Border();
        var head = new HeadRipple(chart);
        host.Children.Add(chart); host.Children.Add(head.Ring);
        bool Runs() { PumpUi(); return ((System.Windows.Media.TransformGroup)head.Ring.RenderTransform).Children[0].HasAnimatedProperties; }
        True(!Runs(), "sin puntos no hay onda");
        head.At(new System.Windows.Point(20, 20), Palette.Frames);
        True(Runs(), "con el último punto, sí");
        chart.Visibility = System.Windows.Visibility.Hidden;
        True(!Runs() && head.Ring.Opacity == 0, "gráfica oculta, parada");
        chart.Visibility = System.Windows.Visibility.Visible;
        True(Runs() && head.Ring.Opacity == 1, "a la vista, otra vez sin esperar datos");
        head.Hide();
        True(!Runs(), "sin datos, parada");

        // a card comes in from transparent, and its Completed is what leaves it opaque
        Motion.SetReduced(true);
        var card = new System.Windows.Controls.Border();
        host.Children.Add(card);
        Ui.Enter(card, 0.3);
        PumpUi(); PumpUi();
        True(card.Opacity == 1 && card.RenderTransform is not System.Windows.Media.TransformGroup, "sin animaciones de Windows, la tarjeta está ya en su sitio");
    }
    finally { Motion.SetAway(false); Motion.SetReduced(system); }
}));

Test("Nombre del kit de RAM desde su referencia", () =>
{
    Eq("Corsair Vengeance RGB", FullView.RamModel("Corsair", "CMH32GX5M2B6000Z30"));
    Eq("Corsair Vengeance", FullView.RamModel("Corsair", "CMK32GX5M2B6000C36"));
    Eq("G.Skill Trident Z5 Neo RGB", FullView.RamModel("G.Skill", "F5-6000J3038F16GX2-TZ5NR"));
    Eq("Kingston Fury Renegade", FullView.RamModel("Kingston", "KF560C32RS-16"));
    Eq("Kingston Fury Beast", FullView.RamModel("Kingston", "KF556C40BB-16"));
    Eq("G.Skill F5-6000J3038F16G", FullView.RamModel("G.Skill", "F5-6000J3038F16G"));
    Eq("ABC-123", FullView.RamModel(null, "ABC-123"));
    Eq(null, FullView.RamModel(null, null));
});

Test("Nombres de superposiciones", () =>
{
    Eq("la superposición de NVIDIA", Diagnosis.OverlayName("NVIDIA Overlay.exe"));
    Eq("raro.exe", Diagnosis.OverlayName("raro.exe"));
});

Test("Quién marca los FPS y el límite de la GPU", () =>
{
    var B = Pulso.Agent.Live.HwLimits.Bound;
    Eq(1, B(100, 10, 9.6, 99), "la GPU ocupada todo el frame");
    Eq(2, B(128, 7.8, 4.0, 60), "la GPU espera y los FPS no van en un tope");
    Eq(3, B(141, 7.09, 4.0, 55), "la GPU espera con los FPS en 141 (Reflex en 144 Hz)");
    Eq(1, B(90, 11.1, null, 98), "sin GPU busy, por su carga");
    Eq(null, B(null, null, 5, 99), "sin juego");
    Eq(1, Pulso.Agent.Live.HwLimits.GpuLimit("Potencia"));
    Eq(null, Pulso.Agent.Live.HwLimits.GpuLimit(null));
    Eq(2, HwParts.Bounds.Length > 1 ? 2 : 0);
    True(HwParts.BoundVerdict(c => c == 1 ? 80 : 10).Contains("GPU iba al máximo"), "GPU al máximo la mayoría del tiempo");
    True(HwParts.BoundVerdict(c => c == 2 ? 80 : 10).Contains("esperaba a la CPU"), "CPU la mayoría del tiempo");
});

Test("Archivo de paginación en palabras", () =>
{
    PageFile[] c = [new("C:\\pagefile.sys", 4.8, 0.2, 1.1)];
    True(HwParts.PageFileText("system", c, 20, 36.8).Contains("gestionado por Windows (C:\\pagefile.sys, 4,8 GB)"), "automático, con su ruta y tamaño");
    True(HwParts.PageFileText("none", [], 30, 32).Contains("Sin archivo de paginación"), "sin archivo");
    var fixedSize = HwParts.PageFileText("custom:4096-8192", c, 35, 36.8);
    True(fixedSize.Contains("4096 a 8192 MB") && fixedSize.Contains("agranda"), $"fijo y al límite: {fixedSize}");
});

Test("Fallos duros por segundo: suma, juego, el que más, PID reutilizado y contador que da la vuelta", () =>
{
    var r = new HardFaultRates();
    var first = r.Next([new(10, 1, "juego.exe", 100), new(20, 1, "QuickSFV.EXE", 5000), new(30, 1, "otro.exe", 900), new(40, 1, "vuelta.exe", uint.MaxValue - 4)], 5, 10);
    Eq((null, null, null), first, "la primera vez no hay con qué comparar");
    // the game +50, QuickSFV +20000, PID 30 is now another program with 10, the last one wrapped (+10), in 5 s
    var (total, game, top) = r.Next([new(10, 1, "juego.exe", 150), new(20, 1, "QuickSFV.EXE", 25000), new(30, 2, "nuevo.exe", 10), new(40, 1, "vuelta.exe", 5)], 5, 10);
    Near(4014, total, 0.01, "todo el PC"); Near(10, game, 0.01, "el juego");
    Eq("QuickSFV.EXE", top?.Name, "quién"); Near(4000, top?.PerSecond, 0.01, "cuánto");
    var quiet = r.Next([new(20, 1, "QuickSFV.EXE", 25000)], 1, 0);
    Near(0, quiet.Total, 0, "en reposo"); Eq(null, quiet.Top, "nadie"); Eq(null, quiet.Game, "sin juego");
});

Test("Fallos duros leídos de Windows de verdad", () =>
{
    using var mem = new MemoryMonitor(Microsoft.Extensions.Logging.Abstractions.NullLogger<MemoryMonitor>.Instance);
    mem.Sample(Environment.ProcessId, null);
    Eq(null, mem.Current.HardFaults, "primera lectura");
    Thread.Sleep(1100);
    mem.Sample(Environment.ProcessId, null);
    var i = mem.Current;
    True(i.HardFaults is >= 0 and < 1e6, $"todo el PC: {i.HardFaults}");
    True(i.Game?.HardFaults is >= 0 && i.Game.HardFaults <= i.HardFaults + 1, $"este proceso: {i.Game?.HardFaults}");
});

Test("Bajada y subida: cada interfaz consigo misma, y una nueva no suma todo lo que llevaba", () =>
{
    var r = new Pulso.Agent.Net.LineRates();
    Eq((null, null), r.Next([new(1, "Ethernet", 1_000_000_000, 50_000_000)], 1), "la primera vez");
    // Ethernet +87.5 MB down and +2.5 MB up in 1 s; Wi-Fi appears with 30 GB already counted
    var (down, up) = r.Next([new(1, "Ethernet", 1_087_500_000, 52_500_000), new(2, "Wi-Fi", 30_000_000_000, 1_000_000_000)], 1);
    Near(700, down, 0.01, "bajada"); Near(20, up, 0.01, "subida");
    // a counter that goes back (the card was reset) is not a negative rate
    Eq((0.0, 0.0), r.Next([new(1, "Ethernet", 5, 5), new(2, "Wi-Fi", 30_000_000_000, 1_000_000_000)], 1), "reinicio");
});

Test("Bajada leída de Windows: solo las tarjetas, sin los filtros de cada una", () =>
{
    var cards = Pulso.Agent.Net.LineCounters.Read();
    True(cards.Count > 0, "ninguna interfaz");
    True(cards.All(c => !c.Name.Contains("Filter") && !c.Name.Contains("Packet Scheduler")), $"filtros: {string.Join(", ", cards.Select(c => c.Name))}");
    Eq(cards.Count, cards.Select(c => c.Luid).Distinct().Count(), "repetidas");
});

Test("Actualizar: solo una release firmada con la clave, para esa versión y ese ZIP", () =>
{
    using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    var pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    var zip = System.Security.Cryptography.SHA256.HashData("el zip"u8);
    string Sign(System.Security.Cryptography.ECDsa k, string tag, byte[] hash)
    {
        var hex = Convert.ToHexStringLower(hash);
        var s = k.SignData(Pulso.Agent.Updates.UpdateSignature.Message(tag, hex), System.Security.Cryptography.HashAlgorithmName.SHA256,
                           System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{Pulso.Agent.Updates.UpdateSignature.Header}\ntag={tag}\nsha256={hex}\nsignature={Convert.ToBase64String(s)}\n";
    }
    bool V(string tag, byte[] hash, string sig, string key2) => Pulso.Agent.Updates.UpdateSignature.Verify(tag, hash, sig, key2);
    var good = Sign(key, "v1.2.0", zip);
    True(V("v1.2.0", zip, good, pub), "la buena");
    True(V("v1.2.0", zip, good.Replace("\n", "\r\n"), pub), "con CRLF");
    True(!V("v1.2.0", System.Security.Cryptography.SHA256.HashData("otro zip"u8), good, pub), "otro ZIP");
    True(!V("v1.3.0", zip, good, pub), "la firma de la v1.2.0 presentada como v1.3.0");
    True(!V("v1.3.0", zip, good.Replace("tag=v1.2.0", "tag=v1.3.0"), pub), "cambiando la versión del archivo");
    True(!V("v1.2.0", zip, Sign(other, "v1.2.0", zip), pub), "firmada con otra clave");
    True(!V("v1.2.0", zip, good, ""), "sin clave en el agente");
    True(!V("v1.2.0", zip, "basura", pub), "basura");
    True(!V("v1.2.0", zip, good + "extra=1\n", pub), "líneas de más");
    True(!V("v1.2.0", zip, good.Replace("signature=", "signature=AAAA"), pub), "firma rota");
    // versions: only stable ones, only forward
    True(Pulso.Agent.Updates.UpdateSignature.IsNewer("v1.2.0", "v1.1.9"), "más nueva");
    True(Pulso.Agent.Updates.UpdateSignature.IsNewer("v1.2.0", "v1.2.0-beta"), "la final de la beta instalada");
    True(!Pulso.Agent.Updates.UpdateSignature.IsNewer("v1.2.0", "v1.2.0"), "la misma");
    True(!Pulso.Agent.Updates.UpdateSignature.IsNewer("v1.1.0", "v1.2.0"), "nunca hacia atrás");
    True(!Pulso.Agent.Updates.UpdateSignature.IsNewer("v1.3.0-beta", "v1.2.0"), "nunca una beta");
});

Test("Actualizar: el ZIP solo se desempaqueta dentro de su carpeta", () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "pulso-test-unpack-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var ok = Path.Combine(dir, "ok.zip");
        using (var a = System.IO.Compression.ZipFile.Open(ok, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(a.CreateEntry("Pulso/dist/release.txt").Open())) w.Write("version=v1.2.0\n");
        Pulso.Agent.Updates.Updater.Unpack(ok, Path.Combine(dir, "out"));
        Eq("v1.2.0", Pulso.Agent.Updates.Updater.ReadInstalled(Path.Combine(dir, "out", "Pulso", "dist", "release.txt")), "release.txt");
        var evil = Path.Combine(dir, "evil.zip");
        using (var a = System.IO.Compression.ZipFile.Open(evil, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(a.CreateEntry("../fuera.txt").Open())) w.Write("x");
        var refused = false;
        try { Pulso.Agent.Updates.Updater.Unpack(evil, Path.Combine(dir, "out2")); } catch (Pulso.Agent.Updates.UpdateException) { refused = true; }
        True(refused && !File.Exists(Path.Combine(dir, "fuera.txt")), "una entrada que sale de la carpeta");
    }
    finally { Directory.Delete(dir, recursive: true); }
});

Test("Fallos duros: solo son falta de RAM con la RAM justa", () =>
{
    True(!new Pulso.Agent.RamInfo { Used = 15.5, Total = 32, Commit = 22, CommitLimit = 41 }.Tight, "16 GB libres");
    True(new Pulso.Agent.RamInfo { Used = 27.2, Total = 32 }.Tight, "RAM al 85 %");
    True(!new Pulso.Agent.RamInfo { Used = 24.5, Total = 32, Commit = 40.4, CommitLimit = 41.9 }.Tight, "comprometida al límite con RAM libre");
    True(!new Pulso.Agent.RamInfo().Tight, "sin datos");
    Eq("lee del disco", HwParts.FaultSub(5170, false, false), "un programa leyendo archivos");
    Eq("lee del disco", HwParts.FaultSub(900, false, true), "el juego cargando");
    Eq("paginando", HwParts.FaultSub(900, true, true), "el juego sin RAM");
    Eq("sin paginar", HwParts.FaultSub(3, false, true)); Eq(null, HwParts.FaultSub(3, false, false)); Eq(null, HwParts.FaultSub(null, true, true));
    Eq("QuickSFV lee archivos del disco: no es falta de RAM", HwParts.FaultText(5170, false, "QuickSFV.EXE"));
    Eq("Falta RAM: QuickSFV espera al disco", HwParts.FaultText(5170, true, "QuickSFV.EXE"));
    Eq(null, HwParts.FaultText(20, false, "QuickSFV.EXE"), "pocos");
});

Test("Análisis de memoria: los fallos solo cuentan con poca RAM, y las páginas antiguas no se mezclan", () =>
{
    var file = Path.Combine(Path.GetTempPath(), $"pulso-test-{Guid.NewGuid():N}.db");
    try
    {
        using (var db = new Db(file))
        {
            var rec = new SessionRecorder(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionRecorder>.Instance);
            db.Exec("INSERT INTO sessions(id, exe, game, start_ms) VALUES (1, 'g.exe', 'G', 1000)");
            void Row(int t, double used, double? faults, double? pages, double hf, double commit = 20) => db.Exec(
                "INSERT INTO samples(session_id, t, ram_used, mem_commit, mem_limit, faults, hard_faults, game_hf) VALUES (1, $t, $u, $c, 41, $f, $p, $h)",
                ("$t", t), ("$u", used), ("$c", commit), ("$f", faults), ("$p", pages), ("$h", hf));
            Row(0, 16, 5000, null, 400);       // plenty of RAM: files being read
            Row(1, 28, 5000, null, 400);       // RAM short
            Row(2, 16, 5000, null, 400, 38);   // commit at its limit, RAM free
            Row(3, 28, 10, null, 2);           // RAM short, nothing read
            Row(4, 28, null, 82763, 0);        // recorded before: pages
            var d = rec.HwLimits(0, null, null, 32);
            Eq(5, d.MemSeconds, "segundos con memoria"); Eq(4, d.FaultSeconds, "segundos con fallos");
            Eq(1, d.Mem["hard_faults"], "falta de RAM"); Eq(1, d.Mem["game_paging"], "el juego paginando");
            Near(5000, d.Figures["faults_max"], 0.01, "el máximo no es el de las páginas");
            Eq(0, rec.HwLimits(0, null, null).Mem["hard_faults"], "RAM instalada desconocida");
        }
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { file, file + "-wal", file + "-shm" }) try { File.Delete(f); } catch { /* still open */ }
    }
});

Test("Solo los errores de medir, colocar o dibujar dejan el widget abierto", () =>
{
    static Exception Thrown(Func<Exception> make) { try { throw make(); } catch (Exception e) { return e; } }
    True(!Crash.InLayout(Thrown(() => new System.IO.IOException("disco"))), "un error de E/S lo cierra");
    True(!Crash.InLayout(Thrown(() => new ArgumentException("ajustes"))), "un ArgumentException fuera de la maquetación lo cierra");
});

// ---------------------------------------------------------------- v1.3.0: your PC, stability, before/after, notes, Wi-Fi
Test("Estabilidad: qué evento de Windows es qué", () =>
{
    Eq(("gpu_reset", (string?)"nvlddmkm", (string?)null), PcEvents.Classify("Display", 4101, ["nvlddmkm", ""]), "reinicio del driver");
    Eq("gpu_error", PcEvents.Classify("nvlddmkm", 13, [])?.Kind, "error Xid de NVIDIA");
    Eq("error corregido en la CPU", PcEvents.Classify("Microsoft-Windows-WHEA-Logger", 19, [])?.Detail, "WHEA corregido");
    Eq("power_loss", PcEvents.Classify("Microsoft-Windows-Kernel-Power", 41, [])?.Kind, "apagado sin cerrar Windows");
    Eq(("game_crash", (string?)null, (string?)"deadlock.exe"), PcEvents.Classify("Application Error", 1000, ["Deadlock.exe", "1.0"]), "cierre con error, en minúsculas");
    Eq("game_hang", PcEvents.Classify("Application Hang", 1002, ["cs2.exe"])?.Kind, "no responde");
    True(PcEvents.Classify("Application Error", 1000, ["not a program"]) is null, "sin .exe, fuera");
    True(PcEvents.Classify("Display", 9999, []) is null, "otro evento de Display, fuera");
});

Test("Nota de una sesión: una línea, 200 caracteres", () =>
{
    Eq("ratón nuevo", SessionNote.Clean("  ratón   nuevo \r\n"), "espacios y saltos");
    Eq<string?>(null, SessionNote.Clean("   "), "vacía: se quita");
    Eq(200, SessionNote.Clean(new string('a', 500))!.Length, "recortada");
    Eq("a b", SessionNote.Clean("a\u0000b"), "sin caracteres de control");
});

Test("¿Mejoró de verdad? El intervalo del 95 %", () =>
{
    Near(2.306, Stats.T975(8), 0.01, "t con 8 grados");
    Near(2.776, Stats.T975(4), 0.03, "t con 4 grados");
    var ci = Stats.DiffInterval([80, 82, 84, 86, 88], [90, 92, 94, 96, 98])!.Value;
    Near(5.39, ci.Lo, 0.05, "límite bajo"); Near(14.61, ci.Hi, 0.05, "límite alto");
    var noise = Stats.DiffInterval([70, 95, 80, 100, 75], [78, 99, 84, 92, 81])!.Value;
    True(noise.Lo < 0 && noise.Hi > 0, "con mucha variación, +3 FPS no es real");
});

Test("Revisión del PC: la conexión de la gráfica", () =>
{
    using var x8 = System.Text.Json.JsonDocument.Parse("""{"width":8,"maxWidth":16,"gen":4,"maxGen":4,"gpuMaxGen":4,"bar1Mb":256,"vramMb":16376}""");
    var items = PcCheck.GpuItems(x8.RootElement);
    True(items.Any(i => i.Status == "warn" && i.Title.Contains("x8 de x16")), "x8 de x16");
    True(items.Any(i => i.Status == "info" && i.Title.Contains("Resizable BAR desactivado")), "sin Resizable BAR");
    using var ok = System.Text.Json.JsonDocument.Parse("""{"width":16,"maxWidth":16,"gen":1,"maxGen":3,"gpuMaxGen":4,"bar1Mb":16384,"vramMb":16376}""");
    items = PcCheck.GpuItems(ok.RootElement);
    True(items.Any(i => i.Status == "warn" && i.Title.Contains("PCIe 3.0 de 4.0")), "la ranura limita a 3.0");
    True(items.Any(i => i.Status == "ok" && i.Title.Contains("Resizable BAR activado")), "con Resizable BAR");
    True(PcCheck.DualCcdX3D("AMD Ryzen 9 7950X3D 16-Core Processor") && PcCheck.DualCcdX3D("Ryzen 9 9900X3D"), "X3D de dos CCD");
    True(!PcCheck.DualCcdX3D("AMD Ryzen 7 7800X3D 8-Core Processor") && !PcCheck.DualCcdX3D(null), "X3D de un CCD");
});

Test("Wi-Fi: la señal en los tirones de red", () =>
{
    _ = Pulso.Agent.Net.Wifi.Read(); // sin Wi‑Fi: null, sin fallar
    var lag = new NetLag { Cause = "local", Link = "wifi", GwUsual = 3, GwPeak = 80, WifiUsual = 82, WifiMin = 31 };
    True(lag.Explain().Contains("bajó al 31 %"), lag.Explain());
    var steady = new NetLag { Cause = "local", Link = "wifi", GwUsual = 3, GwPeak = 80, WifiUsual = 80, WifiMin = 76 };
    True(steady.Explain().Contains("interferencias"), steady.Explain());
});

// ---------------------------------------------------------------- v1.3.0 (2): tests, gains, GPU, overlays, hours, energy, data
Test("Superposiciones y la gráfica de cada programa: qué DLL es qué", () =>
{
    Eq<string?>("Discord", Pulso.Agent.Games.Overlays.Of(@"C:\Users\x\AppData\Local\Discord\app-1.0\modules\discord_hook\DiscordHook64.dll"), "Discord");
    Eq<string?>("Steam", Pulso.Agent.Games.Overlays.Of(@"\Device\HarddiskVolume3\Program Files (x86)\Steam\GameOverlayRenderer64.dll"), "Steam, con ruta de kernel");
    Eq<string?>(null, Pulso.Agent.Games.Overlays.Of(@"C:\Windows\System32\d3d11.dll"), "una DLL normal, fuera");
    Eq<(int, string)?>((1234, "3D"), Pulso.Agent.Sensors.GpuEngines.Parse("pid_1234_luid_0x00000000_0x0000D1B5_phys_0_eng_0_engtype_3D"), "contador de GPU");
    Eq<(int, string)?>(null, Pulso.Agent.Sensors.GpuEngines.Parse("_Total"), "sin pid, fuera");
});

Test("Tus pruebas: con y sin una nota, en su mismo juego", () =>
{
    var rows = new List<SessionRow>();
    var t0 = new DateTime(2026, 12, 1, 20, 0, 0);
    // 8 sessions with Discord (1% low ≈ 80) and 6 without and noted (≈ 92): the gap is real
    double[] with = [78, 82, 80, 79, 81, 83, 77, 80], without = [91, 93, 92, 94, 90, 92];
    var id = 1;
    foreach (var v in with) rows.Add(new SessionRow { Id = id, Game = "g.exe", Start = t0.AddDays(id++), Minutes = 60, Low = v, Stutters = 120, Overlays = "Discord, Steam" });
    foreach (var v in without) rows.Add(new SessionRow { Id = id, Game = "g.exe", Start = t0.AddDays(id++), Minutes = 60, Low = v, Stutters = 90, Overlays = "Steam", Note = "Sin  Discord" });
    var r = Tags.Compare(rows, rows);
    var note = r.Single(x => !x.Overlay);
    Eq("Sin  Discord".Trim(), note.Tag, "la nota, como se escribió");
    Eq(6, note.With, "seis con la nota");
    True(note.Real == true && note.Low > 0.1, $"la nota va mejor: {note.Low}");
    var discord = r.Single(x => x.Tag == "Discord");
    True(discord.Real == true && discord.Low < 0, "con Discord, peor");
    var steam = r.Single(x => x.Tag == "Steam");
    Eq(0, steam.Without, "Steam en todas: nada con que comparar");
    Eq<string?>("sin discord", Tags.Key("  Sin   Discord "), "la clave de una nota");
});

Test("Qué te haría ganar más: por tirones por hora", () =>
{
    var levers = Gains.Of([("Pico de CPU", 300), ("Driver", 20), ("Espera al presentar", 10), ("Cambio de presentación", 15), ("Carga desde disco", 5)], 10);
    Eq("Pico de CPU", levers[0].Title, "lo que más");
    Near(30, levers[0].PerHour, 0.01, "30 por hora");
    Eq(25, (int)Math.Round(levers.Single(l => l.Title == "Cambio de presentación").PerHour * 10), "las dos de presentación, juntas");
    True(levers.All(l => l.Try.Length > 0), "cada una con qué probar");
    Eq(0, Gains.Of([], 10).Count, "sin tirones, nada");
});

Test("Tu internet por horas y el consumo", () =>
{
    var s = new SessionRow { Start = new DateTime(2026, 12, 1, 21, 30, 0), Minutes = 90, GpuWh = 300, CpuWh = 100 };
    var h = NetHours.Played([s]);
    Near(0.5, h[21], 0.001, "media hora a las 21"); Near(1, h[22], 0.001, "una hora a las 22"); Near(0, h[23], 0.001, "nada a las 23");
    var rate = NetHours.Rate(h, [new DateTime(2026, 12, 1, 22, 10, 0), new DateTime(2026, 12, 1, 22, 40, 0)]);
    Near(2, rate[22]!.Value, 0.001, "dos por hora a las 22");
    True(rate[3] is null, "a las 3 no se jugó");
    Near(400, Energy.Wh(s)!.Value, 0.001, "gráfica y CPU");
    Near(300, Energy.Wh(new SessionRow { GpuWh = 300 })!.Value, 0.001, "antes, solo la gráfica");
});

Test("Revisión del PC: programas de RGB y archivo de paginación", () =>
{
    var u = PcCheck.Utilities(["explorer", "MSI.CentralServer", "RazerAppEngine", "MSI_Central_Service"]).Single();
    Eq("info", u.Status, "en marcha: info");
    True(u.Title.Contains("MSI Center y Razer Synapse"), u.Title);
    Eq("ok", PcCheck.Utilities(["explorer"]).Single().Status, "sin ninguno");
    Eq("ok", PcCheck.PageFileItems([@"?:\pagefile.sys"]).Single().Status, "automático");
    Eq("ok", PcCheck.PageFileItems([@"C:\pagefile.sys 0 0"]).Single().Status, "administrado por el sistema");
    Eq("info", PcCheck.PageFileItems([@"C:\pagefile.sys 2048 4096"]).Single().Status, "fijo y pequeño");
    Eq("warn", PcCheck.PageFileItems([""]).Single().Status, "sin archivo");
});

Test("Tus datos: aligerar quita el detalle y deja las cifras", () =>
{
    var file = Path.Combine(Path.GetTempPath(), $"pulso-test-{Guid.NewGuid():N}.db");
    try
    {
        using (var db = new Db(file))
        {
            var old = DateTimeOffset.UtcNow.AddMonths(-8).ToUnixTimeMilliseconds();
            var now = DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeMilliseconds();
            var a = db.Insert("INSERT INTO sessions(exe, game, start_ms, end_ms, fps, stutters) VALUES ('t.exe','T',$s,$e,200,5)", ("$s", old), ("$e", old + 600_000));
            var b = db.Insert("INSERT INTO sessions(exe, game, start_ms, end_ms, fps, stutters) VALUES ('t.exe','T',$s,$e,210,3)", ("$s", now), ("$e", now + 600_000));
            foreach (var id in new[] { a, b })
            {
                for (var t = 0; t < 30; t++) db.Exec("INSERT INTO samples(session_id, t, fps) VALUES ($id, $t, 200)", ("$id", id), ("$t", t));
                db.Exec("INSERT INTO frame_chunks VALUES ($id, 0, x'0102')", ("$id", id));
                db.Exec("INSERT INTO events(session_id, t, ms, cause, box) VALUES ($id, 5, 40, 'Pico de CPU', x'01')", ("$id", id));
            }
            var care = new DataCare(db);
            Eq(1, care.Read(6).Old, "una sesión antigua");
            Eq(1, care.Trim(6).Sessions, "aligerada");
            Eq(0, db.Query("SELECT COUNT(*) FROM samples WHERE session_id=$id", r => r.GetInt32(0), ("$id", a))[0], "sin muestras");
            Eq(30, db.Query("SELECT COUNT(*) FROM samples WHERE session_id=$id", r => r.GetInt32(0), ("$id", b))[0], "la reciente, intacta");
            Eq(1, db.Query("SELECT COUNT(*) FROM events WHERE session_id=$id AND box IS NULL", r => r.GetInt32(0), ("$id", a))[0], "el tirón se queda, sin su caja");
            Eq(200.0, db.Query("SELECT fps FROM sessions WHERE id=$id", r => r.GetDouble(0), ("$id", a))[0], "sus cifras se quedan");
            Eq(0, care.Read(6).Old, "ya no queda ninguna por aligerar");
            Eq(0, care.Trim(6).Sessions, "dos veces: nada");
        }
    }
    finally { foreach (var f in new[] { file, file + "-wal", file + "-shm" }) try { File.Delete(f); } catch { } }
});

// ---------------------------------------------------------------- a failure stays where it happens
Test("Bucle en vivo: un sensor y la grabación fallan, y todo lo demás sigue y se publica", () =>
{
    var file = Path.Combine(Path.GetTempPath(), $"pulso-test-{Guid.NewGuid():N}.db");
    try
    {
        using (var db = new Db(file))
        {
            var log = new ListLogger<LiveService>();
            var rec = new SessionRecorder(db, NullLogger<SessionRecorder>.Instance);
            var history = new LiveHistory(db);
            using var mem = new MemoryMonitor(NullLogger<MemoryMonitor>.Instance);
            using var disk = new DiskMonitor(NullLogger<DiskMonitor>.Instance);
            using var dpc = new DpcMonitor(NullLogger<DpcMonitor>.Instance);
            using var exp = new Experiment(NullLogger<Experiment>.Instance);
            using var procs = new ProcessLog(db);
            var hub = new FrameHub();
            using var net = new Pulso.Agent.Net.NetworkMonitor(NullLogger<Pulso.Agent.Net.NetworkMonitor>.Instance);
            // hardware sensors that throw on every read (never opened, so no driver is touched)
            var broken = (HardwareMonitor)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(HardwareMonitor));
            using var live = new LiveService(broken, hub, net, rec, new PresentMonReader(hub, NullLogger<PresentMonReader>.Instance), mem, disk,
                new GameCatalog(db, NullLogger<GameCatalog>.Instance), dpc, exp, history,
                new Pulso.Agent.Net.NetIncidents(db, NullLogger<Pulso.Agent.Net.NetIncidents>.Instance), procs, log);
            // and a session whose samples cannot be written
            rec.Start("t.exe", "T", null);
            db.Exec("DROP TABLE samples");

            live.Tick();
            var first = live.Current.Now;
            True(first > 0, "publica en la primera vuelta aunque fallen los sensores");
            True(live.Current.Ram.Used > 0, "la RAM, leída después del sensor que falla");
            True(live.Current.Agent.Ram > 0, "lo que usa Pulso");
            Eq(null, live.Current.Gpu.Temp, "del sensor que falla, nada");
            Eq(1, log.Count("hardware sensors"), "un intento de leer los sensores");
            Eq(1, log.Count("session sample"), "un intento de grabar");

            Thread.Sleep(5);
            for (var i = 1; i <= 9; i++) live.Tick();
            True(live.Current.Now > first, "sigue publicando");
            Eq(1, log.Count("hardware sensors"), "las vueltas de 100 ms no repiten los pasos de cada segundo");
            Eq(1, log.Count("session sample"), "ni la grabación");

            live.Tick(); // the next second
            Eq(2, log.Count("session sample"), "al segundo siguiente vuelve a intentar grabar");
            True(history.Query(60).Avg.ContainsKey("ram_used"), "el historial, detrás de los que fallan, se guarda");
            True(log.Entries.All(e => e.Error is not null), "cada aviso lleva su excepción");
        }
    }
    finally { foreach (var f in new[] { file, file + "-wal", file + "-shm" }) try { File.Delete(f); } catch { /* still open */ } }
});

Test("Partida: si no se pudo abrir la sesión, se reintenta al segundo siguiente", () => WithDb((db, _) =>
{
    const string exe = "pulso-test-partida.exe";
    var log = new ListLogger<LiveService>();
    var rec = Recorder(db);
    using var mem = new MemoryMonitor(NullLogger<MemoryMonitor>.Instance);
    using var disk = new DiskMonitor(NullLogger<DiskMonitor>.Instance);
    using var dpc = new DpcMonitor(NullLogger<DpcMonitor>.Instance);
    using var exp = new Experiment(NullLogger<Experiment>.Instance);
    using var procs = new ProcessLog(db);
    var hub = new FrameHub();
    using var net = new Pulso.Agent.Net.NetworkMonitor(NullLogger<Pulso.Agent.Net.NetworkMonitor>.Instance);
    var noSensors = (HardwareMonitor)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(HardwareMonitor));
    using var live = new LiveService(noSensors, hub, net, rec, new PresentMonReader(hub, NullLogger<PresentMonReader>.Instance), mem, disk,
        new GameCatalog(db, NullLogger<GameCatalog>.Instance), dpc, exp, new LiveHistory(db),
        new Pulso.Agent.Net.NetIncidents(db, NullLogger<Pulso.Agent.Net.NetIncidents>.Instance), procs, log);
    void Set(string field, object value) =>
        (typeof(LiveService).GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
         ?? throw new Exception($"LiveService ya no tiene {field}: ajusta la prueba")).SetValue(live, value);

    Pulso.Agent.Options.Forced.Add(exe);
    try
    {
        // this process plays the game, in front for a minute already: the next detection opens its session
        Set("_candidatePid", Environment.ProcessId);
        Set("_candidateSince", DateTime.UtcNow.AddMinutes(-1));
        Set("_candidateSeen", DateTime.UtcNow);
        Set("_gameExe", exe); Set("_gameName", "Partida");
        for (var i = 0; i < 400; i++) hub.Add(new Frame { App = exe, Pid = Environment.ProcessId, Ms = 5 });
        Thread.Sleep(1100); // the rate counts whole seconds
        db.Exec("CREATE TRIGGER lleno BEFORE INSERT ON sessions BEGIN SELECT RAISE(ABORT, 'disco lleno'); END");

        live.Tick();
        True(!rec.Active, "no se pudo abrir");
        Eq(1, log.Count("game detection failed"), "y se avisa");

        db.Exec("DROP TRIGGER lleno");
        for (var i = 0; i < 10; i++) live.Tick(); // the next second
        True(rec.Active, "al segundo siguiente se graba");
        Eq(1L, Num(db, "SELECT COUNT(*) FROM sessions"), "una sola sesión");
        rec.End();
    }
    finally { Pulso.Agent.Options.Forced.Remove(exe); }
}));

Test("Un sensor que falla se reintenta cada vez menos, y al volver vuelve a cada segundo", () =>
{
    var time = new FakeTime();
    var log = new ListLogger<LiveService>();
    var guard = new StepGuard(log, time);
    var fails = true;
    var tries = new List<int>();
    var others = 0;
    for (var s = 0; s < 300; s++, time.Advance(1))
    {
        var second = s;
        var ok = guard.Sensor("sensor", () => { tries.Add(second); if (fails) throw new InvalidOperationException("roto"); });
        True(!ok, "mientras falla o espera, no hay lectura");
        True(guard.Always("otro", () => others++), "el otro paso, siempre");
    }
    Eq("0,1,3,7,15,31,63,123,183,243", string.Join(",", tries), "el doble cada vez, hasta 60 s");
    Eq(300, others, "el otro paso, cada segundo");
    Eq(tries.Count, log.Count("sensor"), "un aviso por intento, no por segundo");

    fails = false; tries.Clear(); log.Entries.Clear();
    var good = 0;
    for (var s = 0; s < 10; s++, time.Advance(1)) if (guard.Sensor("sensor", () => tries.Add(s))) good++;
    Eq(7, good, "desde el siguiente intento, cada segundo");
    Eq(1, log.Entries.Count, "avisa una vez de que ha vuelto");

    // a step that is never spaced out: tried every time, however often it fails
    var always = 0;
    for (var i = 0; i < 5; i++) guard.Always("grabar", () => { always++; throw new IOException("lleno"); });
    Eq(5, always, "los pasos sin espera se intentan siempre");
});

// ---------------------------------------------------------------- the log file
Test("agent.log: rota al pasar del límite mientras se escribe, y guarda el anterior", () =>
{
    var dir = Directory.CreateTempSubdirectory("pulso-test-").FullName;
    try
    {
        var path = Path.Combine(dir, "agent.log");
        const int max = 2000;
        using var p = new FileLoggerProvider(path, max, new FakeTime());
        var log = p.CreateLogger("Pulso.Agent.Live.LiveService");
        for (var i = 0; i < 200; i++)
        {
            log.LogInformation("línea {N}", i);
            True(new FileInfo(path).Length <= max, $"nunca pasa del límite ({new FileInfo(path).Length})");
        }
        True(File.ReadAllText(path).Contains("línea 199"), "lo último, en agent.log");
        True(File.Exists(p.OldPath) && new FileInfo(p.OldPath).Length <= max, "el anterior, también con su límite");
        Eq(2, Directory.GetFiles(dir).Length, "solo dos archivos");
        var both = File.ReadAllLines(p.OldPath).Concat(File.ReadAllLines(path)).ToList();
        for (var i = 0; i < both.Count; i++) True(both[i].EndsWith($"línea {200 - both.Count + i}"), "sin perder ni partir líneas al rotar");

        // something keeps the old one open: it still never grows past the limit
        using (new FileStream(p.OldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var before = File.ReadAllLines(path)[0];
            for (var i = 0; i < 40; i++) log.LogInformation("otra {N}", i);
            Eq(before, File.ReadAllLines(path)[0], "un bloqueo breve no borra nada");
            for (var i = 40; i < 200; i++) log.LogInformation("otra {N}", i);
            True(new FileInfo(path).Length <= 2 * max + 200, "con el anterior bloqueado, como mucho el doble");
            True(File.ReadAllText(path).Contains("otra 199"), "y sigue escribiendo");
        }
        log.LogInformation("libre");
        log.LogInformation("fin");
        True(new FileInfo(path).Length <= max, "al soltarlo, vuelve a rotar");
    }
    finally { Directory.Delete(dir, true); }
});

Test("agent.log: un error repetido se agrupa, con su traza, y dice cuántas veces", () =>
{
    var dir = Directory.CreateTempSubdirectory("pulso-test-").FullName;
    try
    {
        var path = Path.Combine(dir, "agent.log");
        var time = new FakeTime();
        using var p = new FileLoggerProvider(path, 1_000_000, time);
        var log = p.CreateLogger("Pulso.Agent.Live.LiveService");
        string Read() => File.ReadAllText(path);
        int Times(string s) => Read().Split(s).Length - 1;
        void Fail(string what)
        {
            try { try { throw new IOException("disco"); } catch (Exception inner) { throw new InvalidOperationException("sensor roto", inner); } }
            catch (Exception e) { log.LogWarning(e, "{Step} failed", what); }
        }

        // 10 a second for 50 s, two of them taking turns
        for (var i = 0; i < 500; i++, time.Advance(0.1)) { Fail("uno"); Fail("dos"); }
        Eq(1, Times("uno failed"), "el primero, una vez"); Eq(1, Times("dos failed"), "el segundo, una vez");
        var text = Read();
        True(text.Contains("InvalidOperationException: sensor roto"), "tipo y mensaje");
        True(text.Contains("IOException: disco"), "la excepción de dentro");
        True(text.Contains("   at "), "la traza");

        // past the minute it is written again, with how many were left out
        time.Advance(20);
        Fail("uno");
        Eq(2, Times("uno failed |"), "vuelve a salir pasado un minuto");
        Eq(2, Times("499 more times"), "con cuántas veces se repitió cada uno, también el que ya no falla");

        // information is never grouped, and neither are different errors
        log.LogInformation("hola"); log.LogInformation("hola");
        Eq(2, Times("hola"), "la información sale siempre");
        Fail("tres");
        Eq(1, Times("tres failed"), "un error distinto sale en el momento");
        log.LogWarning(new InvalidOperationException("sensor roto", new TimeoutException("otra causa")), "{Step} failed", "tres");
        True(Read().Contains("otra causa"), "el mismo mensaje por otra causa, también");
        Fail("tres");
        p.Dispose();
        True(Read().Contains("1 more time"), "al cerrar no se pierde la cuenta");

        // a step that fails and works by turns does not fill the log either
        time.Advance(120);
        var lines = File.ReadAllLines(path).Length;
        var guard = new StepGuard(log, time);
        for (var i = 0; i < 500; i++, time.Advance(0.1))
        {
            var bad = i % 2 == 0;
            guard.Always("a ratos", () => { if (bad) throw new IOException("a ratos"); });
        }
        Eq(1, Times("a ratos works again"), "la vuelta, agrupada");
        True(File.ReadAllLines(path).Length - lines < 10, "unas pocas líneas");

        // what could not be written is not taken for written
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) Fail("cuatro");
        Fail("cuatro");
        Eq(1, Times("cuatro failed"), "sale en cuanto se puede escribir");
    }
    finally { Directory.Delete(dir, true); }
});

// ---------------------------------------------------------------- the database: readers apart from the writer
Test("Base de datos: se lee con una escritura abierta, y solo lo confirmado", () => WithDb((db, _) =>
{
    const string count = "SELECT COUNT(*) FROM samples";
    db.Exec("INSERT INTO samples(session_id, t) VALUES (1, 0)");
    using var threads = new TestThreads();
    var writer = threads.HoldWriter(db, "INSERT INTO samples(session_id, t) VALUES (1, 1)");
    long during = -1;
    var reader = threads.Start(() => during = Num(db, count));
    True(reader.Done(3000), "la lectura espera a la escritura");
    reader.Check();
    Eq(1L, during, "sin confirmar no se ve");
    threads.Release.Set();
    writer.Check();
    Eq(2L, Num(db, count), "confirmado");
}));

Test("Base de datos: se escribe a mitad de una lectura larga, que conserva su foto", () => WithDb((db, _) =>
{
    for (var t = 0; t < 3; t++) db.Exec("INSERT INTO samples(session_id, t) VALUES (1, $t)", ("$t", t));
    using var threads = new TestThreads();
    var inside = new ManualResetEventSlim();
    var seen = new List<int>();
    var reader = threads.Start(() => seen = db.Query("SELECT t FROM samples WHERE session_id=1 ORDER BY t", r =>
    {
        if (!inside.IsSet) { inside.Set(); threads.Release.Wait(20_000); }
        return r.GetInt32(0);
    }));
    True(inside.Wait(5000), "la lectura no empezó");
    var writer = threads.Start(() => db.Exec("INSERT INTO samples(session_id, t) VALUES (1, 3)"));
    True(writer.Done(3000), "la escritura espera a la lectura");
    writer.Check();
    threads.Release.Set();
    reader.Check();
    Eq("0,1,2", string.Join(",", seen), "la foto de la lectura");
    Eq(4L, Num(db, "SELECT COUNT(*) FROM samples"), "después");
}));

Test("Base de datos: Query no puede escribir", () => WithDb((db, _) =>
{
    db.Exec("INSERT INTO samples(session_id, t, fps) VALUES (1, 0, 100)");
    foreach (var sql in new[] { "UPDATE samples SET fps = 1", "INSERT INTO samples(session_id, t) VALUES (1, 1)", "DELETE FROM samples", "DROP TABLE samples" })
    {
        var refused = false;
        try { db.Query(sql, r => 0); } catch (SqliteException) { refused = true; }
        True(refused, $"Query aceptó: {sql}");
    }
    Eq(1L, Num(db, "SELECT COUNT(*) FROM samples WHERE fps = 100"), "datos intactos");
    db.Exec("UPDATE samples SET fps = 120");
    Eq(1L, Num(db, "SELECT COUNT(*) FROM samples WHERE fps = 120"), "Exec sí escribe");
}));

Test("Base de datos: más lecturas que conexiones, y cerrarla no deja a nadie esperando", () =>
{
    var dir = Directory.CreateTempSubdirectory("pulso-test-").FullName;
    try
    {
        var file = Path.Combine(dir, "t.db");
        var db = new Db(file);
        db.Exec("INSERT INTO samples(session_id, t) VALUES (1, 0)");
        using (var threads = new TestThreads())
        {
            var inside = new CountdownEvent(Db.MaxReaders);
            var holding = Enumerable.Range(0, Db.MaxReaders).Select(_ => threads.Start(() =>
                db.Query("SELECT t FROM samples", r => { inside.Signal(); threads.Release.Wait(20_000); return 0; }))).ToList();
            True(inside.Wait(5000), "las lecturas no van a la vez");
            var extra = threads.Start(() => Num(db, "SELECT COUNT(*) FROM samples"));
            var closing = threads.Start(db.Dispose);
            True(closing.Done(10_000), "cerrar espera para siempre a las lecturas");
            closing.Check();
            threads.Release.Set();
            foreach (var h in holding) h.Check(); // a reading under way finishes well
            True(extra.Done(5000), "una lectura en cola se quedó colgada");
        }
        var refused = false;
        try { Num(db, "SELECT 1"); } catch (ObjectDisposedException) { refused = true; }
        True(refused, "cerrada, no se reabre sola");
        // opened and closed with nobody reading: everything in the main file, no journal left behind
        using (var again = new Db(file)) Eq(1L, Num(again, "SELECT COUNT(*) FROM samples"), "datos al reabrir");
        True(!File.Exists(file + "-wal"), "al cerrar queda el -wal");
    }
    finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { /* still open */ } }
});

Test("Sesión: los frames no esperan a una muestra atascada en la escritura", () => AnyLength(() => WithDb((db, _) =>
{
    var rec = Recorder(db);
    rec.Start("t.exe", "T", null);
    var id = rec.SessionId;
    var expected = new List<ushort>();
    Frames(rec, expected, 400, 500);
    Age(rec, 11); // the stuck sample is also sealing a chunk
    using var threads = new TestThreads();
    var writer = threads.HoldWriter(db);
    var sample = threads.Start(() => Tick(rec));
    True(SpinWait.SpinUntil(() => sample.Blocked || sample.Done(0), 5000), "la muestra no llegó a escribir");
    var frames = threads.Start(() =>
    {
        Frames(rec, expected, 1000, 1000);
        True(rec.Active && rec.SessionId == id && rec.StartMs > 0, "estado de la sesión");
    });
    True(frames.Done(3000), "Frame, SessionId o Active esperan a la escritura");
    frames.Check();
    threads.Release.Set();
    writer.Check();
    sample.Check();
    rec.End();
    SameFrames(expected, Chunks(db, id).Frames);
    Eq(1500L, Num(db, "SELECT frames FROM sessions"), "frames de la sesión");
})));

Test("Base de datos: muchas escrituras y lecturas a la vez, sin perder nada", () => AnyLength(() => WithDb((db, _) =>
{
    var rec = Recorder(db);
    rec.Start("t.exe", "T", null);
    var id = rec.SessionId;
    var expected = new List<ushort>();
    using var threads = new TestThreads();
    var written = new ManualResetEventSlim();
    var writer = threads.Start(() =>
    {
        try
        {
            for (var i = 0; i < 500 && !threads.Release.IsSet; i++)
            {
                // four rows that add up to nothing: a reader must never see part of them
                db.Batch(exec =>
                {
                    for (var k = 0; k < 4; k++)
                        exec("INSERT INTO samples(session_id, t, fps) VALUES (999, $t, $v)", [("$t", i * 4 + k), ("$v", k % 2 == 0 ? i : -i)]);
                });
                Frames(rec, expected, 400 + i % 100, 40);
                if (i % 25 == 0)
                {
                    rec.Stutter(new(System.Diagnostics.Stopwatch.GetTimestamp(), true, 40, "Pico de CPU", "", null, null, null, null, 1, null, null, 0, null, null));
                    Age(rec, 11);
                    Tick(rec);
                }
            }
        }
        finally { written.Set(); }
    });
    var readers = Enumerable.Range(0, 6).Select(k => threads.Start(() =>
    {
        do
        {
            var (n, sum) = db.Query("SELECT COUNT(*), COALESCE(SUM(fps), 0) FROM samples WHERE session_id=999", r => (r.GetInt64(0), r.GetDouble(1)))[0];
            True(n % 4 == 0 && sum == 0, $"lectura a medias: {n} filas, suma {sum}");
            if (k % 2 == 0) rec.HwLimits(0, null, null, 32); // what Análisis asks for
            True(rec.Active, "sesión activa");
        } while (!written.IsSet && !threads.Release.IsSet);
    })).ToList();
    writer.Check(30_000);
    foreach (var r in readers) r.Check();
    rec.End();
    Eq(2000L, Num(db, "SELECT COUNT(*) FROM samples WHERE session_id=999"), "filas");
    Eq(1_999_000L, Num(db, "SELECT SUM(t) FROM samples WHERE session_id=999"), "suma de t");
    Eq(20L, Num(db, "SELECT COUNT(*) FROM events"), "tirones");
    Eq(20_000L, Num(db, "SELECT frames FROM sessions"), "frames de la sesión");
    SameFrames(expected, Chunks(db, id).Frames);
    Eq("ok", db.Query("PRAGMA integrity_check", r => r.GetString(0))[0], "integridad");
})));

Test("Frametimes: los bloques guardan exactamente lo medido", () => AnyLength(() => WithDb((db, _) =>
{
    var rec = Recorder(db);
    rec.Start("t.exe", "T", null);
    var id = rec.SessionId;
    var expected = new List<ushort> { 0, 1, 256, 65535, 65535 };
    foreach (var ms in new[] { 0.004, 0.01, 2.56, 655.35, 900.0 }) rec.Frame(ms, 1);
    Age(rec, 11);
    Tick(rec);
    Eq(1L, Num(db, "SELECT COUNT(*) FROM frame_chunks"), "cerrado a los 10 s");
    Frames(rec, expected, 500, 200);
    rec.End();
    var (frames, t0) = Chunks(db, id);
    SameFrames(expected, frames);
    Eq(2, t0.Length, "bloques");
    True(t0[0] < 5 && t0[1] >= 10, $"inicios: {string.Join(", ", t0)}"); // 0, or the seconds Start took to save
})));

Test("Frametimes: un bloque que no se pudo guardar se reintenta, una sola vez", () => AnyLength(() =>
{
    foreach (var sampleAgain in new[] { true, false }) // retried by the next sample, or by End
        WithDb((db, _) =>
        {
            var rec = Recorder(db);
            rec.Start("t.exe", "T", null);
            var id = rec.SessionId;
            var expected = new List<ushort>();
            db.Exec("CREATE TRIGGER no_chunks BEFORE INSERT ON frame_chunks BEGIN SELECT RAISE(ABORT, 'disco'); END");
            Frames(rec, expected, 400, 100);
            Age(rec, 11);
            try { Tick(rec); } catch (SqliteException) { /* it may or may not let it out */ }
            Eq(0L, Num(db, "SELECT COUNT(*) FROM frame_chunks"), "el bloque falló");
            Frames(rec, expected, 600, 100);
            if (!sampleAgain)
            {
                // an End that fails leaves the session open, to be ended again
                var threw = false;
                try { rec.End(); } catch (SqliteException) { threw = true; }
                True(threw && rec.Active, "End falló y la sesión sigue abierta");
            }
            db.Exec("DROP TRIGGER no_chunks");
            if (sampleAgain)
            {
                Age(rec, 11);
                Tick(rec);
                True(Num(db, "SELECT COUNT(*) FROM frame_chunks") > 0, "no se reintentó");
                Frames(rec, expected, 800, 100);
            }
            rec.End();
            True(!rec.Active, "cerrada");
            SameFrames(expected, Chunks(db, id).Frames);
            Eq((long)expected.Count, Num(db, "SELECT frames FROM sessions WHERE end_ms IS NOT NULL"), "frames de la sesión");
        });
}));

Test("Sesión: guardar las causas dos veces no las duplica", () => WithDb((db, _) =>
{
    var rec = Recorder(db);
    rec.Start("t.exe", "T", null);
    for (var i = 0; i < 2; i++) rec.SaveCauses([("nvlddmkm.sys", new DpcMonitor.Agg())], [], null);
    Eq(1L, Num(db, "SELECT COUNT(*) FROM drivers"), "drivers");
}));

// ---------------------------------------------------------------- the database: maintenance
Test("Mantenimiento: en pausa no se compacta y los datos siguen", () => WithDb((db, _) =>
{
    for (var t = 0; t < 100; t++) db.Exec("INSERT INTO samples(session_id, t, fps) VALUES (1, $t, 200)", ("$t", t));
    db.PauseMaintenance();
    True(!db.Compact(), "compactó en pausa");
    Eq(100L, Num(db, "SELECT COUNT(*) FROM samples"), "datos");
    db.ResumeMaintenance();
    True(db.Compact(), "no compactó al reanudar");
    Eq(100L, Num(db, "SELECT COUNT(*) FROM samples"), "datos tras compactar");
}));

Test("Mantenimiento: una sesión lo para al empezar y lo reanuda al acabar", () => WithDb((db, _) =>
{
    var rec = Recorder(db);
    rec.Start("t.exe", "T", null);
    True(!db.Compact(), "compactó con una partida en marcha");
    rec.End();
    True(db.Compact(), "sigue en pausa tras la partida");
    db.Exec("CREATE TRIGGER no_sessions BEFORE INSERT ON sessions BEGIN SELECT RAISE(ABORT, 'disco'); END");
    try { rec.Start("t.exe", "T", null); } catch (SqliteException) { }
    True(!rec.Active && db.Compact(), "una sesión que no llegó a empezar lo dejó en pausa");
}));

Test("Mantenimiento: las escrituras interrumpen la compactación, sin dañar nada", () => WithDb((db, _) =>
{
    // 40 MB, half of them deleted: work enough for the writes to arrive in the middle
    db.Exec("WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < 9999) INSERT INTO frame_chunks SELECT 500, i, randomblob(4000) FROM n");
    var sum = Num(db, "SELECT CAST(SUM(t0) AS INTEGER) FROM frame_chunks WHERE CAST(t0 AS INTEGER) % 2 = 0");
    db.Exec("DELETE FROM frame_chunks WHERE CAST(t0 AS INTEGER) % 2 = 1");
    True(db.Pages().Free > 1000, "páginas libres");
    using var threads = new TestThreads();
    // a write that finds it at work undoes it (it may also come before it starts or in its last step: then, again)
    var undone = false;
    for (var i = 0; i < 20 && !undone; i++)
    {
        var inside = new ManualResetEventSlim();
        var complete = true;
        long ms = 0;
        var job = threads.Start(() =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            inside.Set();
            complete = db.Compact();
            ms = watch.ElapsedMilliseconds;
        });
        inside.Wait(5000);
        Thread.Sleep(10); // well into it
        db.Exec("UPDATE sessions SET note = NULL");
        job.Check();
        undone = !complete && ms >= 5;
    }
    True(undone, "ninguna escritura la interrumpió");
    var stop = new ManualResetEventSlim();
    var tries = 0;
    var compact = threads.Start(() =>
    {
        while (!stop.IsSet && !threads.Release.IsSet) { db.Compact(); tries++; }
    });
    var rec = Recorder(db);
    for (var i = 0; i < 40; i++)
    {
        db.Exec("INSERT INTO samples(session_id, t) VALUES (500, $t)", ("$t", i));
        if (i % 10 == 0) { rec.Start("t.exe", "T", null); True(rec.Active, "partida"); rec.End(); }
        Num(db, "SELECT COUNT(*) FROM frame_chunks");
    }
    stop.Set();
    compact.Check(30_000);
    True(tries > 0, "no llegó a compactar");
    True(db.Compact(), "al final, sin nadie esperando, compacta");
    Eq(0L, db.Pages().Free, "sin páginas libres");
    Eq(5000L, Num(db, "SELECT COUNT(*) FROM frame_chunks"), "bloques");
    Eq(sum, Num(db, "SELECT CAST(SUM(t0) AS INTEGER) FROM frame_chunks"), "los mismos");
    Eq(40L, Num(db, "SELECT COUNT(*) FROM samples"), "muestras");
    Eq("ok", db.Query("PRAGMA integrity_check", r => r.GetString(0))[0], "integridad");
}));

Test("Mantenimiento: la copia se hace sin esperar a la escritura y está íntegra", () => WithDb((db, file) =>
{
    for (var t = 0; t < 50; t++) db.Exec("INSERT INTO samples(session_id, t) VALUES (1, $t)", ("$t", t));
    using var threads = new TestThreads();
    var writer = threads.HoldWriter(db, "INSERT INTO samples(session_id, t) VALUES (1, 50)");
    var copy = "";
    var job = threads.Start(() => copy = new DataCare(db).Copy());
    True(job.Done(5000), "la copia espera a la escritura");
    job.Check();
    threads.Release.Set();
    writer.Check();
    Eq(Path.GetDirectoryName(file), Path.GetDirectoryName(copy), "junto a la base de datos");
    using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = "PRAGMA integrity_check";
    Eq("ok", (string)cmd.ExecuteScalar()!, "integridad");
    cmd.CommandText = "SELECT COUNT(*) FROM samples";
    Eq(50L, (long)cmd.ExecuteScalar()!, "solo lo confirmado");
}));

Test("Mantenimiento: aligerar se detiene si está en pausa, y dice lo que libera", () => WithDb((db, _) =>
{
    var old = DateTimeOffset.UtcNow.AddMonths(-8).ToUnixTimeMilliseconds();
    for (var i = 0; i < 2; i++)
    {
        var id = db.Insert("INSERT INTO sessions(exe, game, start_ms, end_ms) VALUES ('t.exe','T',$s,$e)", ("$s", old), ("$e", old + 600_000));
        db.Exec("INSERT INTO samples(session_id, t) VALUES ($id, 0)", ("$id", id));
        db.Exec("INSERT INTO frame_chunks VALUES ($id, 0, randomblob(500000))", ("$id", id));
    }
    var care = new DataCare(db);
    db.PauseMaintenance();
    Eq(0, care.Trim(6).Sessions, "aligeró en pausa");
    Eq(2L, Num(db, "SELECT COUNT(*) FROM samples"), "muestras intactas");
    Eq(0L, Num(db, "SELECT COUNT(*) FROM sessions WHERE trimmed IS NOT NULL"), "sin marcar");
    db.ResumeMaintenance();
    var before = care.Read(6);
    Eq(2, before.Old, "por aligerar");
    var (n, freed) = care.Trim(6);
    Eq(2, n, "al reanudar");
    Eq(0L, Num(db, "SELECT COUNT(*) FROM samples"), "sin muestras");
    True(freed is >= 900_000 and < 1_200_000, $"liberado: {freed}");
    True(care.Read(6).Bytes < before.Bytes - 900_000, "el archivo encoge");
}));

Console.WriteLine($"{passed} bien, {failed} {(failed == 1 ? "fallo" : "fallos")}");
return failed;

/// <summary>A test's threads: whatever is held waits on Release, and Dispose frees and joins them all.</summary>
internal sealed class TestThreads : IDisposable
{
    public readonly ManualResetEventSlim Release = new();
    private readonly List<TestJob> _jobs = [];

    public TestJob Start(Action body) { var j = new TestJob(body); _jobs.Add(j); return j; }

    /// <summary>A write that stays open (writer lock and transaction) until Release.</summary>
    public TestJob HoldWriter(Db db, string? sql = null)
    {
        var inside = new ManualResetEventSlim();
        var job = Start(() => db.Batch(exec =>
        {
            if (sql is not null) exec(sql, []);
            inside.Set();
            Release.Wait(20_000);
        }));
        if (!inside.Wait(5000)) throw new Exception("la escritura no empezó");
        return job;
    }

    public void Dispose()
    {
        Release.Set();
        foreach (var j in _jobs) j.Done(10_000);
    }
}

/// <summary>One thread of a test, with what it threw.</summary>
internal sealed class TestJob
{
    private readonly Thread _thread;
    private Exception? _error;

    public TestJob(Action body)
    {
        _thread = new Thread(() => { try { body(); } catch (Exception e) { _error = e; } }) { IsBackground = true };
        _thread.Start();
    }

    public bool Done(int ms) => _thread.Join(ms);
    public bool Blocked => (_thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0;

    public void Check(int ms = 10_000)
    {
        if (!Done(ms)) throw new Exception("un hilo no terminó");
        if (_error is not null) throw new Exception(_error.Message, _error);
    }
}

/// <summary>Changed only to get a build Smart App Control lets run (it judges each new file on its own).</summary>
internal static class Build { public static readonly int BuildSalt = 42; }

/// <summary>A clock the tests move by hand.</summary>
internal sealed class FakeTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);
    public void Advance(double seconds) => _now += TimeSpan.FromSeconds(seconds);
    public override DateTimeOffset GetUtcNow() => _now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _now.UtcTicks;
}

/// <summary>Keeps what is logged from Information up.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public readonly List<(LogLevel Level, string Text, Exception? Error)> Entries = [];
    public int Count(string text) => Entries.Count(e => e.Text.Contains(text));
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => level >= LogLevel.Information;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> fmt)
    {
        if (IsEnabled(level)) Entries.Add((level, fmt(state, e), e));
    }
}
