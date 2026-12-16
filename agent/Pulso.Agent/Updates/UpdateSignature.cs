using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pulso.Agent.Updates;

/// <summary>
/// The signature of a release, Pulso-win-x64.zip.sig, made on the maintainer's PC by scripts/release-sign.cs with a
/// key that never leaves it. ECDSA P-256 over <see cref="Message"/>: the ZIP's SHA-256 together with its version, so
/// the signature of one release cannot be passed off as another's (an older one offered as new).
/// The file:
///   Pulso release signature v1
///   tag=v1.2.0
///   sha256=(64 hex)
///   signature=(base64, r||s)
/// </summary>
public static partial class UpdateSignature
{
    public const string Header = "Pulso release signature v1";
    public const int MaxBytes = 4096;

    [GeneratedRegex(@"^v\d{1,4}\.\d{1,4}\.\d{1,4}$")] public static partial Regex StableTag();
    [GeneratedRegex(@"^v(\d{1,4})\.(\d{1,4})\.(\d{1,4})([-.][0-9A-Za-z.-]{1,40})?$")] private static partial Regex AnyTag();

    /// <summary>What is signed. scripts/release-sign.cs builds the same bytes.</summary>
    public static byte[] Message(string tag, string sha256Hex) => Encoding.UTF8.GetBytes($"Pulso-win-x64.zip\n{tag}\n{sha256Hex}\n");

    /// <summary>True only if <paramref name="sigFile"/> is a signature, by <paramref name="publicKey"/> (base64
    /// SubjectPublicKeyInfo), of exactly this version and this ZIP. The tag and the hash compared are the ones the
    /// agent asked for and computed itself, never the ones written in the file.</summary>
    public static bool Verify(string tag, byte[] zipSha256, string sigFile, string publicKey)
    {
        if (publicKey.Length == 0 || sigFile.Length > MaxBytes || zipSha256.Length != 32) return false;
        var lines = sigFile.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        if (lines.Length != 4 || lines[0] != Header) return false;
        string? Field(string line, string name) => line.StartsWith(name + "=", StringComparison.Ordinal) ? line[(name.Length + 1)..] : null;
        var hex = Convert.ToHexStringLower(zipSha256);
        if (Field(lines[1], "tag") != tag || Field(lines[2], "sha256") != hex || Field(lines[3], "signature") is not { } b64) return false;
        try
        {
            var signature = Convert.FromBase64String(b64);
            if (signature.Length != 64) return false;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (key.KeySize != 256) return false;
            return key.VerifyData(Message(tag, hex), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
    }

    /// <summary>v1.2.0 → (1.2.0, false); v1.2.0-beta → (1.2.0, true); anything else null.</summary>
    public static (Version Version, bool Pre)? Parse(string tag)
    {
        var m = AnyTag().Match(tag);
        if (!m.Success) return null;
        return (new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)), m.Groups[4].Success);
    }

    /// <summary>A stable <paramref name="latest"/> newer than <paramref name="installed"/> (or the final of the
    /// pre-release installed): the only updates offered. Never a step back.</summary>
    public static bool IsNewer(string latest, string installed)
    {
        if (!StableTag().IsMatch(latest) || Parse(latest) is not { } l || Parse(installed) is not { } i) return false;
        var cmp = l.Version.CompareTo(i.Version);
        return cmp > 0 || (cmp == 0 && i.Pre);
    }
}
