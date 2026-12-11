using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace UniFiles;

// The helper is a temporary copy of the currently trusted executable, not a downloaded script.
// It operates only on the installation containing its own staging directory.
internal static class UpdateInstaller
{
    private const string StagePrefix = ".unifiles-update-";
    private const string Marker = "unifiles-stage.marker";
    private const string Completed = "unifiles-stage.completed";
    private const string Ready = "unifiles-stage.ready";
    private static readonly Regex StagePattern = new(@"\A\.unifiles-update-[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
    private static string Executable => Environment.ProcessPath ?? throw new InvalidOperationException("Executável não localizado.");

    internal static void RequireLocal(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(full))
            throw new IOException("Extraia o UniFiles para uma pasta local antes de atualizar.");
        var root = Path.GetPathRoot(full)!;
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Atualização disponível apenas em armazenamento local.");
        string? part = full;
        while (part != null)
        {
            if ((File.Exists(part) || Directory.Exists(part)) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A atualização não aceita atalhos de sistema de arquivos ou pastas redirecionadas.");
            part = Path.GetDirectoryName(part);
        }
    }

    internal static string CreateStage()
    {
        var path = Executable;
        if (!Path.GetFileName(path).Equals("UniFiles.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Execute o UniFiles.exe original de uma pasta local extraída.");
        RequireLocal(path);
        var stage = Path.Combine(Path.GetDirectoryName(path)!, StagePrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, Marker), "UniFiles update staging v1");
        return stage;
    }

    internal static void StartHelper(string stage)
    {
        var helper = Path.Combine(stage, "UniFiles.exe");
        File.Copy(Executable, helper, false);
        using var current = Process.GetCurrentProcess();
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, WorkingDirectory = stage };
        start.ArgumentList.Add("--apply-update");
        start.ArgumentList.Add(current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var child = Process.Start(start) ?? throw new IOException("Não foi possível iniciar a atualização.");
    }

    internal static void Apply(int parentId, long startTicks)
    {
        var stage = Path.GetDirectoryName(Executable)!;
        if (!StagePattern.IsMatch(Path.GetFileName(stage)) || !File.Exists(Path.Combine(stage, Marker)))
            throw new IOException("Área de atualização inválida.");
        RequireLocal(stage);
        var root = Path.GetDirectoryName(stage)!;
        var target = Path.Combine(root, "UniFiles.exe");
        RequireLocal(target);
        var mutexName = "Local\\UniFilesUpdate-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        using var mutex = new Mutex(false, mutexName);
        bool acquired;
        try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("Outra atualização está em andamento.");
        try
        {
            try
            {
                using var parent = Process.GetProcessById(parentId);
                if (parent.StartTime.ToUniversalTime().Ticks == startTicks && !parent.WaitForExit(30000))
                    throw new IOException("Feche o UniFiles para concluir a atualização.");
            }
            catch (ArgumentException) { /* Parent already exited. */ }

            // The currently installed application must still be the same trusted binary.
            using (var installed = File.OpenRead(target))
            using (var helper = File.OpenRead(Executable))
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(installed), SHA256.HashData(helper)))
                    throw new IOException("A versão instalada mudou durante a atualização.");

            var manifestPath = Path.Combine(stage, UpdateClient.ManifestName);
            var signaturePath = Path.Combine(stage, UpdateClient.SignatureName);
            RequireLocal(manifestPath); RequireLocal(signaturePath);
            if (new FileInfo(manifestPath).Length > UpdateManifest.MaxManifest || new FileInfo(signaturePath).Length != 384)
                throw new InvalidDataException("Manifesto inválido.");
            var manifest = UpdateManifest.Verify(File.ReadAllBytes(manifestPath), File.ReadAllBytes(signaturePath), UpdateManifest.PublicKey());
            if (!manifest.IsNewerThan(UpdateManifest.CurrentVersion)) throw new InvalidDataException("Atualização antiga ou repetida.");
            var package = Path.Combine(stage, UpdateManifest.Asset);
            RequireLocal(package);
            var payload = Path.Combine(stage, "payload");
            var backup = Path.Combine(stage, "backup");
            if (Directory.Exists(payload) || Directory.Exists(backup)) throw new IOException("Área de atualização já utilizada.");
            Directory.CreateDirectory(payload);
            Directory.CreateDirectory(backup);
            IReadOnlyList<string> names;
            using (var zip = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                manifest.VerifyPackage(zip);
                names = UpdateManifest.ExtractPackage(zip, payload);
            }
            var candidate = Path.Combine(payload, "UniFiles.exe");
            if (FileVersionInfo.GetVersionInfo(candidate).ProductVersion != manifest.Version.ToString())
                throw new InvalidDataException("Versão do executável difere da atualização assinada.");
            Probe(candidate, "--build-info", s => Version.TryParse(s, out var runtime) && runtime >= new Version(10, 0, 16));
            var keyId = Convert.ToHexString(SHA256.HashData(UpdateManifest.PublicKey()));
            Probe(candidate, "--update-key-id", s => s.Equals(keyId, StringComparison.OrdinalIgnoreCase));

            ReplaceFiles(root, payload, backup, names, () =>
            {
                Probe(target, "--build-info", s => Version.TryParse(s, out var runtime) && runtime >= new Version(10, 0, 16));
                var launch = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = root };
                launch.ArgumentList.Add("--update-complete");
                launch.ArgumentList.Add(Path.GetFileName(stage));
                using var process = Process.Start(launch) ?? throw new IOException("Não foi possível abrir a atualização.");
                var clock = Stopwatch.StartNew();
                while (!File.Exists(Path.Combine(stage, Ready)))
                {
                    if (process.HasExited || clock.Elapsed > TimeSpan.FromSeconds(25))
                    {
                        if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
                        throw new IOException("O aplicativo atualizado falhou ao iniciar.");
                    }
                    Thread.Sleep(100);
                }
            });
            // A cleanup marker is not part of the commit: a failure here retains the backups.
            try { File.WriteAllText(Path.Combine(stage, Completed), "ok"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void Probe(string exe, string argument, Func<string, bool> accept)
    {
        var start = new ProcessStartInfo(exe, argument) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível testar o executável atualizado.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000)) { process.Kill(); throw new IOException("Tempo de validação do executável excedido."); }
        if (!Task.WaitAll([output, error], 5000) || process.ExitCode != 0 || !accept(output.Result.Trim()))
            throw new IOException("O executável atualizado falhou na validação.");
    }

