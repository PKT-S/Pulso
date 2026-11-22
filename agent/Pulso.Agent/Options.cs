using Pulso.Agent.Storage;

namespace Pulso.Agent;

/// <summary>
/// Command line and user config.
///   --track game.exe   always follow this exe, even if it is not in front (testing, windowed games)
///   --min-minutes 2    sessions shorter than this are discarded
/// %LOCALAPPDATA%Pulsogames.txt: one exe per line that counts as a game even when not fullscreen.
/// </summary>
public static class Options
{
    public static HashSet<string> Forced { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static HashSet<string> ExtraGames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static double MinMinutes { get; private set; } = 2;
    /// <summary>Per-user and editable without administrator; the elevated agent only reads it (never follows links).</summary>
    public static readonly string GamesFile = Path.Combine(Security.UserFolder, "games.txt");
    public static bool Debug { get; private set; }

    public static void Load(string[] args)
    {
        Debug = args.Contains("--debug");
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--track") Forced.Add(args[++i]);
            else if (args[i] == "--min-minutes" && double.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var m)) { MinMinutes = Math.Max(0.1, m); i++; }
        }
        // Only a non-elevated agent creates the file: an elevated one never writes where ordinary users can.
        if (!Security.Elevated && !File.Exists(GamesFile))
        {
            Directory.CreateDirectory(Security.UserFolder);
            File.WriteAllText(GamesFile, "# Pulso: un .exe por línea que cuente como juego aunque no esté a pantalla completa.\n# Ejemplo: MiJuego.exe\n");
        }
        foreach (var line in Security.ReadUserLines(GamesFile))
        {
            var l = line.Trim();
            if (l.Length > 0 && !l.StartsWith('#')) ExtraGames.Add(l);
        }
    }
}
