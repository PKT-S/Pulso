namespace Pulso.Agent.Sessions;

/// <summary>Your note on a session, as it is kept: one line of plain text, at most 200 characters, or null.</summary>
public static class SessionNote
{
    public const int Max = 200;

    public static string? Clean(string? text)
    {
        if (text is null) return null;
        var one = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        while (one.Contains("  ")) one = one.Replace("  ", " ");
        if (one.Length > Max) one = one[..Max].TrimEnd();
        return one.Length == 0 ? null : one;
    }
}
