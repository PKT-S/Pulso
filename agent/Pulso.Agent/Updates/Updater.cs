using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Pulso.Agent.Live;

namespace Pulso.Agent.Updates;

/// <summary>What the widget shows while Pulso updates itself.</summary>
public sealed class UpdateState
{
    /// <summary>idle, checking, downloading, verifying, installing or failed.</summary>
    public string Phase { get; init; } = "idle";
    public string? Tag { get; init; }
    public int? Percent { get; init; }
    /// <summary>In words, for the user, when it failed.</summary>
    public string? Error { get; init; }
    /// <summary>Why this copy cannot update itself (compiled from the source, not elevated...); null if it can.</summary>
    public string? Unavailable { get; init; }
    public string? Installed { get; init; }
    /// <summary>How the last update ended (install.ps1's resultado.txt), or null if there has been none.</summary>
    public UpdateResult? Last { get; init; }
}

/// <summary>The last update: from which version to which, when, and how it ended: ok, rolledback (the new version did
/// not start and the one before is back) or failed (nothing changed); <see cref="Text"/> says why, in words.</summary>
public sealed record UpdateResult(string Version, string? From, DateTimeOffset? When, string Result, string? Text);

/// <summary>
/// «Actualizar» in one click, with no permission prompt: the agent, already running as administrator, downloads the
/// latest release from this repository's GitHub Releases into %ProgramData%\Pulso\update (administrators only), checks
/// its signature against <see cref="ReleaseKey"/> and runs that release's own install.ps1 -Copy -Update, which replaces
/// Program Files\Pulso and opens Pulso again. Nothing it downloads runs unless the maintainer's key signed it, so taking
/// over the GitHub account, the download servers or the connection is not enough to run code here.
/// Anyone on this PC may ask for it (POST /api/update): all it can do is install the newest signed release.
/// </summary>
public sealed class Updater
{
    public const string Repo = "PKT-S/Pulso";
    private const string Asset = "Pulso-win-x64.zip";
    private const long MaxZip = 200L << 20, MaxUnpacked = 800L << 20;
    private const int MaxEntries = 20000;

    private readonly LiveService _live;
    private readonly IHostApplicationLifetime _life;
    private readonly ILogger<Updater> _log;
    private readonly object _lock = new();
    private UpdateState _state;

    public static readonly string Folder = Path.Combine(Security.DataFolder, "update");

    /// <summary>The installed release (release.txt, copied by install.ps1 from a prebuilt release), or null.</summary>
    public static readonly string? Installed = ReadInstalled(Path.Combine(AppContext.BaseDirectory, "release.txt"));

