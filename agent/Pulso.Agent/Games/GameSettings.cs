using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Pulso.Agent.Games;

/// <summary>
/// A game's graphics settings at the start of each session, so a change shows up as a before/after marker ("since you
/// lowered the shadows…"). Found by where the game keeps them: Steam's Source 2 games (video.txt in Steam's userdata),
/// Unreal games (GameUserSettings.ini under %LOCALAPPDATA%\&lt;project&gt;), Destiny 2 (cvars.xml) and Baldur's Gate 3
/// (graphicSettings.lsx). Read like any user file (no links, at most 256 KB) and kept as sorted "key=value" lines;
/// positions, versions and other values that change on their own are left out.
/// </summary>
public static partial class GameSettings
{
    private const int MaxBytes = 256 * 1024, MaxKeys = 300;

    /// <summary>The settings as "key=value" lines, or null when this game's are not known.</summary>
    public static string? Read(string? exePath)
    {
        if (exePath is null) return null;
        try
        {
            var file = Locate(exePath);
            if (file is null) return null;
            var lines = Security.ReadUserLines(file, MaxBytes);
            if (lines.Length == 0) return null;
            var pairs = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".txt" => KeyValues(lines),
                ".ini" => Ini(lines),
                ".xml" => Cvars(lines),
                ".lsx" => Lsx(lines),
                _ => [],
            };
            var kept = pairs.Where(p => Useful(p.Key) && p.Value.Length <= 40)
                .GroupBy(p => p.Key).Select(g => g.Last()).OrderBy(p => p.Key, StringComparer.Ordinal).Take(MaxKeys)
                .Select(p => $"{p.Key}={p.Value}").ToList();
            return kept.Count == 0 ? null : string.Join('\n', kept);
        }
        catch { return null; }
    }

    private static string? Locate(string exe)
    {
        var name = Path.GetFileName(exe).ToLowerInvariant();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (name == "destiny2.exe") return Existing(Path.Combine(roaming, "Bungie", "DestinyPC", "prefs", "cvars.xml"));
        if (name is "bg3.exe" or "bg3_dx11.exe") return Existing(Path.Combine(local, "Larian Studios", "Baldur's Gate 3", "graphicSettings.lsx"));

        // Unreal: <project>\Binaries\Win64\<exe> keeps its settings in %LOCALAPPDATA%\<project>\Saved\Config\Windows*
        var dir = new DirectoryInfo(Path.GetDirectoryName(exe)!);
        if (dir.Parent is { Name: var bin } binDir && bin.Equals("Binaries", StringComparison.OrdinalIgnoreCase) && binDir.Parent is { } project)
        {
            var cfg = new DirectoryInfo(Path.Combine(local, project.Name, "Saved", "Config"));
            if (cfg.Exists)
                return cfg.GetDirectories("Win*").Select(d => new FileInfo(Path.Combine(d.FullName, "GameUserSettings.ini")))
                    .Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        }

        // Steam (Source 2): the game's app id from its library's manifests, then *video*.txt in userdata\<user>\<appid>\local\cfg
        var common = exe.IndexOf(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
        if (common < 0) return null;
        var library = exe[..common];
        var install = exe[(common + @"\steamapps\common\".Length)..].Split('\\')[0];
        var appId = AppId(Path.Combine(library, "steamapps"), install);
        if (appId is null || SteamPath() is not { } steam) return null;
        var userdata = new DirectoryInfo(Path.Combine(steam, "userdata"));
        if (!userdata.Exists) return null;
        return userdata.GetDirectories().Select(u => new DirectoryInfo(Path.Combine(u.FullName, appId, "local", "cfg")))
            .Where(d => d.Exists).SelectMany(d => d.GetFiles("*video*.txt")).Where(f => !f.Name.Contains("default", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;

    private static string? SteamPath()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return k?.GetValue("SteamPath") is string p && Directory.Exists(p) ? Path.GetFullPath(p) : null;
    }

    private static string? AppId(string steamapps, string installDir)
    {
        if (!Directory.Exists(steamapps)) return null;
        foreach (var m in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
        {
            var kv = KeyValues(Security.ReadUserLines(m, 64 * 1024)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            if (kv.TryGetValue("installdir", out var d) && d.Equals(installDir, StringComparison.OrdinalIgnoreCase) && kv.TryGetValue("appid", out var id) && id.All(char.IsAsciiDigit))
                return id;
        }
        return null;
    }

    // ---- formats
    [GeneratedRegex("^\\s*\"([^\"]+)\"\\s+\"([^\"]*)\"\\s*$")] private static partial Regex KvLine();
    [GeneratedRegex("<cvar\\s+name=\"([^\"]+)\"\\s+value=\"([^\"]*)\"")] private static partial Regex CvarLine();
    [GeneratedRegex("<attribute\\s+id=\"([^\"]+)\"[^>]*\\svalue=\"([^\"]*)\"")] private static partial Regex LsxAttr();

    /// <summary>Valve's KeyValues: "key"  "value".</summary>
    internal static List<KeyValuePair<string, string>> KeyValues(string[] lines) =>
        lines.Select(l => KvLine().Match(l)).Where(m => m.Success).Select(m => KeyValuePair.Create(m.Groups[1].Value, m.Groups[2].Value)).ToList();

    /// <summary>Unreal's ini: only the scalability groups and the game's user settings sections.</summary>
    internal static List<KeyValuePair<string, string>> Ini(string[] lines)
    {
        var list = new List<KeyValuePair<string, string>>();
        var keep = false;
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l.StartsWith('[')) { keep = l.Contains("Scalability", StringComparison.OrdinalIgnoreCase) || l.Contains("GameUserSettings", StringComparison.OrdinalIgnoreCase); continue; }
            var eq = l.IndexOf('=');
            if (keep && eq > 0) list.Add(KeyValuePair.Create(l[..eq].Trim(), l[(eq + 1)..].Trim()));
        }
        return list;
    }

    internal static List<KeyValuePair<string, string>> Cvars(string[] lines) =>
        lines.Select(l => CvarLine().Match(l)).Where(m => m.Success).Select(m => KeyValuePair.Create(m.Groups[1].Value, m.Groups[2].Value)).ToList();

    /// <summary>Larian's lsx: a MapKey attribute followed by its Value.</summary>
    internal static List<KeyValuePair<string, string>> Lsx(string[] lines)
    {
        var list = new List<KeyValuePair<string, string>>();
        string? key = null;
        foreach (var l in lines)
        {
            var m = LsxAttr().Match(l);
            if (!m.Success) continue;
            if (m.Groups[1].Value == "MapKey") key = m.Groups[2].Value;
            else if (m.Groups[1].Value == "Value" && key is not null) { list.Add(KeyValuePair.Create(key, m.Groups[2].Value)); key = null; }
        }
        return list;
    }

    /// <summary>Not settings: where the window was, versions, device ids, times, the last-used things.</summary>
    internal static bool Useful(string key)
    {
        var k = key.ToLowerInvariant();
        string[] skip = ["position", "version", "vendorid", "deviceid", "knowndevice", "lastconfirmed", "lastuser", "lastrecommended", "lastcpu", "lastgpu",
                         "timestamp", "time", "date", "window_pos", "windowposx", "windowposy", "guid", "benchmark", "monitor", "adapter", "display_index"];
        return k.Length is > 0 and <= 80 && !skip.Any(k.Contains);
    }
}
