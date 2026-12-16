using System.Text.Json;
using System.Windows.Threading;

namespace Pulso.Widget;

public sealed partial class WidgetWindow
{
    /// <summary>Test aid (PULSO_WIDGET_DEMO=full): the whole live feed of a game at ~230 FPS, 10 messages a second, as
    /// the agent sends it, with a stutter now and then; to see and measure the full view without a game.</summary>
    private void DemoFull()
    {
        var r = new Random(5);
        double t = 0; long id = 3; var tick = 0;
        var start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 23 * 60_000;
        var events = new List<object>();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        events.Add(new { id = 3L, at = nowMs - 21_000, ms = 41.2, cause = "Pico de CPU", detail = "el juego tardó 41,2 ms en preparar el frame (chrome.exe usaba 33 % de un núcleo)" });
        events.Add(new { id = 2L, at = nowMs - 48_000, ms = 36.0, cause = "Pico de CPU", detail = "el juego tardó 36,0 ms en preparar el frame" });
        // the game server's ping (with a lag now and then: the server alone, the internet stays put) and the internet's
        var ping = new Queue<double>(Enumerable.Range(0, 60).Select(i => i is > 38 and < 44 ? 120 + r.NextDouble() * 40 : 36 + r.NextDouble() * 3));
        var inet = new Queue<double>(Enumerable.Range(0, 60).Select(_ => 11 + r.NextDouble() * 2));
        int lagLeft = 0, lagRun = 0, lags = 1;
        var ramH = new Queue<double>(Enumerable.Range(0, 120).Select(i => 19.6 + i * 0.002));
        var rdH = new Queue<double>(Enumerable.Range(0, 120).Select(_ => r.NextDouble() < 0.1 ? 40 + r.NextDouble() * 120 : r.NextDouble() * 6));
        var wrH = new Queue<double>(Enumerable.Range(0, 120).Select(_ => r.NextDouble() * 3));
        var gameRead = 2.4;
        var gameH = Enumerable.Range(0, 140).Select(i => 5.1 * (0.6 + 0.4 * (1 - Math.Exp(-i / 20.0)))).ToList();
        double[] cores = new double[16];
        // PULSO_WIDGET_DEMO_IDLE=1: no game, only the PC's sensors (the widget between games)
        var idle = Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO_IDLE") == "1";
        // PULSO_WIDGET_DEMO_HOT: "warn" puts the gauges that have a warning level in it (yellow); "1" or "red" puts
        // every gauge that can go red past 80 % of its range (red, with its halo)
        var heat = Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO_HOT") switch { "warn" => 1, "1" or "red" => 2, _ => 0 };
        double H(double normal, double warn, double red) => heat == 2 ? red : heat == 1 ? warn : normal;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var frames = new List<double[]>();
            var end = t + 0.1;
            while (t < end)
            {
                var ms = 4.1 + r.NextDouble() * 0.7 + (r.NextDouble() < 0.003 ? 4 : 0);
                if (r.NextDouble() < 0.0004) { ms = 30 + r.NextDouble() * 25; id++; events.Insert(0, new { id, at = now, ms = Math.Round(ms, 1), cause = "Pico de CPU", detail = $"el juego tardó {ms:0.0} ms en preparar el frame (Spotify.exe usaba 37 % de un núcleo)" }); }
                frames.Add([Math.Round(t, 4), Math.Round(ms, 2)]);
                t += ms / 1000;
            }
            if (tick++ % 10 == 0)
            {
                if (lagLeft == 0 && r.NextDouble() < 0.02) lagLeft = 5;
                var lagNow = lagLeft > 0;
                if (lagLeft > 0) lagLeft--;
                lagRun = lagNow ? lagRun + 1 : 0;
                if (lagRun == 2) lags++;
                ping.Dequeue(); ping.Enqueue(lagNow ? 120 + r.NextDouble() * 40 : 36 + r.NextDouble() * 3);
                inet.Dequeue(); inet.Enqueue(11 + r.NextDouble() * 2 + (r.NextDouble() < 0.03 ? 9 : 0));
                ramH.Dequeue(); ramH.Enqueue(19.8 + r.NextDouble() * 0.05);
                if (r.NextDouble() < 0.1) { rdH.Dequeue(); rdH.Enqueue(idle ? r.NextDouble() * 2 : r.NextDouble() < 0.25 ? 60 + r.NextDouble() * 140 : r.NextDouble() * 8); wrH.Dequeue(); wrH.Enqueue(r.NextDouble() * 3); gameRead += idle ? 0 : rdH.Last() * 0.6 / 1000; }
                if (tick % 100 == 1) gameH.Add(5.1 + r.NextDouble() * 0.05);
                for (var i = 0; i < 16; i++) cores[i] = heat == 2 ? 76 + r.Next(16) : i < 8 ? 35 + r.Next(30) : r.Next(4);
            }
            var fps = 225 + r.NextDouble() * 10;
            var stut = events.Count(e => now - (long)e.GetType().GetProperty("at")!.GetValue(e)! < 60_000);
            var msg = new
            {
                now,
                game = idle ? null : new { name = "deadlock", exe = "deadlock.exe", pid = 7, sessionId = 4, sessionStart = start, recording = true },
                frames = idle ? [] : frames,
                fps = idle ? (double?)null : fps, low1 = idle ? (double?)null : 150 + r.NextDouble() * 6, low01 = idle ? (double?)null : 96 + r.NextDouble() * 6, frametime = idle ? (double?)null : 1000 / fps, gpuBusy = 0.62 + r.NextDouble() * 0.04, latency = 9.8 + r.NextDouble(), pacing = 0.975,
                gpu = new { name = "RTX 4080 SUPER", temp = H(61, 61, 86), hotspot = H(72.5, 72.5, 97), power = 196.4, powerLimit = 320, clock = 2760, clockMax = 3105, load = 66, vram = H(5.4, 5.4, 13.8), vramTotal = 16, limit = "Ninguno", driver = "621.24", fanRpm = idle ? 0 : 1380 + r.Next(40), fanPct = idle ? 0 : 41 },
                cpu = new
                {
                    name = "AMD Ryzen 9 7950X3D", temp = H(66.5, 66.5, 88), power = H(88.2, 88.2, 142), clock = idle ? 3600 : 5150 + r.Next(40), clockMax = 5700.0, cores, ccds = 2, vcacheCcd = 0, gameCcd = 0,
                    fans = new[] { new { name = "Pump Fan", rpm = 3260.0, pct = 100.0 }, new { name = "System Fan #1", rpm = idle ? 1086.0 : 1420.0, pct = 60.0 }, new { name = "System Fan #4", rpm = 1073.0, pct = 60.0 } },
                },
                ram = new
                {
                    used = H(19.8, 19.8, 27.4), total = 32, available = H(12.1, 12.1, 4.6), modified = 0.12, standby = H(10.4, 10.4, 3.9), free = H(1.7, 1.7, 0.6), commit = H(26.3, 26.3, 35.2), commitLimit = 40.9, hardFaults = H(4100, 140, 430), tight = heat == 2, faultsTop = new { name = idle ? "QuickSFV.EXE" : "deadlock.exe", perSecond = H(4090, 140, 430) },
                    game = new { name = "deadlock.exe", gb = H(5.12, 21.3, 26.4), hardFaults = H(0, 140, 430), peak = H(5.65, 21.8, 26.9), history = gameH, step = 10 },
                    topOther = new { name = "chrome.exe", gb = 2.39, count = 24 },
                    modules = new[]
                    {
                        new { slot = "DIMMA2", gb = 16, type = "DDR5", ratedSpeed = 6000, configuredSpeed = 6000, maker = "Corsair", part = "CMH32GX5M2B6000Z30", kitSpeed = 6000 },
                        new { slot = "DIMMB2", gb = 16, type = "DDR5", ratedSpeed = 6000, configuredSpeed = 6000, maker = "Corsair", part = "CMH32GX5M2B6000Z30", kitSpeed = 6000 },
                    },
                    history = ramH,
                },
                disk = new { number = 1, name = "Force MP600", kind = "NVMe", letters = "C:", forGame = !idle, read = rdH.Last(), write = wrH.Last(), busy = heat == 2 ? 92 : Math.Min(60, rdH.Last() / 3 + 1), latency = H(0.4 + rdH.Last() / 200, 6.2, 8.9), free = H(481.2, 481.2, 230), total = 1999.2, temp = H(44, 71, 81), tempWarn = 84, life = 97, written = 41.3, hours = 6210, gameRead = idle ? (double?)null : rdH.Last() * 0.6, gameReadTotal = idle ? (double?)null : gameRead, readHistory = rdH, writeHistory = wrH },
                net = new { target = "game", targetName = "203.0.113.39", server = "203.0.113.39", serverAnswersPing = true, ping = ping.Last(), jitter = 1.4, loss = 0, gatewayPing = 1, internetPing = inet.Last(), history = ping,
                    serverPing = ping.Last(), serverJitter = 2.1, serverLoss = 0, serverUsual = 37, serverHistory = ping,
                    internetJitter = 0.9, internetLoss = 0, internetUsual = 12, internetHistory = inet,
                    serverLagging = lagRun >= 2, serverLags = lags, down = 0.4, up = 0.1, link = "cable" },
                agent = new { elevated = true, pawnIo = true },
                events = idle ? [] : events.Take(8),
                stutters60 = idle ? 0 : stut,
            };
            var json = JsonSerializer.SerializeToUtf8Bytes(msg);
            Render(LiveClient.Parse(json));
            // test aid: PULSO_WIDGET_DEMO_STATIC=1 stops after the first message (the cost of the endless animations alone)
            if (Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO_STATIC") == "1") timer.Stop();
        };
        timer.Start();
    }
}
