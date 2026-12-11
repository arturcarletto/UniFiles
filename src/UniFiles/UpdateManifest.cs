using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UniFiles;

// Only release assets enter this component. It has no document or queue inputs.
internal sealed record UpdateManifest(Version Version, long Length, string Sha256)
{
    internal const string Repository = "arturcarletto/UniFiles";
    internal const string Asset = "UniFiles-Windows.zip";
    internal const long MaxPackage = 256L * 1024 * 1024;
    internal const int MaxManifest = 8192;
    internal static Version CurrentVersion => new(typeof(Program).Assembly.GetName().Version!.ToString(3));

    internal static byte[] PublicKey()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("UniFiles.UpdatePublicKey.xml");
        if (stream is null) throw new InvalidOperationException("Esta distribuição não possui uma chave de atualização configurada.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    internal static UpdateManifest Verify(byte[] bytes, byte[] signature, byte[] publicKey)
    {
        if (bytes.Length is 0 or > MaxManifest || signature.Length != 384)
            throw new InvalidDataException("Manifesto ou assinatura com tamanho inválido.");
        using var rsa = RSA.Create();
        rsa.FromXmlString(System.Text.Encoding.UTF8.GetString(publicKey).TrimStart('\uFEFF'));
        if (rsa.KeySize != 3072 || !rsa.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException("A assinatura da atualização não é confiável.");
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 6 ||
            root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != 6 ||
            root.GetProperty("schema").GetInt32() != 1 ||
            root.GetProperty("repository").GetString() != Repository || root.GetProperty("asset").GetString() != Asset)
            throw new InvalidDataException("Manifesto incompatível com UniFiles.");
        var text = root.GetProperty("version").GetString();
        if (text is null || !Regex.IsMatch(text, @"\A(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\z") ||
            !System.Version.TryParse(text, out var version)) throw new InvalidDataException("Versão inválida.");
        var length = root.GetProperty("length").GetInt64();
        var hash = root.GetProperty("sha256").GetString();
        if (length <= 0 || length > MaxPackage || hash is null || !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("Tamanho ou hash do pacote inválido.");
        return new(version, length, hash);
    }

    internal bool IsNewerThan(Version current) => Version > current;

    internal void VerifyPackage(Stream stream)
    {
        stream.Position = 0;
        if (stream.Length != Length || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), Convert.FromHexString(Sha256)))
            throw new InvalidDataException("O pacote não corresponde ao manifesto assinado.");
        stream.Position = 0;
    }

    // No general-purpose extraction: only the exact portable package layout is accepted.
    internal static IReadOnlyList<string> ExtractPackage(Stream stream, string destination)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is < 3 or > 128) throw new InvalidDataException("Pacote incompatível.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            bool license = Regex.IsMatch(name, @"\Alicenses/[A-Za-z0-9][A-Za-z0-9._-]{0,149}\.(txt|rtf|md)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if ((name != "UniFiles.exe" && name != "LEIA-ME.txt" && !license) || !names.Add(name) ||
                (entry.ExternalAttributes & 0x400) != 0 || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 ||
                name.Split('/').Any(p => p.EndsWith('.') || Regex.IsMatch(p.Split('.')[0], @"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase)))
                throw new InvalidDataException("Entrada não permitida no pacote.");
            var max = name == "UniFiles.exe" ? MaxPackage : 4L * 1024 * 1024;
            if (entry.Length <= 0 || entry.Length > max || (total += entry.Length) > MaxPackage + 16L * 1024 * 1024)
                throw new InvalidDataException("Pacote excede os limites de extração.");
        }
        if (!names.Contains("UniFiles.exe") || !names.Contains("LEIA-ME.txt") || !names.Any(n => n.StartsWith("licenses/", StringComparison.Ordinal)))
            throw new InvalidDataException("Pacote incompleto.");
        foreach (var entry in zip.Entries)
        {
            var path = Path.Combine(destination, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[65536];
            long count = 0;
            int n;
            while ((n = input.Read(buffer)) != 0)
            {
                if ((count += n) > entry.Length) throw new InvalidDataException("Entrada excede tamanho declarado.");
                output.Write(buffer, 0, n);
            }
            if (count != entry.Length) throw new InvalidDataException("Entrada incompleta.");
        }
        return names.ToArray();
    }
}
