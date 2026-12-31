using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;

namespace Pulso.Widget;

/// <summary>What the widget shows, read from one message of the agent's live feed. Null = not available.</summary>
public sealed record Snapshot
{
    public string? Game { get; init; }
    public int Pid { get; init; }
    public bool Recording { get; init; }
    public bool Background { get; init; }
    /// <summary>Seconds Windows has been composing the game (0 while it has the screen to itself), and what appeared over it.</summary>
    public int Composed { get; init; }
    public string? Over { get; init; }
    public double? Fps { get; init; }
    public double? Low1 { get; init; }
    public double? Low01 { get; init; }
    public double? Frametime { get; init; }
    public double? Pacing { get; init; }
    public double? GpuTemp { get; init; }
    public double? GpuLoad { get; init; }
    public double? CpuTemp { get; init; }
    public double? CpuLoad { get; init; }
    public double? RamUsed { get; init; }
    public double? RamTotal { get; init; }
    public double? GameRam { get; init; }
    public double? Ping { get; init; }
    public long LastEventId { get; init; }
    public long LastEventAt { get; init; }
    public string? LastEventCause { get; init; }
    public double? LastEventMs { get; init; }
    public int Stutters60 { get; init; }
    public long Now { get; init; }
    public List<(double T, double Ms)> Frames { get; init; } = [];
    /// <summary>The whole message, for the full view (it shows everything the dashboard shows).</summary>
    public JsonElement Raw { get; init; }
}

/// <summary>The stutter experiment's block now, for the live status ("prueba: sensores en pausa"), or null.</summary>
public static class ExperimentText
{
    public static string? Of(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("experiment", out var e) || e.ValueKind != JsonValueKind.Object) return null;
        if (!e.TryGetProperty("condition", out var c) || c.ValueKind != JsonValueKind.Number) return null;
        var cond = c.GetInt32();
        return "prueba: " + (cond switch
        {
            1 => "sensores en pausa",
            2 => "apps en el otro CCD",
            3 => "sensores en pausa y apps en el otro CCD",
            _ => "todo normal",
        });
    }
}

/// <summary>
/// The agent's live WebSocket (over its named pipe, see AgentPipe): 10 messages a second during a game (each carries
/// every frame since the last), 1 when there is none or nobody sees the widget (<see cref="Away"/>). Reconnects every 2 s when the agent
/// is not running. Messages are handed to the UI thread through <paramref name="onSnapshot"/>.
/// </summary>
public sealed class LiveClient(Action<Snapshot> onSnapshot, Action<bool> onConnected)
{
    private static readonly Uri Url = new("ws://pulso/ws/live");
    private static readonly HttpMessageInvoker Invoker = new(AgentPipe.Handler, disposeHandler: false);

    private const int MaxMessage = 8 * 1024 * 1024;
    private volatile bool _away;
    /// <summary>The widget is put away: set from the UI thread, asked for with the next message.</summary>
    public bool Away { get => _away; set => _away = value; }

    /// <summary>Messages a second to ask the agent for: as often as the dashboard during a game, if it can be seen.</summary>
    internal static int RateFor(bool inGame, bool away) => inGame && !away ? 10 : 1;

    public async Task RunAsync(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024]; // grows to the largest message, which is parsed right where it arrived
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                await ws.ConnectAsync(Url, Invoker, ct);
                var rate = 2;
                await ws.SendAsync("{\"rate\":2}"u8.ToArray(), WebSocketMessageType.Text, true, ct);
                onConnected(true);
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var length = 0;
                    ValueWebSocketReceiveResult r;
                    do
                    {
                        if (length == buffer.Length)
                        {
                            if (length >= MaxMessage) throw new InvalidDataException("message too large");
                            Array.Resize(ref buffer, Math.Min(MaxMessage, length * 2));
                        }
                        r = await ws.ReceiveAsync(buffer.AsMemory(length), ct);
                        length += r.Count;
                    } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    var snap = Parse(buffer.AsSpan(0, length));
                    onSnapshot(snap);
                    var want = RateFor(snap.Game is not null, _away);
                    if (want != rate)
                    {
                        rate = want;
                        await ws.SendAsync(System.Text.Encoding.ASCII.GetBytes($"{{\"rate\":{rate}}}"), WebSocketMessageType.Text, true, ct);
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* agent not running, or it went away */ }
            onConnected(false);
            try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { return; }
        }
    }

    internal static Snapshot Parse(ReadOnlySpan<byte> json)
    {
        // The element keeps the one copy made of the message (nothing to dispose, nothing to clone) and goes along as Raw.
        var root = JsonElement.Parse(json);
        static double? D(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        static JsonElement O(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

        var game = O(root, "game");
        var gpu = O(root, "gpu");
        var cpu = O(root, "cpu");
        var ram = O(root, "ram");
        var net = O(root, "net");

        double? cpuLoad = null;
        if (O(cpu, "cores") is { ValueKind: JsonValueKind.Array } cores && cores.GetArrayLength() > 0)
        {
            double sum = 0; var n = 0;
            foreach (var c in cores.EnumerateArray()) if (c.ValueKind == JsonValueKind.Number) { sum += c.GetDouble(); n++; }
            if (n > 0) cpuLoad = sum / n;
        }

        long evId = 0, evAt = 0; string? evCause = null; double? evMs = null;
        if (O(root, "events") is { ValueKind: JsonValueKind.Array } evs && evs.GetArrayLength() > 0)
        {
            var e = evs[0];
            evId = (long)(D(e, "id") ?? 0); evAt = (long)(D(e, "at") ?? 0); evMs = D(e, "ms");
            evCause = O(e, "cause").ValueKind == JsonValueKind.String ? O(e, "cause").GetString() : null;
        }

        List<(double, double)> frames = [];
        if (O(root, "frames") is { ValueKind: JsonValueKind.Array } fr)
        {
            frames.EnsureCapacity(fr.GetArrayLength());
            foreach (var f in fr.EnumerateArray())
                if (f.ValueKind == JsonValueKind.Array && f.GetArrayLength() >= 2) frames.Add((f[0].GetDouble(), f[1].GetDouble()));
        }

        return new Snapshot
        {
            Game = game.ValueKind == JsonValueKind.Object && O(game, "name").ValueKind == JsonValueKind.String ? O(game, "name").GetString() : null,
            Pid = (int)(D(game, "pid") ?? 0),
            Recording = game.ValueKind == JsonValueKind.Object && O(game, "recording").ValueKind == JsonValueKind.True,
            Background = game.ValueKind == JsonValueKind.Object && O(game, "background").ValueKind == JsonValueKind.True,
            Composed = (int)(D(game, "composed") ?? 0),
            Over = game.ValueKind == JsonValueKind.Object && O(game, "over").ValueKind == JsonValueKind.String ? O(game, "over").GetString() : null,
            Fps = D(root, "fps"), Low1 = D(root, "low1"), Low01 = D(root, "low01"), Frametime = D(root, "frametime"), Pacing = D(root, "pacing"),
            GpuTemp = D(gpu, "temp"), GpuLoad = D(gpu, "load"), CpuTemp = D(cpu, "temp"), CpuLoad = cpuLoad,
            RamUsed = D(ram, "used"), RamTotal = D(ram, "total"), GameRam = D(O(ram, "game"), "gb"),
            Ping = D(net, "ping"),
            LastEventId = evId, LastEventAt = evAt, LastEventCause = evCause, LastEventMs = evMs,
            Stutters60 = (int)(D(root, "stutters60") ?? 0),
            Now = (long)(D(root, "now") ?? 0),
            Frames = frames,
            Raw = root,
        };
    }
}
