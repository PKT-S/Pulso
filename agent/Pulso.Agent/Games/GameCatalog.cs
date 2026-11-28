using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.Win32;
using Pulso.Agent.Storage;

namespace Pulso.Agent.Games;

/// <summary>
/// Each game's real name and icon, from what is already on disk: the store's own record of it (Steam's
/// appmanifest, Epic's manifest, GOG's goggame-*.info, Xbox's MicrosoftGame.config) and the icon inside its exe.
/// Kept in the games table, so a session shows "Clair Obscur: Expedition 33" and its icon, not SandFall-Win64-Shipping.
/// <para>Security: these files are in folders any user can write to, and the agent runs as administrator. They are
/// only read, never run or loaded: text and JSON go through managed parsers, the XML with DTDs and external
/// resolution off, and the exe's resources through a bounds-checked reader of our own (no LoadLibrary, no
/// ExtractIcon). The icon's bytes are stored and served as they are, never decoded here: the widget (not elevated)
/// and the browser decode them. Sizes are capped everywhere.</para>
/// </summary>
public sealed class GameCatalog
{
    private const int MaxIcon = 1 << 20, MaxRsrc = 32 << 20, MaxText = 256 << 10;
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private readonly Db _db;
    private readonly ILogger<GameCatalog> _log;
    private readonly HashSet<string> _pending = [];

    public GameCatalog(Db db, ILogger<GameCatalog> log)
    {
        _db = db; _log = log;
        _db.Exec("CREATE TABLE IF NOT EXISTS games(exe TEXT PRIMARY KEY, name TEXT, icon BLOB, icon_type TEXT)");
        // past sessions recorded before the catalog (or whose exe was not found then): look for their exe once per start
        Task.Run(Backfill);
    }

    /// <summary>The name to record for a game that is starting; its icon is read in the background.</summary>
    public string Learn(string exe, string? path)
    {
        var key = exe.ToLowerInvariant();
        string? name = null;
        if (path is not null)
        {
            try { name = StoreName(path); } catch (Exception e) { _log.LogDebug(e, "store name"); }
        }
        name ??= Win32.FriendlyName(exe, path);
        if (path is not null)
            lock (_pending)
                if (_pending.Add(key))
                    _ = Task.Run(() => { try { Save(key, name, path); } finally { lock (_pending) _pending.Remove(key); } });
        return name;
    }

    public (byte[] Data, string Type)? IconOf(string exe)
    {
        var rows = _db.Query("SELECT icon, icon_type FROM games WHERE exe=$e AND icon IS NOT NULL", r => ((byte[])r[0], r.GetString(1)), ("$e", exe.ToLowerInvariant()));
        return rows.Count > 0 ? rows[0] : null;
    }

    private void Save(string key, string name, string path)
    {
        (byte[] Data, string Type)? icon = null;
        try { icon = ExeIcon(path) ?? SteamIcon(path); } catch (Exception e) { _log.LogDebug(e, "icon"); }
        _db.Exec("""
            INSERT INTO games(exe, name, icon, icon_type) VALUES ($e, $n, $i, $t)
            ON CONFLICT(exe) DO UPDATE SET name=excluded.name, icon=COALESCE(excluded.icon, games.icon), icon_type=COALESCE(excluded.icon_type, games.icon_type)
            """, ("$e", key), ("$n", name), ("$i", icon?.Data), ("$t", icon?.Type));
        _log.LogInformation("Game: {Exe} = {Name}{Icon}", key, name, icon is null ? " (no icon)" : "");
    }

    private void Backfill()
    {
        try
        {
            var missing = _db.Query("SELECT DISTINCT lower(s.exe) FROM sessions s LEFT JOIN games g ON g.exe = lower(s.exe) WHERE g.exe IS NULL", r => r.GetString(0));
            if (missing.Count == 0) return;
            var found = FindInSteam(missing.ToHashSet(StringComparer.OrdinalIgnoreCase));
            foreach (var (exe, path) in found)
            {
                string name;
                try { name = StoreName(path) ?? Win32.FriendlyName(exe, path); } catch { name = Win32.FriendlyName(exe, path); }
                Save(exe, name, path);
            }
        }
        catch (Exception e) { _log.LogWarning(e, "Game catalog backfill failed"); }
    }

