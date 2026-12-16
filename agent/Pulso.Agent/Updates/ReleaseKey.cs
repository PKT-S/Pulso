namespace Pulso.Agent.Updates;

/// <summary>
/// The public half of the key releases are signed with (ECDSA P-256, base64 SubjectPublicKeyInfo). Written by
/// «dotnet run scripts/release-sign.cs -- new-key»; the private half stays on the maintainer's PC, encrypted with a
/// password. Empty: no update is ever installed by the agent (the widget offers the download page instead).
/// Changing it means every installed copy refuses the next release until it is installed by hand once.
/// </summary>
public static class ReleaseKey
{
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEg+PCRxJBD1j798P046tuwxMPcbJ/QEFOFHuHtXORsxbEXbz2WqGW56zTnNlyaI7MEyMAkrP+Gf+J3Kn8VeiWgg==";
}
