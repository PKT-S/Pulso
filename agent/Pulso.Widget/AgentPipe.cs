using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Pulso.Widget;

/// <summary>
/// The way to the agent: a named pipe on this PC, no network port. HTTP and the live WebSocket run over it unchanged.
/// Before anything is sent, the process at the other end must be Pulso.Agent.exe from this widget's own folder
/// (Program Files when installed), so another program that opened a pipe with the same name gets nothing, not even
/// the widget's identity (it may only identify it, never act as it).
/// </summary>
public static partial class AgentPipe
{
    /// <summary>Same name as the agent's Security.PipeName.</summary>
    public const string Name = "Pulso.Agent";

    /// <summary>The host name in the URLs is only a label: every connection goes to the pipe.</summary>
    public static readonly Uri Base = new("http://pulso/");

    public static readonly SocketsHttpHandler Handler = new()
    {
        ConnectCallback = Connect,
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        ConnectTimeout = TimeSpan.FromSeconds(3),
    };

    private static readonly string Expected = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Pulso.Agent.exe"));

    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext _, CancellationToken ct)
    {
        var p = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await p.ConnectAsync(1500, ct);
            if (!IsAgent(p)) throw new IOException("the pipe is not Pulso's agent");
            return p;
        }
        catch
        {
            await p.DisposeAsync();
            throw;
        }
    }

    private static bool IsAgent(NamedPipeClientStream p)
    {
        if (!GetNamedPipeServerProcessId(p.SafePipeHandle.DangerousGetHandle(), out var pid) || pid == 0) return false;
        var path = ImagePath(pid);
        return path is not null && string.Equals(Path.GetFullPath(path), Expected, StringComparison.OrdinalIgnoreCase);
    }

    private static unsafe string? ImagePath(uint pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, 0, pid);
        if (h == 0) return null;
        try
        {
            var buf = stackalloc char[1024];
            uint size = 1024;
            return QueryFullProcessImageName(h, 0, buf, ref size) ? new string(buf, 0, (int)size) : null;
        }
        finally { CloseHandle(h); }
    }

    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNamedPipeServerProcessId(nint pipe, out uint pid);
    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, int inherit, uint pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(nint process, uint flags, char* name, ref uint size);
}
