using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UniFiles;

internal static class UpdateRegression
{
    internal static void Run(string temp)
    {
        using var rsa = RSA.Create(3072);
        var key = Encoding.UTF8.GetBytes(rsa.ToXmlString(false));
        var folder = Path.Combine(temp, "update-regression");
        Directory.CreateDirectory(folder);
        using var package = Zip([("UniFiles.exe", "synthetic binary"), ("LEIA-ME.txt", "manual"), ("licenses/MIT.txt", "license")]);
        var hash = Convert.ToHexString(SHA256.HashData(package.ToArray()));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, repository = UpdateManifest.Repository,
            asset = UpdateManifest.Asset, version = "0.6.1", length = package.Length, sha256 = hash });
        byte[] Sign(byte[] data) => rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var signature = Sign(bytes);
        var release = UpdateManifest.Verify(bytes, signature, key);
        release.VerifyPackage(package);
        Check(release.IsNewerThan(new Version(0, 6, 0)) && !release.IsNewerThan(new Version(0, 6, 1)) &&
            !release.IsNewerThan(new Version(0, 7, 0)), "update: signature valid; same version and downgrade refused");
        Reject(() => UpdateManifest.Verify([.. bytes, 32], signature, key), "update: altered manifest refused");
        using var another = RSA.Create(3072);
        Reject(() => UpdateManifest.Verify(bytes, signature, Encoding.UTF8.GetBytes(another.ToXmlString(false))), "update: untrusted signing key refused");
        var otherRepo = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(UpdateManifest.Repository, "other/repo"));
        Reject(() => UpdateManifest.Verify(otherRepo, Sign(otherRepo), key), "update: signed manifest from wrong repository refused");
        var badVersion = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("0.6.1", "0.6.1-beta"));
        Reject(() => UpdateManifest.Verify(badVersion, Sign(badVersion), key), "update: prerelease version refused");
        using var tampered = new MemoryStream(package.ToArray());
        tampered.WriteByte(99);
        Reject(() => release.VerifyPackage(tampered), "update: altered ZIP refused");
        Check(UpdateClient.Allowed(new Uri("https://github.com/arturcarletto/UniFiles/releases/latest/download/UniFiles-update.json")) &&
            UpdateClient.Allowed(new Uri("https://release-assets.githubusercontent.com/asset")) &&
            !UpdateClient.Allowed(new Uri("https://github.com.example.com/a")) &&
            !UpdateClient.Allowed(new Uri("http://github.com/a")) &&
            !UpdateClient.Allowed(new Uri("https://github.com:444/a")) &&
            !UpdateClient.Allowed(new Uri("https://user@github.com/a")), "update: HTTPS redirect allowlist enforced");
        using var traversal = Zip([("UniFiles.exe", "test"), ("LEIA-ME.txt", "manual"), ("licenses/../evil.exe", "bad")]);
        Reject(() => UpdateManifest.ExtractPackage(traversal, Path.Combine(folder, "invalid")), "update: ZIP traversal refused before extraction");
        using var duplicate = Zip([("UniFiles.exe", "test"), ("LEIA-ME.txt", "manual"), ("licenses/MIT.txt", "license"), ("licenses/mit.txt", "duplicate")]);
        Reject(() => UpdateManifest.ExtractPackage(duplicate, Path.Combine(folder, "duplicate")), "update: case-insensitive duplicate entries refused");
        using var unwanted = Zip([("UniFiles.exe", "test"), ("LEIA-ME.txt", "manual"), ("licenses/MIT.txt", "license"), ("other.exe", "bad")]);
        Reject(() => UpdateManifest.ExtractPackage(unwanted, Path.Combine(folder, "extra")), "update: unexpected executables refused");
        var root = Path.Combine(folder, "installed");
        var payload = Path.Combine(folder, "payload");
        var backup = Path.Combine(folder, "backup");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "UniFiles.exe"), "old");
        File.WriteAllText(Path.Combine(root, "LEIA-ME.txt"), "old manual");
        File.WriteAllText(Path.Combine(root, "document.pdf"), "untouched");
        package.Position = 0;
        var names = UpdateManifest.ExtractPackage(package, payload);
        Reject(() => UpdateInstaller.ReplaceFiles(root, payload, backup, names, () => throw new IOException("simulated startup failure")), "update: failed validation aborts transaction");
        Check(File.ReadAllText(Path.Combine(root, "UniFiles.exe")) == "old" && File.ReadAllText(Path.Combine(root, "LEIA-ME.txt")) == "old manual" &&
            !File.Exists(Path.Combine(root, "licenses", "MIT.txt")) && File.ReadAllText(Path.Combine(root, "document.pdf")) == "untouched", "update: rollback restores old binary and manual, removes new license, preserves unrelated PDF");
        package.Position = 0;
        names = UpdateManifest.ExtractPackage(package, payload);
        UpdateInstaller.ReplaceFiles(root, payload, backup, names, () => { });
        Check(File.ReadAllText(Path.Combine(root, "UniFiles.exe")) == "synthetic binary" && File.ReadAllText(Path.Combine(root, "licenses", "MIT.txt")) == "license" &&
            File.ReadAllText(Path.Combine(backup, "UniFiles.exe")) == "old" && File.ReadAllText(Path.Combine(root, "document.pdf")) == "untouched", "update: replacement retains recovery backup and unrelated files");
    }

    private static MemoryStream Zip((string Name, string Content)[] entries)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var item in entries)
            {
                using var output = new StreamWriter(zip.CreateEntry(item.Name).Open(), new UTF8Encoding(false));
                output.Write(item.Content);
            }
        memory.Position = 0;
        return memory;
    }
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }
    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or CryptographicException or JsonException or ArgumentException or InvalidOperationException) { Console.WriteLine("PASS " + label); return; }
        throw new InvalidOperationException(label);
    }
}
