// Signs Pulso's releases, so installed copies update themselves in one click (agent/Pulso.Agent/Updates/Updater.cs)
// and nothing else can pass for an update: not someone in control of the GitHub account, nor of the downloads.
// The key lives only on this PC, encrypted with your password. Keep a copy of the file (and the password) somewhere
// else: if both are lost, every installed copy needs one update by hand to a version with a new key.
//
//   dotnet run scripts/release-sign.cs -- new-key            once: creates the key and writes its public half into
//                                                            agent/Pulso.Agent/Updates/ReleaseKey.cs (commit it)
//   dotnet run scripts/release-sign.cs -- sign v1.2.3        after the Release workflow has published v1.2.3: checks
//                                                            the ZIP is that tag of your repository, signs it and
//                                                            uploads Pulso-win-x64.zip.sig to the release
//   dotnet run scripts/release-sign.cs -- sign-file <zip> <tag>        signs a local ZIP (writes <zip>.sig), no network
//   dotnet run scripts/release-sign.cs -- verify <zip> <sig> <tag>     checks a signature with the key in ReleaseKey.cs
// Options: --key <file> (default %APPDATA%\Pulso-release\release-key.p8), --yes (sign without asking).
// The token for the upload comes from $env:GITHUB_TOKEN or Git Credential Manager (the login git push uses); it only
// goes to api.github.com and uploads.github.com and is never printed.
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

const string Repo = "PKT-S/Pulso";   // the same as Updater.Repo
const string Asset = "Pulso-win-x64.zip";
const string Header = "Pulso release signature v1";

var argv = args.ToList();
string Option(string name, string fallback) { var i = argv.IndexOf(name); if (i < 0 || i + 1 >= argv.Count) return fallback; var v = argv[i + 1]; argv.RemoveRange(i, 2); return v; }
bool Flag(string name) => argv.Remove(name);
var keyFile = Option("--key", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulso-release", "release-key.p8"));
var yes = Flag("--yes");
var replace = Flag("--replace");

try
{
    switch (argv.FirstOrDefault())
    {
        case "new-key": NewKey(); break;
        case "sign" when argv.Count == 2: await SignRelease(argv[1]); break;
        case "sign-file" when argv.Count == 3: SignFile(argv[1], argv[2]); break;
        case "verify" when argv.Count == 4: Verify(argv[1], argv[2], argv[3]); break;
        default:
            Console.WriteLine("Uso: dotnet run scripts/release-sign.cs -- new-key | sign vX.Y.Z | sign-file <zip> <tag> | verify <zip> <sig> <tag>");
            return 2;
    }
    return 0;
}
catch (Exception e) when (e is SignException or CryptographicException or HttpRequestException or IOException)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine(e is CryptographicException ? "No se pudo abrir la clave: ¿la contraseña es correcta?" : e.Message);
    Console.ResetColor();
    return 1;
}

// ---------------------------------------------------------------- the key

void NewKey()
{
    var source = ReleaseKeySource();
    if (File.Exists(keyFile)) throw new SignException($"Ya hay una clave en {keyFile}. No la sobrescribo: bórrala a mano si de verdad quieres otra.");
    if (CurrentPublicKey(source).Length > 0 && !replace)
        throw new SignException("ReleaseKey.cs ya tiene una clave. Con otra, las copias instaladas no aceptarían las siguientes versiones hasta actualizar a mano una vez. Si es lo que quieres, añade --replace.");
    var pass = Password("Contraseña para la clave (12 caracteres o más): ");
    if (pass.Length < 12) throw new SignException("La contraseña es demasiado corta.");
    if (Password("Repítela: ") != pass) throw new SignException("Las contraseñas no coinciden.");

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pem = key.ExportEncryptedPkcs8PrivateKeyPem(pass, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
    Directory.CreateDirectory(Path.GetDirectoryName(keyFile)!);
    File.WriteAllText(keyFile, pem);
    var pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    var text = File.ReadAllText(source);
    File.WriteAllText(source, Regex.Replace(text, "PublicKey = \"[^\"]*\";", $"PublicKey = \"{pub}\";"));
    Console.WriteLine($"Clave creada: {keyFile}");
    Console.WriteLine($"Clave pública escrita en {source}: haz commit de ese archivo.");
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine("Guarda una copia de ese archivo y de su contraseña fuera de este PC (un gestor de contraseñas, un USB).");
    Console.ResetColor();
}

ECDsa LoadKey()
{
    if (!File.Exists(keyFile)) throw new SignException($"No hay clave en {keyFile}: créala con «new-key» o indica otra con --key.");
    var key = ECDsa.Create();
    key.ImportFromEncryptedPem(File.ReadAllText(keyFile), Password("Contraseña de la clave: "));
    if (CurrentPublicKey(ReleaseKeySource()) is { Length: > 0 } pub && pub != Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()))
        throw new SignException("Esta clave no es la de ReleaseKey.cs: las copias instaladas no aceptarían su firma.");
    return key;
}

