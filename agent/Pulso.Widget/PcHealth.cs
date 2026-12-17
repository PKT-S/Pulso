using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>Something that went wrong on the PC, from Windows' event logs (the agent's PcEvents): the graphics driver
/// reset, an NVIDIA driver error, a hardware error (WHEA), the PC switching off without shutting down, or one of your
/// games closing with an error or hanging. With the session it happened in and the driver of the last session before it.</summary>
public sealed record PcEvent(DateTime When, string Kind, string? Detail, string? Exe, long? Session, string? Driver)
{
    public static readonly string[] Kinds = ["gpu_reset", "gpu_error", "whea", "power_loss", "game_crash", "game_hang"];

    public static string Name(string kind) => kind switch
    {
        "gpu_reset" => "El driver de la gráfica se reinició",
        "gpu_error" => "Error del driver de la gráfica",
        "whea" => "Error de hardware",
        "power_loss" => "El PC se apagó sin cerrar Windows",
        "game_crash" => "El juego se cerró con un error",
        "game_hang" => "El juego dejó de responder",
        _ => "Otro",
    };

    /// <summary>What it usually means, in a sentence.</summary>
    public static string Meaning(string kind) => kind switch
    {
        "gpu_reset" => "La pantalla se queda en negro un momento y vuelve: el driver no respondió y Windows lo reinició (TDR). Suele ser el driver, un overclock o undervolt de la gráfica, o la fuente.",
        "gpu_error" => "El driver de NVIDIA anotó un error (Xid). Uno suelto no preocupa; varios seguidos apuntan al driver, a un overclock de la gráfica o a su alimentación.",
        "whea" => "Windows anotó un error de hardware. Los corregidos no cuelgan el PC, pero son el primer aviso de un perfil EXPO, un undervolt o un overclock que no es del todo estable.",
        "power_loss" => "El PC se reinició o se apagó sin pasar por «Apagar»: un cuelgue, un corte de luz o el botón. Si pasa jugando, suele ser inestabilidad o la fuente.",
        "game_crash" => "Windows anotó que el juego se cerró por un error. Si se repite tras un driver o un parche, el culpable suele ser ese cambio.",
        "game_hang" => "El juego dejó de responder y Windows lo anotó.",
        _ => "",
    };

    public static Color Tone(string kind) => kind switch
    {
        "gpu_reset" or "power_loss" or "game_crash" => Palette.Neg,
        "whea" or "gpu_error" or "game_hang" => Palette.Warn,
        _ => Palette.Muted,
    };
}

/// <summary>Small statistics for «¿mejoró de verdad?».</summary>
public static class Stats
{
    /// <summary>The 95 % interval of the difference of means (after − before), Welch's: each side with its own spread.
    /// Null with fewer than two on a side.</summary>
    public static (double Lo, double Hi)? DiffInterval(IReadOnlyList<double> before, IReadOnlyList<double> after)
    {
        if (before.Count < 2 || after.Count < 2) return null;
        double mb = before.Average(), ma = after.Average();
        double vb = before.Sum(x => (x - mb) * (x - mb)) / (before.Count - 1), va = after.Sum(x => (x - ma) * (x - ma)) / (after.Count - 1);
        double sb = vb / before.Count, sa = va / after.Count, se = Math.Sqrt(sa + sb);
        var d = ma - mb;
        if (se == 0) return (d, d);
        var df = (sa + sb) * (sa + sb) / (sb * sb / (before.Count - 1) + sa * sa / (after.Count - 1));
        var t = T975(df);
        return (d - t * se, d + t * se);
    }

    /// <summary>Student's t for 95 % (two-sided) with <paramref name="df"/> degrees of freedom (Cornish–Fisher, within
    /// 1 % from 4 degrees of freedom up).</summary>
    public static double T975(double df)
    {
        const double z = 1.959964;
        df = Math.Max(1, df);
        double z3 = z * z * z, z5 = z3 * z * z, z7 = z5 * z * z;
        return z + (z3 + z) / (4 * df) + (5 * z5 + 16 * z3 + 3 * z) / (96 * df * df) + (3 * z7 + 19 * z5 + 17 * z3 - 15 * z) / (384 * df * df * df);
    }
}
