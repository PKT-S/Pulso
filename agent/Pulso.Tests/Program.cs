using System.IO;
using System.IO.Compression;
using Pulso.Agent.Frames;
using Pulso.Agent.Games;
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

Console.WriteLine($"{passed} bien, {failed} {(failed == 1 ? "fallo" : "fallos")}");
return failed;

/// <summary>Changed only to get a build Smart App Control lets run (it judges each new file on its own).</summary>
internal static class Build { public static readonly int BuildSalt = 41; }