static byte[] Message(string tag, string hex) => Encoding.UTF8.GetBytes($"Pulso-win-x64.zip\n{tag}\n{hex}\n");

string SignatureText(ECDsa key, string tag, byte[] hash)
{
    var hex = Convert.ToHexStringLower(hash);
    var sig = key.SignData(Message(tag, hex), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    return $"{Header}\ntag={tag}\nsha256={hex}\nsignature={Convert.ToBase64String(sig)}\n";
}

// ---------------------------------------------------------------- signing

void SignFile(string zip, string tag)
{
    CheckTag(tag);
    var hash = SHA256.HashData(File.ReadAllBytes(zip));
    using var key = LoadKey();
    File.WriteAllText(zip + ".sig", SignatureText(key, tag, hash));
    Console.WriteLine($"Firmado: {zip}.sig");
}

async Task SignRelease(string tag)
{
    CheckTag(tag);
    // The tag of your own repository, on this PC: the ZIP must have been built from exactly that commit.
    var commit = Git($"rev-parse --verify --quiet refs/tags/{tag}^{{commit}}");
    if (commit.Length == 0) throw new SignException($"No existe la etiqueta {tag} en este repositorio: git fetch --tags");

    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Pulso-release-sign");
    var baseUrl = $"https://github.com/{Repo}/releases/download/{tag}/";
    Console.WriteLine($"Descargando {Asset} de la release {tag}…");
    var zip = await http.GetByteArrayAsync(baseUrl + Asset);
    var hash = SHA256.HashData(zip);
    var hex = Convert.ToHexStringLower(hash);
    var sums = await http.GetStringAsync(baseUrl + "SHA256SUMS.txt");
    if (!sums.Split('\n').Any(l => l.Trim() == $"{hex}  {Asset}")) throw new SignException("El ZIP no coincide con el SHA256SUMS.txt de la release.");

    using (var archive = new ZipArchive(new MemoryStream(zip)))
    {
        var entry = archive.GetEntry("Pulso/dist/release.txt") ?? throw new SignException("El ZIP no tiene Pulso/dist/release.txt.");
        using var r = new StreamReader(entry.Open());
        var lines = r.ReadToEnd().Split('\n').Select(l => l.Trim()).ToList();
        string? Field(string name) => lines.FirstOrDefault(l => l.StartsWith(name + "="))?[(name.Length + 1)..];
        if (Field("version") != tag) throw new SignException($"El ZIP dice ser la {Field("version")}, no la {tag}.");
        if (Field("commit") != commit) throw new SignException($"El ZIP se compiló del commit {Field("commit")}, pero tu etiqueta {tag} apunta a {commit}. No lo firmo.");
    }

    var token = Token();
    var api = $"https://api.github.com/repos/{Repo}";
    using var gh = new HttpClient();
    gh.DefaultRequestHeaders.UserAgent.ParseAdd("Pulso-release-sign");
    gh.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    gh.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    gh.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    using var release = JsonDocument.Parse(await gh.GetStringAsync($"{api}/releases/tags/{tag}"));
    var id = release.RootElement.GetProperty("id").GetInt64();
    if (release.RootElement.GetProperty("assets").EnumerateArray().Any(a => a.GetProperty("name").GetString() == Asset + ".sig"))
        throw new SignException($"La release {tag} ya está firmada.");

    Console.WriteLine($"{Asset} de {tag}: SHA-256 {hex}, compilado del commit {commit[..12]} (el de tu etiqueta).");
    if (!yes)
    {
        Console.Write("¿Firmarla? Desde ese momento las copias instaladas podrán actualizarse a ella. [s/N] ");
        if (!(Console.ReadLine() ?? "").Trim().StartsWith("s", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("No se ha firmado nada."); return; }
    }
    string text;
    using (var key = LoadKey()) text = SignatureText(key, tag, hash);

    var content = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
    content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
    using var up = await gh.PostAsync($"https://uploads.github.com/repos/{Repo}/releases/{id}/assets?name={Asset}.sig", content);
    if (!up.IsSuccessStatusCode) throw new SignException($"GitHub no aceptó la firma ({(int)up.StatusCode}).");
    Console.WriteLine($"Firmada: {Asset}.sig subido a la release {tag}.");
}

void Verify(string zip, string sigFile, string tag)
{
    var pub = CurrentPublicKey(ReleaseKeySource());
    if (pub.Length == 0) throw new SignException("ReleaseKey.cs aún no tiene clave.");
    var hash = SHA256.HashData(File.ReadAllBytes(zip));
    var lines = File.ReadAllText(sigFile).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
    var hex = Convert.ToHexStringLower(hash);
    var ok = lines.Length == 4 && lines[0] == Header && lines[1] == $"tag={tag}" && lines[2] == $"sha256={hex}" && lines[3].StartsWith("signature=");
    if (ok)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pub), out _);
        ok = key.VerifyData(Message(tag, hex), Convert.FromBase64String(lines[3][10..]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
    Console.WriteLine(ok ? "Firma válida." : "Firma NO válida.");
    if (!ok) throw new SignException("La firma no corresponde a ese ZIP, esa versión o esa clave.");
}

// ---------------------------------------------------------------- helpers

static void CheckTag(string tag)
{
    if (!Regex.IsMatch(tag, @"^v\d{1,4}\.\d{1,4}\.\d{1,4}$")) throw new SignException($"Solo se firman versiones normales vX.Y.Z: {tag}");
}

static string ReleaseKeySource()
{
    for (var d = new DirectoryInfo(Environment.CurrentDirectory); d is not null; d = d.Parent)
    {
        var f = Path.Combine(d.FullName, "agent", "Pulso.Agent", "Updates", "ReleaseKey.cs");
        if (File.Exists(f)) return f;
    }
    throw new SignException("Ejecútalo desde el repositorio de Pulso (no encuentro agent/Pulso.Agent/Updates/ReleaseKey.cs).");
}

static string CurrentPublicKey(string source) => Regex.Match(File.ReadAllText(source), "PublicKey = \"([^\"]*)\";").Groups[1].Value;

static string Password(string prompt)
{
    Console.Write(prompt);
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
    var sb = new StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(intercept: true);
        if (k.Key == ConsoleKey.Enter) break;
        if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
        if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
    }
    Console.WriteLine();
    return sb.ToString();
}

static string Git(string arguments)
{
    var psi = new ProcessStartInfo("git", arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    using var p = Process.Start(psi)!;
    var output = p.StandardOutput.ReadToEnd().Trim();
    p.WaitForExit();
    return p.ExitCode == 0 ? output : "";
}

static string Token()
{
    if (Environment.GetEnvironmentVariable("GITHUB_TOKEN") is { Length: > 0 } t) return t;
    var psi = new ProcessStartInfo("git", "credential fill") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    using var p = Process.Start(psi)!;
    p.StandardInput.Write("protocol=https\nhost=github.com\n\n");
    p.StandardInput.Close();
    var line = p.StandardOutput.ReadToEnd().Split('\n').FirstOrDefault(l => l.StartsWith("password="));
    p.WaitForExit();
    return line?[9..].Trim() ?? throw new SignException("No hay credenciales de GitHub: inicia sesión con git push o define $env:GITHUB_TOKEN.");
}

sealed class SignException(string message) : Exception(message);
