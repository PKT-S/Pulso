namespace Pulso.Agent.Sessions;

/// <summary>
/// The clips you saved while playing (NVIDIA's Instant Replay and recordings, or any .mp4 in your Videos folder): those
/// finished during a session, with when they end and how long they are, so the replay shows what each one caught. Only
/// file names, times and the MP4 header's duration are read; the videos themselves are never opened beyond that header.
/// </summary>
public static class Clips
{
    public sealed record Clip(double End, double? Seconds, string Name, string Path);

    public static List<Clip> During(DateTimeOffset start, DateTimeOffset end)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return [];
        var list = new List<Clip>();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        foreach (var f in new DirectoryInfo(root).EnumerateFiles("*.mp4", opts))
        {
            var written = new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero);
            if (written < start || written > end.AddMinutes(2)) continue;
            list.Add(new Clip(Math.Round((written - start).TotalSeconds, 1), Duration(f), f.Name, f.FullName));
            if (list.Count >= 50) break;
        }
        return [.. list.OrderBy(c => c.End)];
    }

    /// <summary>The movie's length from its 'mvhd' box (inside 'moov'), reading box headers only; null if not found.</summary>
    internal static double? Duration(FileInfo f)
    {
        try
        {
            using var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new BinaryReader(s);
            return FindMvhd(s, r, 0, s.Length, 0);
        }
        catch { return null; }
    }

    private static double? FindMvhd(Stream s, BinaryReader r, long from, long to, int depth)
    {
        var pos = from;
        for (var i = 0; i < 64 && pos + 8 <= to; i++)
        {
            s.Position = pos;
            long size = BE32(r);
            var type = System.Text.Encoding.ASCII.GetString(r.ReadBytes(4));
            var header = 8L;
            if (size == 1) { size = (long)BE64(r); header = 16; }
            else if (size == 0) size = to - pos;
            if (size < header || pos + size > to) return null;
            if (type == "moov" && depth == 0) return FindMvhd(s, r, pos + header, pos + size, 1);
            if (type == "mvhd" && depth == 1)
            {
                var version = r.ReadByte();
                s.Position += 3; // flags
                if (version == 1) { s.Position += 16; var scale = BE32(r); var dur = BE64(r); return scale > 0 ? Math.Round((double)dur / scale, 1) : null; }
                else { s.Position += 8; var scale = BE32(r); var dur = BE32(r); return scale > 0 ? Math.Round((double)dur / scale, 1) : null; }
            }
            pos += size;
        }
        return null;
    }

    private static uint BE32(BinaryReader r) { var b = r.ReadBytes(4); return b.Length < 4 ? 0 : (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
    private static ulong BE64(BinaryReader r) => (ulong)BE32(r) << 32 | BE32(r);
}