    public Updater(LiveService live, IHostApplicationLifetime life, ILogger<Updater> log)
    {
        _live = live; _life = life; _log = log;
        _state = Idle();
        // What an earlier update left (the ZIP, the unpacked release), once this copy has settled.
        _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromMinutes(2)); lock (_lock) if (_state.Phase is "idle" or "failed") CleanUp(); });
    }

    public UpdateState State { get { lock (_lock) return _state; } }

    private static string? Unavailable() =>
        !Security.Elevated ? "El agente no se está ejecutando como administrador."
        : !Security.InstallProtected ? "Pulso no está instalado en Program Files."
        : Installed is null ? "Esta copia está compilada desde el código: se pone al día con git e install.cmd."
        : ReleaseKey.PublicKey.Length == 0 ? "Esta versión no sabe comprobar firmas: instala la nueva a mano una vez."
        : null;

    private UpdateState Idle() => new() { Phase = "idle", Unavailable = Unavailable(), Installed = Installed, Last = Last };

    private void Set(string phase, string? tag, int? percent = null, string? error = null)
    {
        lock (_lock) _state = new UpdateState { Phase = phase, Tag = tag, Percent = percent, Error = error, Unavailable = Unavailable(), Installed = Installed, Last = Last };
    }

    /// <summary>The last update's result, read once: install.ps1 writes it before this copy of the agent starts.</summary>
    public static readonly UpdateResult? Last = ReadResult(Path.Combine(Folder, "resultado.txt"));

    public static UpdateResult? ReadResult(string file)
    {
        try
        {
            var fi = new FileInfo(file);
            if (!fi.Exists || fi.Length > 4096) return null;
            var kv = new Dictionary<string, string>();
            foreach (var line in File.ReadLines(file))
                if (line.IndexOf('=') is var i and > 0) kv[line[..i].Trim()] = line[(i + 1)..].Trim();
            if (!kv.TryGetValue("version", out var v) || UpdateSignature.Parse(v) is null) return null;
            if (!kv.TryGetValue("result", out var r) || r is not ("ok" or "rolledback" or "failed")) return null;
            var from = kv.GetValueOrDefault("from") is { } f && UpdateSignature.Parse(f) is not null ? f : null;
            DateTimeOffset? when = DateTimeOffset.TryParse(kv.GetValueOrDefault("when"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var w) ? w : null;
            var text = kv.GetValueOrDefault("text") is { Length: > 0 } t ? t[..Math.Min(t.Length, 300)] : null;
            return new UpdateResult(v, from, when, r, text);
        }
        catch { return null; } // unreadable: as if there had been none
    }

    /// <summary>Starts updating to the newest signed release, unless it is already on its way.</summary>
    public UpdateState Start()
    {
        lock (_lock)
        {
            if (_state.Phase is "checking" or "downloading" or "verifying" or "installing") return _state;
            if (Unavailable() is { } why) return _state = new UpdateState { Phase = "failed", Error = why, Unavailable = why, Installed = Installed, Last = Last };
            if (_live.Current.Game is not null) return _state = Failed(null, "Hay un juego abierto: actualiza cuando lo cierres.");
            _state = new UpdateState { Phase = "checking", Installed = Installed, Last = Last };
        }
        _ = Task.Run(Run);
        return State;
    }

    private UpdateState Failed(string? tag, string error) => new() { Phase = "failed", Tag = tag, Error = error, Unavailable = Unavailable(), Installed = Installed, Last = Last };

    private async Task Run()
    {
        string? tag = null;
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5, ConnectTimeout = TimeSpan.FromSeconds(15) })
            { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Pulso-agent");

            // 1. Which release: the latest, if newer than this one.
            using (var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest"))
            {
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var res = await http.SendAsync(req);
                res.EnsureSuccessStatusCode();
                if (res.Content.Headers.ContentLength > 1 << 20) throw new UpdateException("GitHub ha respondido algo inesperado.");
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            }
            if (tag is null || !UpdateSignature.StableTag().IsMatch(tag)) throw new UpdateException("GitHub no ha dicho cuál es la última versión.");
            if (!UpdateSignature.IsNewer(tag, Installed!)) { Set("failed", tag, error: $"Ya tienes la última versión ({Installed})."); return; }
            _log.LogInformation("update: {Installed} -> {Tag}", Installed, tag);

            // 2. Its signature, then the ZIP (hashed while it arrives), both into a folder only administrators can write.
            Set("downloading", tag, 0);
            lock (_lock) CleanUp();
            Directory.CreateDirectory(Folder);
            var baseUrl = $"https://github.com/{Repo}/releases/download/{tag}/";
            string sig;
            using (var res = await http.GetAsync(baseUrl + Asset + ".sig", HttpCompletionOption.ResponseHeadersRead))
            {
                if (res.StatusCode == System.Net.HttpStatusCode.NotFound) throw new UpdateException($"La {tag} aún no está firmada: prueba dentro de un rato.");
                res.EnsureSuccessStatusCode();
                var bytes = await ReadCapped(res, UpdateSignature.MaxBytes);
                sig = System.Text.Encoding.UTF8.GetString(bytes);
            }
            var zip = Path.Combine(Folder, Asset);
            byte[] hash;
            using (var res = await http.GetAsync(baseUrl + Asset, HttpCompletionOption.ResponseHeadersRead))
            {
                res.EnsureSuccessStatusCode();
                var total = res.Content.Headers.ContentLength;
                if (total > MaxZip) throw new UpdateException("La descarga es demasiado grande.");
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var input = await res.Content.ReadAsStreamAsync();
                await using var output = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None);
                var buf = new byte[81920];
                long got = 0;
                int n;
                while ((n = await input.ReadAsync(buf)) > 0)
                {
                    got += n;
                    if (got > MaxZip) throw new UpdateException("La descarga es demasiado grande.");
                    sha.AppendData(buf, 0, n);
                    await output.WriteAsync(buf.AsMemory(0, n));
                    if (total > 0) Set("downloading", tag, (int)(got * 100 / total.Value));
                }
                hash = sha.GetHashAndReset();
            }

            // 3. Only what the maintainer's key signed, for exactly this version.
            Set("verifying", tag);
            if (!UpdateSignature.Verify(tag, hash, sig, ReleaseKey.PublicKey))
            {
                _log.LogWarning("update {Tag}: the signature does not match ({Hash})", tag, Convert.ToHexStringLower(hash));
                throw new UpdateException("La firma de la descarga no es válida: no se ha instalado nada.");
            }
            var dir = Path.Combine(Folder, tag);
            Unpack(zip, dir);
            var root = Path.Combine(dir, "Pulso");
            var script = Path.Combine(root, "scripts", "install.ps1");
            if (ReadInstalled(Path.Combine(root, "dist", "release.txt")) != tag || !File.Exists(script))
                throw new UpdateException("La descarga no tiene lo que se esperaba: no se ha instalado nada.");

            // 4. Its own installer, which waits for this agent to stop, copies it into Program Files and opens Pulso again.
            if (_live.Current.Game is not null) throw new UpdateException("Se ha abierto un juego: actualiza cuando lo cierres.");
            Set("installing", tag);
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Security.DataFolder,
            };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script, "-Copy", "-Update" })
                psi.ArgumentList.Add(a);
            using (Process.Start(psi)) { }
            _log.LogInformation("update {Tag}: installer started, stopping", tag);
            await Task.Delay(1500); // the widget hears «installing» before the agent goes
            _life.StopApplication();
        }
        catch (Exception e)
        {
            var text = e is UpdateException ? e.Message
                : e is HttpRequestException or TaskCanceledException or IOException ? "No se ha podido descargar: revisa la conexión y vuelve a intentarlo."
                : "No se ha podido actualizar.";
            _log.LogWarning(e, "update {Tag} failed", tag);
            lock (_lock) { _state = Failed(tag, text); CleanUp(); }
        }
    }

    private static async Task<byte[]> ReadCapped(HttpResponseMessage res, int max)
    {
        if (res.Content.Headers.ContentLength > max) throw new UpdateException("La firma descargada no es válida.");
        await using var s = await res.Content.ReadAsStreamAsync();
        var buf = new byte[max + 1];
        int got = 0, n;
        while (got < buf.Length && (n = await s.ReadAsync(buf.AsMemory(got))) > 0) got += n;
        if (got > max) throw new UpdateException("La firma descargada no es válida.");
        return buf[..got];
    }

    /// <summary>Unpacks a signed ZIP, still within limits (entries, total size) and only inside <paramref name="dir"/>.</summary>
    public static void Unpack(string zip, string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        var full = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count > MaxEntries) throw new UpdateException("La descarga no tiene lo que se esperaba.");
        long total = 0;
        foreach (var e in archive.Entries)
        {
            total += e.Length;
            if (total > MaxUnpacked) throw new UpdateException("La descarga no tiene lo que se esperaba.");
            var to = Path.GetFullPath(Path.Combine(dir, e.FullName));
            if (!to.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new UpdateException("La descarga no tiene lo que se esperaba.");
            if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(to); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            e.ExtractToFile(to, overwrite: false);
        }
    }

    /// <summary>Empties the update folder (the installer's log and the last result stay).</summary>
    private void CleanUp()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var d in Directory.GetDirectories(Folder)) Directory.Delete(d, recursive: true);
            foreach (var f in Directory.GetFiles(Folder)) if (!f.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("resultado.txt", StringComparison.OrdinalIgnoreCase)) File.Delete(f);
        }
        catch (Exception e) { _log.LogDebug(e, "update folder clean-up"); }
    }

    public static string? ReadInstalled(string file)
    {
        try
        {
            var fi = new FileInfo(file);
            if (!fi.Exists || fi.Length > 4096) return null;
            foreach (var line in File.ReadLines(file))
                if (line.StartsWith("version=", StringComparison.Ordinal) && UpdateSignature.Parse(line[8..].Trim()) is not null) return line[8..].Trim();
        }
        catch { /* unreadable: as if there were none */ }
        return null;
    }
}

public sealed class UpdateException(string message) : Exception(message);