    // ------------------------------------------------------------------ names
    /// <summary>The name the store gives the game whose exe is at <paramref name="path"/>, if it has a record of it.</summary>
    public static string? StoreName(string path) => Clean(SteamName(path) ?? EpicName(path) ?? GogName(path) ?? XboxName(path));

    private static string? Clean(string? s)
    {
        if (s is null) return null;
        var t = new string(s.Where(c => !char.IsControl(c)).ToArray()).Replace("®", "").Replace("™", "").Trim();
        if (t.Length is < 2 or > 100 || t.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return null;
        return t;
    }

    /// <summary>…\steamapps\common\&lt;installdir&gt;\…\game.exe → steamapps\appmanifest_*.acf with that installdir.</summary>
    private static string? SteamName(string path)
    {
        if (SteamApp(path) is not { } app) return null;
        return Vdf(app.Manifest, "name");
    }

    private static (string Steamapps, string Manifest, string AppId)? SteamApp(string path)
    {
        var parts = Path.GetFullPath(path).Split(Path.DirectorySeparatorChar);
        for (var i = parts.Length - 3; i >= 1; i--)
        {
            if (!parts[i].Equals("common", StringComparison.OrdinalIgnoreCase) || !parts[i - 1].Equals("steamapps", StringComparison.OrdinalIgnoreCase)) continue;
            var steamapps = string.Join(Path.DirectorySeparatorChar, parts[..i]);
            var install = parts[i + 1];
            foreach (var acf in SafeFiles(steamapps, "appmanifest_*.acf"))
                if (string.Equals(Vdf(acf, "installdir"), install, StringComparison.OrdinalIgnoreCase) && Vdf(acf, "appid") is { } id && id.All(char.IsAsciiDigit))
                    return (steamapps, acf, id);
            return null;
        }
        return null;
    }

    /// <summary>A top-level "key" "value" of a Steam .acf/.vdf file (quoted, with \\ and \" escapes).</summary>
    private static string? Vdf(string file, string key)
    {
        if (ReadText(file) is not { } text) return null;
        foreach (var raw in text.Split('\n'))
        {
            var q = Quoted(raw.Trim());
            if (q.Count >= 2 && q[0].Equals(key, StringComparison.OrdinalIgnoreCase)) return q[1];
        }
        return null;
    }

    private static List<string> Quoted(string line)
    {
        var res = new List<string>();
        var sb = new StringBuilder();
        var inQ = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (!inQ) { if (c == '"') { inQ = true; sb.Clear(); } continue; }
            if (c == '\\' && i + 1 < line.Length) { sb.Append(line[++i]); continue; }
            if (c == '"') { inQ = false; res.Add(sb.ToString()); continue; }
            sb.Append(c);
        }
        return res;
    }

