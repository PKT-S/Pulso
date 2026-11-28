using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Pulso.Agent.Sensors;

namespace Pulso.Agent.Net;

/// <summary>
/// Pings the router, the internet (1.1.1.1) and the game's own server once a second, in parallel, so a lag
/// spike can be placed: your Wi-Fi/LAN, your ISP, or the server. The game server is found from the game
/// process's own traffic (ETW kernel network events when elevated; the TCP table otherwise).
/// </summary>
public sealed partial class NetworkMonitor : BackgroundService
{
    private static readonly IPAddress Internet = IPAddress.Parse("1.1.1.1");
    private readonly object _lock = new();
    private readonly Queue<double?> _history = new();
    private readonly Queue<double?> _serverTries = new();
    private readonly Dictionary<IPAddress, int> _udpDest = new();
    private readonly ILogger<NetworkMonitor> _log;
    private TraceEventSession? _etw;

    private int _gamePid;
    private IPAddress? _server;
    private double? _gatewayPing, _internetPing, _serverPing;
    private double? _down, _up;
    private long _lastRx, _lastTx, _lastBytesTick;

    public NetworkMonitor(ILogger<NetworkMonitor> log) => _log = log;

    public void SetGame(int pid)
    {
        lock (_lock)
        {
            if (pid == _gamePid) return;
            _gamePid = pid;
            _server = null;
            _serverTries.Clear();
            _udpDest.Clear();
        }
    }

    public IPAddress? Server { get { lock (_lock) return _server; } }

    /// <summary>The ping of what is shown: the game server if it answers, else the internet.</summary>
    public double? CurrentPing { get { lock (_lock) return _history.Count > 0 ? _history.Last() : null; } }

    /// <summary>How this PC reaches the internet: "cable", "wifi" or null (unknown).</summary>
    public string? Link { get { lock (_lock) return _link; } }
    private string? _link;

    /// <summary>What the PC was downloading and uploading in the last second, Mb/s.</summary>
    public (double? Down, double? Up) Rate { get { lock (_lock) return (_down, _up); } }
    public double? RecentMedian()
    {
        lock (_lock)
        {
            var v = _history.Where(x => x.HasValue).Select(x => x!.Value).Order().ToArray();
            return v.Length == 0 ? null : v[v.Length / 2];
        }
    }

    public void Fill(NetInfo n)
    {
        lock (_lock)
        {
            var answers = ServerAnswers();
            n.Server = _server?.ToString();
            n.ServerAnswersPing = _server is null || answers;
            n.Target = _server is not null && answers ? "game" : "internet";
            n.TargetName = n.Target == "game" ? _server!.ToString() : "1.1.1.1";
            n.GatewayPing = _gatewayPing;
            n.InternetPing = _internetPing;
            n.Link = _link;
            n.Down = _down;
            n.Up = _up;
            n.History = _history.ToArray();
            var ok = _history.Where(x => x.HasValue).Select(x => x!.Value).ToArray();
            n.Ping = _history.Count > 0 ? _history.Last() : null;
            n.Loss = _history.Count == 0 ? null : Math.Round(100.0 * _history.Count(x => !x.HasValue) / _history.Count, 1);
            if (ok.Length > 1)
            {
                double j = 0;
                for (var i = 1; i < ok.Length; i++) j += Math.Abs(ok[i] - ok[i - 1]);
                n.Jitter = Math.Round(j / (ok.Length - 1), 1);
            }
        }
    }

