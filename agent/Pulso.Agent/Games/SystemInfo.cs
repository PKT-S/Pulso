using System.Diagnostics;
using Microsoft.Win32;

namespace Pulso.Agent.Games;

/// <summary>What a session is recorded with for the before/after markers: the game's own version and Windows' build.</summary>
public static class SystemInfo
{
    /// <summary>The exe's file version (what the game's updates change), or null.</summary>
    public static string? GameVersion(string? exePath)
    {
        if (exePath is null) return null;
        try
        {
            var v = FileVersionInfo.GetVersionInfo(exePath);
            var s = (v.FileVersion ?? v.ProductVersion)?.Trim();
            return string.IsNullOrEmpty(s) || s.Length > 64 ? null : s;
        }
        catch { return null; }
    }

    /// <summary>Windows' build and its update revision, e.g. 26100.9974 (changes with every monthly update).</summary>
    public static string? WindowsBuild()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        if (k?.GetValue("CurrentBuildNumber") is not string build) return null;
        return k.GetValue("UBR") is int ubr ? $"{build}.{ubr}" : build;
    }
}