    /// <summary>Epic: %ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item (JSON) whose InstallLocation holds the exe.</summary>
    private static string? EpicName(string path)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        foreach (var item in SafeFiles(dir, "*.item"))
        {
            try
            {
                if (ReadText(item) is not { } text) continue;
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
                var root = doc.RootElement;
                if (root.TryGetProperty("InstallLocation", out var loc) && loc.GetString() is { Length: > 3 } l && Inside(path, l)
                    && root.TryGetProperty("DisplayName", out var n)) return n.GetString();
            }
            catch (JsonException) { }
        }
        return null;
    }

    /// <summary>GOG: goggame-*.info (JSON, "name") in the game's folder or one above the exe.</summary>
    private static string? GogName(string path)
    {
        var dir = Path.GetDirectoryName(path);
        for (var up = 0; up < 5 && dir is not null; up++, dir = Path.GetDirectoryName(dir))
            foreach (var info in SafeFiles(dir, "goggame-*.info"))
            {
                try
                {
                    if (ReadText(info) is not { } text) continue;
                    using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
                    if (doc.RootElement.TryGetProperty("name", out var n)) return n.GetString();
                }
                catch (JsonException) { }
            }
        return null;
    }

    /// <summary>Xbox / Game Pass: MicrosoftGame.config beside the exe or above it (ShellVisuals DefaultDisplayName).</summary>
    private static string? XboxName(string path)
    {
        var dir = Path.GetDirectoryName(path);
        for (var up = 0; up < 5 && dir is not null; up++, dir = Path.GetDirectoryName(dir))
        {
            var cfg = Path.Combine(dir, "MicrosoftGame.config");
            if (!File.Exists(cfg) || ReadText(cfg) is not { } text) continue;
            try
            {
                using var xr = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxText });
                while (xr.Read())
                    if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "ShellVisuals" && xr.GetAttribute("DefaultDisplayName") is { } n) return n;
            }
            catch (XmlException) { }
            return null;
        }
        return null;
    }

    private static bool Inside(string path, string folder)
    {
        var f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, pattern).Take(500).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? ReadText(string file)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > MaxText) return null;
            using var sr = new StreamReader(fs, Encoding.UTF8);
            return sr.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // ------------------------------------------------------------------ past sessions
    /// <summary>Exes with sessions but no catalog entry, looked for in the Steam libraries (a few levels deep).</summary>
    private static Dictionary<string, string> FindInSteam(HashSet<string> exes)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lib in SteamLibraries())
        {
            var common = Path.Combine(lib, "steamapps", "common");
            if (!Directory.Exists(common)) continue;
            foreach (var exe in exes.Where(e => !found.ContainsKey(e)).ToList())
            {
                try
                {
                    var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = FileAttributes.ReparsePoint };
                    if (Directory.EnumerateFiles(common, exe, opts).FirstOrDefault() is { } p) found[exe] = p;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return found;
    }

    private static List<string> SteamLibraries()
    {
        var libs = new List<string>();
        var steam = SteamRoot();
        if (Directory.Exists(steam)) libs.Add(steam);
        if (ReadText(Path.Combine(steam, "steamapps", "libraryfolders.vdf")) is { } vdf)
            foreach (var line in vdf.Split('\n'))
                if (Quoted(line.Trim()) is [var k, var v] && k.Equals("path", StringComparison.OrdinalIgnoreCase) && Directory.Exists(v)
                    && !libs.Contains(v, StringComparer.OrdinalIgnoreCase)) libs.Add(v);
        return libs;
    }

    /// <summary>Where Steam itself is installed (its libraries can be elsewhere; its cache is here).</summary>
    private static string SteamRoot()
    {
        string? steam = null;
        try { steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string; } catch { }
        return Path.GetFullPath(steam ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
    }

    // ------------------------------------------------------------------ icons
    /// <summary>The exe's own icon: its first icon group's largest image, as PNG when stored as PNG, else wrapped in a
    /// one-image .ico. Read from the .rsrc section only, with every offset checked.</summary>
    public static (byte[] Data, string Type)? ExeIcon(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[4096];
        var n = fs.ReadAtLeast(head, head.Length, false);
        var h = head.AsSpan(0, n);
        if (n < 64 || h[0] != 'M' || h[1] != 'Z') return null;
        var pe = I32(h, 0x3c);
        if (pe < 0 || pe + 24 > n || U32(h, pe) != 0x4550) return null; // "PE\0\0"
        int sections = U16(h, pe + 6), optSize = U16(h, pe + 20);
        var magic = U16(h, pe + 24);
        var dd = pe + 24 + (magic == 0x20b ? 112 : 96);
        if (dd + 24 > n) return null;
        var rsrcRva = U32(h, dd + 16);
        if (rsrcRva == 0) return null;
        var table = pe + 24 + optSize;
        for (var i = 0; i < sections && table + i * 40 + 40 <= n; i++)
        {
            var s = table + i * 40;
            uint va = U32(h, s + 12), vsize = U32(h, s + 8), rawSize = U32(h, s + 16), raw = U32(h, s + 20);
            if (rsrcRva < va || rsrcRva >= va + Math.Max(vsize, rawSize)) continue;
            if (rawSize > MaxRsrc || raw + (long)rawSize > fs.Length) return null;
            var sec = new byte[rawSize];
            fs.Position = raw;
            if (fs.ReadAtLeast(sec, sec.Length, false) != sec.Length) return null;
            return IconFromRsrc(sec, (int)(rsrcRva - va), va);
        }
        return null;
    }

    private static (byte[] Data, string Type)? IconFromRsrc(byte[] sec, int root, uint va)
    {
        var d = sec.AsSpan();
        // the exe's icon is the first RT_GROUP_ICON (14), first name, first language
        if (Leaf(d, root, root, 14, null, va) is not { } group || group.Length < 6) return null;
        var g = group.AsSpan();
        var count = Math.Min((int)U16(g, 4), 64);
        int best = -1, bestSize = 0;
        for (var i = 0; i < count && 6 + i * 14 + 14 <= g.Length; i++)
        {
            var e = 6 + i * 14;
            var w = g[e] == 0 ? 256 : g[e];
            if (w > bestSize) { bestSize = w; best = i; }
        }
        if (best < 0) return null;
        var be = 6 + best * 14;
        var id = U16(g, be + 12);
        if (Leaf(d, root, root, 3, id, va) is not { } img || img.Length < 8 || img.Length > MaxIcon) return null;
        if (img.AsSpan(0, 8).SequenceEqual(Png)) return (img, "image/png");
        // a DIB: an .ico of one image (ICONDIR + ICONDIRENTRY, then the image as stored in the exe)
        var ico = new byte[6 + 16 + img.Length];
        var o = ico.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(o[2..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(o[4..], 1);
        o[6] = g[be]; o[7] = g[be + 1]; o[8] = g[be + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(o[10..], U16(g, be + 4));
        BinaryPrimitives.WriteUInt16LittleEndian(o[12..], U16(g, be + 6));
        BinaryPrimitives.WriteUInt32LittleEndian(o[14..], (uint)img.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(o[18..], 22);
        img.CopyTo(o[22..]);
        return (ico, "image/x-icon");
    }

    /// <summary>type → name (or the first) → first language → the data it points at.</summary>
    private static byte[]? Leaf(ReadOnlySpan<byte> d, int root, int dir, uint type, uint? name, uint va)
    {
        if (Entry(d, root, dir, type) is not { } t || (t & 0x80000000) == 0) return null;
        if (Entry(d, root, root + (int)(t & 0x7fffffff), name) is not { } nm || (nm & 0x80000000) == 0) return null;
        if (Entry(d, root, root + (int)(nm & 0x7fffffff), null) is not { } lang || (lang & 0x80000000) != 0) return null;
        var de = root + (int)lang;
        if (de < 0 || de + 8 > d.Length) return null;
        uint rva = U32(d, de), size = U32(d, de + 4);
        if (size == 0 || size > MaxIcon || rva < va) return null;
        var off = (long)(rva - va);
        if (off + size > d.Length) return null;
        return d.Slice((int)off, (int)size).ToArray();
    }

    /// <summary>The entry with this id in a resource directory (or its first entry when <paramref name="id"/> is null).</summary>
    private static uint? Entry(ReadOnlySpan<byte> d, int root, int dir, uint? id)
    {
        if (dir < root || dir + 16 > d.Length) return null;
        int named = U16(d, dir + 12), ids = U16(d, dir + 14), total = Math.Min(named + ids, 4096);
        for (var i = 0; i < total; i++)
        {
            var e = dir + 16 + i * 8;
            if (e + 8 > d.Length) return null;
            var nameField = U32(d, e);
            if (id is null || (nameField & 0x80000000) == 0 && nameField == id) return U32(d, e + 4);
        }
        return null;
    }

    /// <summary>Fallback: the small icon Steam keeps for the game (librarycache\&lt;appid&gt;\&lt;sha1&gt;.jpg), if it is a JPEG.</summary>
    private static (byte[] Data, string Type)? SteamIcon(string path)
    {
        if (SteamApp(path) is not { } app) return null;
        var cache = Path.Combine(SteamRoot(), "appcache", "librarycache", app.AppId);
        foreach (var f in SafeFiles(cache, "*.jpg"))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            if (name.Length != 40 || !name.All(char.IsAsciiHexDigit)) continue;
            try
            {
                var info = new FileInfo(f);
                if (info.Length is < 64 or > 64 << 10) continue;
                var bytes = File.ReadAllBytes(f);
                if (bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return (bytes, "image/jpeg");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static ushort U16(ReadOnlySpan<byte> b, int o) => o >= 0 && o + 2 <= b.Length ? BinaryPrimitives.ReadUInt16LittleEndian(b[o..]) : (ushort)0;
    private static uint U32(ReadOnlySpan<byte> b, int o) => o >= 0 && o + 4 <= b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(b[o..]) : 0;
    private static int I32(ReadOnlySpan<byte> b, int o) => (int)U32(b, o);
}