    // A server that answered fewer than 2 of its last 10 pings is treated as "does not answer ICMP".
    private bool ServerAnswers() => _serverTries.Count < 5 || _serverTries.Count(x => x.HasValue) >= 2;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (HardwareMonitor.IsElevated) StartEtw();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (tick++ % 5 == 0) RefreshServer();
                var gw = Gateway();
                if (tick % 5 == 1) { var l = LinkKind(); lock (_lock) _link = l; }
                IPAddress? server;
                lock (_lock) server = _server;
                var t1 = PingOnce(gw);
                var t2 = PingOnce(Internet);
                var t3 = server is null ? Task.FromResult<double?>(null) : PingOnce(server);
                await Task.WhenAll(t1, t2, t3);
                ReadBytes();
                lock (_lock)
                {
                    _gatewayPing = t1.Result;
                    _internetPing = t2.Result;
                    _serverPing = t3.Result;
                    if (server is not null) Push(_serverTries, _serverPing, 10);
                    var shown = server is not null && ServerAnswers() ? _serverPing : _internetPing;
                    Push(_history, shown, 60);
                }
            }
            catch (Exception e) { _log.LogDebug(e, "network tick failed"); }
            try { await timer.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { break; }
        }
    }

    private static void Push(Queue<double?> q, double? v, int max)
    {
        q.Enqueue(v);
        while (q.Count > max) q.Dequeue();
    }

    private static async Task<double?> PingOnce(IPAddress? ip)
    {
        if (ip is null) return null;
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(ip, TimeSpan.FromMilliseconds(2000), null, null);
            return r.Status == IPStatus.Success ? Math.Max(0.5, r.RoundtripTime) : null;
        }
        catch { return null; }
    }

    private static IPAddress? Gateway() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

    /// <summary>The kind of the interface that has the default gateway.</summary>
    private static string? LinkKind()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (!n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
            return n.NetworkInterfaceType switch
            {
                NetworkInterfaceType.Wireless80211 => "wifi",
                NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx => "cable",
                _ => null,
            };
        }
        return null;
    }

    private void ReadBytes()
    {
        long rx = 0, tx = 0;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var s = n.GetIPStatistics();
            rx += s.BytesReceived;
            tx += s.BytesSent;
        }
        var now = Environment.TickCount64;
        if (_lastBytesTick > 0)
        {
            var dt = (now - _lastBytesTick) / 1000.0;
            lock (_lock)
            {
                _down = Math.Round(Math.Max(0, rx - _lastRx) * 8 / 1e6 / dt, 2);
                _up = Math.Round(Math.Max(0, tx - _lastTx) * 8 / 1e6 / dt, 2);
            }
        }
        _lastRx = rx; _lastTx = tx; _lastBytesTick = now;
    }

    // ---------------------------------------------------------------- game server discovery

    private void RefreshServer()
    {
        int pid;
        lock (_lock) pid = _gamePid;
        if (pid == 0) return;
        IPAddress? best = null;
        lock (_lock)
        {
            if (_udpDest.Count > 0) best = _udpDest.MaxBy(kv => kv.Value).Key;
            _udpDest.Clear();
        }
        best ??= TcpRemotes(pid).GroupBy(a => a).MaxBy(g => g.Count())?.Key;
        if (best is null) return;
        lock (_lock)
        {
            if (!best.Equals(_server)) { _server = best; _serverTries.Clear(); }
        }
    }

    private void StartEtw()
    {
        try
        {
            _etw = new TraceEventSession("PulsoAgentNet") { StopOnDispose = true };
            _etw.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            _etw.Source.Kernel.UdpIpSend += d => Seen(d.ProcessID, d.daddr, d.dport);
            _etw.Source.Kernel.UdpIpSendIPV6 += d => Seen(d.ProcessID, d.daddr, d.dport);
            _etw.Source.Kernel.TcpIpSend += d => Seen(d.ProcessID, d.daddr, d.dport);
            var t = new Thread(() => { try { _etw.Source.Process(); } catch (Exception e) { _log.LogDebug(e, "etw stopped"); } })
            { IsBackground = true, Name = "pulso-etw-net" };
            t.Start();
        }
        catch (Exception e)
        {
            _log.LogInformation("ETW network tracing unavailable ({Msg}); using the TCP table only", e.Message);
            _etw?.Dispose();
            _etw = null;
        }
    }

    private void Seen(int pid, IPAddress addr, int port)
    {
        if (port is 53 or 443 || !IsPublic(addr)) return; // DNS, HTTPS/QUIC: launchers and telemetry
        lock (_lock)
        {
            if (pid != _gamePid) return;
            _udpDest[addr] = _udpDest.GetValueOrDefault(addr) + 1;
        }
    }

    private static bool IsPublic(IPAddress a)
    {
        if (IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || a.IsIPv6Multicast || a.IsIPv6SiteLocal) return false;
        if (a.AddressFamily != AddressFamily.InterNetwork) return a.AddressFamily == AddressFamily.InterNetworkV6;
        var b = a.GetAddressBytes();
        return !(b[0] == 10 || b[0] == 127 || b[0] == 0 || b[0] >= 224
                 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                 || (b[0] == 192 && b[1] == 168)
                 || (b[0] == 169 && b[1] == 254)
                 || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRow { public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort, Pid; }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int af, int tableClass, uint reserved);

    private static List<IPAddress> TcpRemotes(int pid)
    {
        const int AF_INET = 2, TCP_TABLE_OWNER_PID_CONNECTIONS = 4;
        var result = new List<IPAddress>();
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0);
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0) != 0) return result;
            var count = Marshal.ReadInt32(buf);
            var rowSize = Marshal.SizeOf<TcpRow>();
            for (var i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<TcpRow>(buf + 4 + i * rowSize);
                if (row.Pid != pid) continue;
                var ip = new IPAddress(row.RemoteAddr);
                var port = (int)(((row.RemotePort & 0xFF) << 8) | ((row.RemotePort >> 8) & 0xFF));
                if (port is 443 or 80 || !IsPublic(ip)) continue; // web APIs, launchers, telemetry
                result.Add(ip);
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }

    public override void Dispose()
    {
        _etw?.Dispose();
        base.Dispose();
    }
}
