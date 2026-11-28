using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Pulso.Agent;

/// <summary>
/// Rules that keep an elevated agent from being a way into administrator for anything else on this PC:
///  1. As administrator it only runs from a folder ordinary users cannot write (Program Files), so nobody can swap
///     its exe, its DLLs or PresentMon for their own code.
///  2. As administrator it only writes inside %ProgramData%\Pulso, a folder it owns whose ACL lets only SYSTEM and
///     Administrators in, so no one can plant links there that redirect its writes onto system files.
///  3. It never writes to files ordinary users control, and it checks PresentMon's hash before every start.
/// Without administrator (development) it behaves like any user program and keeps its data in %LOCALAPPDATA%.
/// </summary>
public static class Security
{
    /// <summary>The named pipe the widget talks to the agent through (the widget's AgentPipe uses the same name).</summary>
    public const string PipeName = "Pulso.Agent";

    public static readonly bool Elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);

    /// <summary>Folder for the database and the log.</summary>
    public static readonly string DataFolder = Elevated
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Pulso")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulso");

    /// <summary>Per-user folder (games.txt, and the database of older versions). Only ever read when elevated.</summary>
    public static readonly string UserFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulso");

    /// <summary>True when the agent's own folder is under Program Files (writable by administrators only).</summary>
    public static bool InstallProtected
    {
        get
        {
            var dir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\') + "\\";
            var pf = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)).TrimEnd('\\') + "\\";
            if (!dir.StartsWith(pf, StringComparison.OrdinalIgnoreCase)) return false;
            // No junction anywhere between Program Files and the agent.
            for (var d = new DirectoryInfo(dir); d is not null && d.FullName.TrimEnd('\\').Length >= pf.TrimEnd('\\').Length; d = d.Parent)
                if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            return true;
        }
    }

    private static bool done;

    /// <summary>Creates the data folder. Elevated: owned by Administrators, SYSTEM + Administrators only, no inherited rights.</summary>
    public static void EnsureDataFolder()
    {
        if (done) return;
        done = true;
        if (!Elevated) { Directory.CreateDirectory(DataFolder); return; }

        var sec = new DirectorySecurity();
        sec.SetOwner(Admins);
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));

        var info = new DirectoryInfo(DataFolder);
        if (info.Exists)
        {
            // Anyone can create folders in ProgramData: a folder we did not make (or a link) is set aside, never used.
            var owner = info.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || owner is null || !(owner.Equals(Admins) || owner.Equals(SystemSid)))
            {
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) info.Delete(); // removes the link itself, not its target
                else info.MoveTo(DataFolder + ".no-confiable-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                info = new DirectoryInfo(DataFolder);
            }
        }
        if (!info.Exists) info.Create(sec); // created with its ACL in one step: no window where it is open
        info.SetAccessControl(sec);
        MigrateOldData();
    }

    /// <summary>Copies the database of earlier versions (kept in %LOCALAPPDATA%) once. Reading it is safe: the copy
    /// lands in a folder only administrators can read.</summary>
    private static void MigrateOldData()
    {
        var dst = Path.Combine(DataFolder, "pulso.db");
        var src = Path.Combine(UserFolder, "pulso.db");
        if (File.Exists(dst) || !File.Exists(src)) return;
        foreach (var p in new[] { UserFolder, src })
            if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)) return;
        foreach (var ext in new[] { "", "-wal", "-shm" })
            if (File.Exists(src + ext) && !File.GetAttributes(src + ext).HasFlag(FileAttributes.ReparsePoint))
                File.Copy(src + ext, dst + ext);
    }

    /// <summary>Reads a small user-owned text file without following links (used for games.txt).</summary>
    public static string[] ReadUserLines(string path, int maxBytes = 64 * 1024)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Attributes.HasFlag(FileAttributes.ReparsePoint) || fi.Length > maxBytes) return [];
            if (fi.Directory is { } d && d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
            return File.ReadAllLines(path);
        }
        catch { return []; }
    }

    /// <summary>SHA-256 of a file, upper-case hex.</summary>
    public static string Sha256(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }
}
