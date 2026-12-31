using Pulso.Agent.Sensors;
using Pulso.Agent.Storage;

namespace Pulso.Agent;

/// <summary>
/// Command line and user config.
///   --track game.exe   always follow this exe, even if it is not in front (testing, windowed games)
///   --min-minutes 2    sessions shorter than this are discarded
///   --gpu "RX 7900"    the graphics card to watch when there are several (part of its name)
/// %LOCALAPPDATA%Pulsogames.txt: one exe per line that counts as a game even when not fullscreen.
/// gpu.txt, in the same folder and only if the user creates it: the same as --gpu, for the installed agent.
/// </summary>
public static class Options
{
    public static HashSet<string> Forced { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static HashSet<string> ExtraGames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static double MinMinutes { get; private set; } = 2;
    /// <summary>Per-user and editable without administrator; the elevated agent only reads it (never follows links).</summary>
    public static readonly string GamesFile = Path.Combine(Security.UserFolder, "games.txt");
    /// <summary>Read like <see cref="GamesFile"/>; never created by Pulso.</summary>
    public static readonly string GpuFile = Path.Combine(Security.UserFolder, "gpu.txt");
    /// <summary>The graphics card the user wants to watch, ready to compare (see GpuSelector), or null: Pulso picks it.</summary>
    public static string? Gpu { get; private set; }
    public static bool Debug { get; private set; }

    public static void Load(string[] args)
    {
        Debug = args.Contains("--debug");
        string? gpu = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--track") Forced.Add(args[++i]);
            else if (args[i] == "--gpu") gpu = args[++i];
            else if (args[i] == "--min-minutes" && double.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var m)) { MinMinutes = Math.Max(0.1, m); i++; }
        }
        Gpu = PickGpu(gpu, Security.ReadUserLines(GpuFile));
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

    /// <summary>The card asked for: the command line's or else the file's first line that is not a comment.</summary>
    public static string? PickGpu(string? argument, IEnumerable<string> lines) =>
        GpuSelector.CleanPreference(argument)
        ?? lines.Where(l => !l.TrimStart().StartsWith('#')).Select(GpuSelector.CleanPreference).FirstOrDefault(l => l is not null);
}
