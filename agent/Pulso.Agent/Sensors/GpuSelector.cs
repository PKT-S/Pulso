using System.Globalization;
using System.Text.RegularExpressions;

namespace Pulso.Agent.Sensors;

public enum GpuVendor { Nvidia, Amd, Intel }

/// <summary>A graphics card as the sensors list it. <see cref="Identifier"/> is LibreHardwareMonitor's (/gpu-amd/0);
/// <see cref="VramMb"/> is null when nothing could say it (always so for Intel's integrated graphics).</summary>
public sealed record GpuCandidate(GpuVendor Vendor, string? Name, string? Identifier, double? VramMb);

/// <summary>
/// Which graphics card Pulso watches when there are several: the one the user asked for (Options.Gpu) or, without
/// that, the dedicated one with the most memory. Pure: it only looks at names, identifiers and sizes, so the same PC
/// always gives the same answer. What each card is doing at the moment does not count: it would change mid-game.
/// </summary>
public static partial class GpuSelector
{
    private const int MaxPreference = 256; // room for Intel's identifiers, which carry a whole device path
    private const string IntelIntegrated = "/gpu-intel-integrated/";

    // Dedicated Radeon cards some drivers name «… Graphics» too: RX 480, Pro WX 7100, RX Vega 56/64, Kaby Lake-G's Vega M.
    [GeneratedRegex(@"\brx \d{3,4}|\bpro [wv\d]|\bvega (m|56|64)\b")] private static partial Regex AmdDedicated();
    // The processor's Radeon: «Radeon Graphics», «780M Graphics», «RX Vega 10 Graphics», the bare 610M and 8060S, or the older HD 7660D and HD 8650G.
    [GeneratedRegex(@"\bgraphics$|\b(\d{3}m|\d{4}s|hd \d{4}[dg])$")] private static partial Regex AmdIntegrated();
    [GeneratedRegex(@"\((tm|r|c)\)|[™®©\p{C}\s]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Noise();
    [GeneratedRegex(@" {2,}")] private static partial Regex Spaces();
    [GeneratedRegex(@"\(([0-9]{1,5}),[0-9]+,[0-9]+\)\s*$", RegexOptions.CultureInvariant)] private static partial Regex Location();

    /// <summary>The position of the card to watch, or null without cards. In order: the user's text, dedicated over
    /// integrated, whole GB of memory, NVIDIA (NVML tells more about it), and the first one listed.</summary>
    public static int? Pick(IReadOnlyList<GpuCandidate> gpus, string? preference = null) =>
        Enumerable.Range(0, gpus.Count)
            .OrderByDescending(i => MatchTier(gpus[i], preference))
            .ThenBy(i => IsIntegrated(gpus[i]))
            .ThenByDescending(i => WholeGb(gpus[i].VramMb))
            .ThenByDescending(i => gpus[i].Vendor == GpuVendor.Nvidia)
            .Select(i => (int?)i)
            .FirstOrDefault();

    /// <summary>Whole GB: two 16 GB cards are equal even if one reports a few MB less.</summary>
    private static double WholeGb(double? mb) => mb is > 0 and < double.PositiveInfinity ? Math.Round(mb.Value / 1024) : 0;

    public static bool IsIntegrated(GpuCandidate gpu) => gpu.Vendor switch
    {
        // Not by name: Intel calls «Arc Graphics» both to cards and to the processor's; LibreHardwareMonitor asks the driver.
        GpuVendor.Intel => gpu.Identifier?.StartsWith(IntelIntegrated, StringComparison.OrdinalIgnoreCase) == true,
        GpuVendor.Amd => Normalize(gpu.Name) is var name && !AmdDedicated().IsMatch(name) && AmdIntegrated().IsMatch(name),
        _ => false,
    };

    /// <summary>How well a card fits the user's text: 3 its identifier, 2 the end of its name («RTX 4070», not the Ti),
    /// 1 any part of its name, 0 nothing (or no text).</summary>
    public static int MatchTier(GpuCandidate gpu, string? preference)
    {
        if (CleanPreference(preference) is not { } text) return 0;
        if (Normalize(gpu.Identifier) == text) return 3;
        var name = Normalize(gpu.Name);
        if (name == text || name.EndsWith(" " + text, StringComparison.Ordinal)) return 2;
        return name.Contains(text, StringComparison.Ordinal) ? 1 : 0;
    }

    /// <summary>A name to compare: no (TM), (R) or control characters, single spaces, lower case.</summary>
    public static string Normalize(string? text) =>
        text is null ? "" : Spaces().Replace(Noise().Replace(text, " "), " ").Trim().ToLowerInvariant();

    /// <summary>The user's text ready to compare and to write in the log, or null if nothing is left of it.</summary>
    public static string? CleanPreference(string? text)
    {
        var clean = Normalize(text);
        if (clean.Length > MaxPreference) clean = clean[..MaxPreference].TrimEnd();
        return clean.Length > 0 ? clean : null;
    }

    /// <summary>The PCI bus in the location Windows keeps of a device: «…;PCI bus %1, device %2, function %3;(38,0,0)».</summary>
    public static int? BusOf(string? locationInformation) =>
        locationInformation is not null && Location().Match(locationInformation) is { Success: true } m
            ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
}