    // The executable is committed last. Existing files are backed up on the same volume.
    // Rollback is attempted for every applied file in reverse order. Backups are retained if rollback fails.
    internal static void ReplaceFiles(string root, string payload, string backup, IReadOnlyList<string> names, Action validate)
    {
        var changes = new List<(string Target, string Backup, bool Existed)>();
        try
        {
            foreach (var name in names.OrderBy(n => n == "UniFiles.exe" ? 1 : 0))
            {
                var relative = name.Replace('/', Path.DirectorySeparatorChar);
                var destination = Path.Combine(root, relative);
                var incoming = Path.Combine(payload, relative);
                var saved = Path.Combine(backup, relative);
                RequireLocal(destination); RequireLocal(incoming); RequireLocal(saved);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                var exists = File.Exists(destination);
                if (exists) File.Replace(incoming, destination, saved);
                else File.Move(incoming, destination);
                changes.Add((destination, saved, exists));
            }
            validate();
        }
        catch
        {
            var failed = false;
            foreach (var change in changes.AsEnumerable().Reverse())
            {
                try
                {
                    if (change.Existed) File.Replace(change.Backup, change.Target, null);
                    else File.Delete(change.Target);
                }
                catch { failed = true; }
            }
            if (failed) throw new IOException("Falha ao restaurar algum arquivo. Não exclua a pasta de atualização; solicite auxílio da TI.");
            throw;
        }
    }

    internal static async Task CleanupCompleted(string name)
    {
        if (!StagePattern.IsMatch(name)) return;
        var stage = Path.Combine(Path.GetDirectoryName(Executable)!, name);
        if (!Directory.Exists(stage) || !File.Exists(Path.Combine(stage, Marker))) return;
        RequireLocal(stage);
        File.WriteAllText(Path.Combine(stage, Ready), "ready");
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(1000).ConfigureAwait(false);
            if (!Directory.Exists(stage)) return;
            if (File.Exists(Path.Combine(stage, Completed)))
            {
                try { DeleteStage(stage); return; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static void DeleteStage(string stage)
    {
        if (!StagePattern.IsMatch(Path.GetFileName(stage)) || !File.Exists(Path.Combine(stage, Marker))) return;
        RequireLocal(stage);
        // Check the helper first: if still running, leave marker and backups untouched for retry.
        DeleteKnown(Path.Combine(stage, "UniFiles.exe"));
        foreach (var child in new[] { "payload", "backup" })
        {
            var directory = Path.Combine(stage, child);
            if (!Directory.Exists(directory)) continue;
            RequireLocal(directory);
            foreach (var name in new[] { "UniFiles.exe", "LEIA-ME.txt" }) DeleteKnown(Path.Combine(directory, name));
            var licenses = Path.Combine(directory, "licenses");
            if (Directory.Exists(licenses))
            {
                RequireLocal(licenses);
                foreach (var file in Directory.EnumerateFiles(licenses))
                    if (Regex.IsMatch(Path.GetFileName(file), @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,149}\.(txt|rtf|md)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) DeleteKnown(file);
                if (!Directory.EnumerateFileSystemEntries(licenses).Any()) Directory.Delete(licenses);
            }
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        foreach (var name in new[] { UpdateClient.ManifestName, UpdateClient.SignatureName, UpdateManifest.Asset, Ready }) DeleteKnown(Path.Combine(stage, name));
        // Retain unrecognized files, rather than recursively deleting user content.
        if (Directory.EnumerateFileSystemEntries(stage).All(p => Path.GetFileName(p) is Marker or Completed))
        {
            DeleteKnown(Path.Combine(stage, Completed));
            DeleteKnown(Path.Combine(stage, Marker));
            Directory.Delete(stage);
        }
    }

    private static void DeleteKnown(string file)
    {
        RequireLocal(file);
        File.Delete(file);
    }
}
