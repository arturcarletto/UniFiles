using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace UniFiles;

internal enum ReductionStatus
{
    Saved, AlreadyWithinTarget, TargetUnavailable, NoGain, Signed, Xfa, Protected, Invalid,
    Unverified, Limit, Destination, OriginalChanged, Cancelled, SavedWithinMaximum, ActiveContent, AlreadyWithinMaximum,
}

internal enum PdfKind { Standard, AcroForm, EmptySignature, Signed, Xfa, Protected }
internal enum ImageQuality { Lossless, High, Balanced, Compact }

internal record ReductionOptions(long? Target, ImageQuality Quality, bool Sed = false, bool AllowVisualCopy = false)
{
    internal bool SignedCopy { get; init; }
    internal const long SedTarget = 9_500_000;
    internal const long SedMaximum = 10_000_000;
    internal const long MaxInput = 128 * 1024 * 1024;
    internal const int MaxBatch = 100;
    internal long? Maximum => Sed ? SedMaximum : Target;
}

internal record Reduction(ReductionStatus Status, PdfKind Kind = PdfKind.Standard, long Original = 0,
    long? Candidate = null, string? Output = null, bool VisualCopy = false)
{
    internal bool CanOfferVisual { get; init; }
    internal int Pages { get; init; }
    internal int Sections { get; init; }
    internal long? TargetBytes { get; init; }
    internal long? MaximumBytes { get; init; }
    internal ReductionAttempt[] Attempts { get; init; } = [];
    internal long? SmallestVerified => Attempts.Where(x => x.Cause is ReductionCause.Accepted or
        ReductionCause.AboveMaximum or ReductionCause.RetainedWithinMaximum or ReductionCause.NotSmaller)
        .Select(x => x.Bytes).Min();
    public bool Saved => Status is ReductionStatus.Saved or ReductionStatus.SavedWithinMaximum;
    public long? Final => Original == 0 ? null : Saved ? Candidate : Original;
    public double? Percent => Final is long size ? 100d * (Original - size) / Original : null;
}

internal static class PdfReduction
{
    internal const string UnsignedCopySuffix = " - COPIA NAO ASSINADA.pdf";

    public static Reduction Run(string source, string output, bool highQuality) =>
        RunAsync(source, output, new(null, highQuality ? ImageQuality.High : ImageQuality.Balanced)).GetAwaiter().GetResult();

    internal static async Task RunBatchAsync(IReadOnlyList<string> sources, string folder, ReductionOptions options,
        Action<int, Reduction> report, CancellationToken token, Func<int, bool>? signedConsent = null, Action<int, ReductionProgress>? progress = null)
    {
        if (sources.Count is < 1 or > ReductionOptions.MaxBatch)
            throw new ArgumentOutOfRangeException(nameof(sources));
        bool localDestination = true;
        try { folder = LocalPath(folder, false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            localDestination = false;
        }
        for (int index = 0; index < sources.Count; index++)
        {
            if (token.IsCancellationRequested) { report(index, new(ReductionStatus.Cancelled)); continue; }
            if (!localDestination) { report(index, new(ReductionStatus.Destination)); continue; }
            Reduction result;
            try
            {
                var stem = Path.GetFileNameWithoutExtension(sources[index]) + " - reduzido";
                var output = Path.Combine(folder, stem + ".pdf");
                for (int suffix = 2; Path.Exists(output); suffix++)
                    output = Path.Combine(folder, $"{stem} ({suffix}).pdf");
                int current = index;
                IProgress<ReductionProgress>? itemProgress = progress is null ? null :
                    new Progress<ReductionProgress>(value => progress(current, value));
                result = await RunAsync(sources[index], output, options, token,
                    signedConsent is null ? null : () => signedConsent(current), itemProgress);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                result = new(ReductionStatus.Destination);
            }
            report(index, result);
        }
    }

    internal static async Task<Reduction> RunAsync(string source, string output, ReductionOptions options,
        CancellationToken token = default, Func<bool>? signedConsent = null,
        IProgress<ReductionProgress>? progress = null)
    {
        long size = 0;
        string? temporary = null;
        var attempts = new List<ReductionAttempt>();
        Reduction Fail(ReductionStatus status, ReductionStage stage, ReductionCause cause, int error = 0)
        {
            attempts.Add(new(stage, cause, ErrorCode: error));
            return new(status, Original: size)
                { Attempts = attempts.ToArray(), TargetBytes = options.Target, MaximumBytes = options.Maximum };
        }

        try
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new(ReductionPhase.Inspecting));
            if (options.Target is <= 0 or > ReductionOptions.MaxInput || !Enum.IsDefined(options.Quality) ||
                (options.Sed && options.Target != ReductionOptions.SedTarget))
                throw new ArgumentOutOfRangeException(nameof(options));
            using var guard = File.OpenRead(LocalPath(source, false));
            size = guard.Length;
            if (size == 0) return Fail(ReductionStatus.Invalid, ReductionStage.Input, ReductionCause.InvalidInput);
            if (size > ReductionOptions.MaxInput)
                return Fail(ReductionStatus.Limit, ReductionStage.Input, ReductionCause.ResourceLimit);

            var before = await SHA256.HashDataAsync(guard, token);
            FileStream scratch;
            try
            {
                output = LocalPath(output, true);
                if (!Path.GetExtension(output).Equals(".pdf", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
                    throw new IOException();
                var directory = Path.GetDirectoryName(output)!;
                if (new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace < 2 * size + 16 * 1024 * 1024)
                    return Fail(ReductionStatus.Destination, ReductionStage.Publication, ReductionCause.Destination);
                var name = Path.Combine(directory, $".unifiles-reduce-{Guid.NewGuid():N}.tmp");
                scratch = new FileStream(name, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    64 * 1024, FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Fail(ReductionStatus.Destination, ReductionStage.Publication, ReductionCause.Destination, ex.HResult);
            }

            using var workingCopy = scratch;
            Reduction result;
            bool visualAuthorized = false;
            bool signedAuthorized = false;
            bool canRebuild = options.Quality != ImageQuality.Lossless;
            options = options with { SignedCopy = canRebuild && signedConsent != null };
            try
            {
                result = await ExecuteWorker(guard, scratch, options with { AllowVisualCopy = false }, token, progress);
                attempts.AddRange(result.Attempts);
                if (result.CanOfferVisual)
                {
                    token.ThrowIfCancellationRequested();
                    bool signed = result.Kind == PdfKind.Signed;
                    if (signed) progress?.Report(new(ReductionPhase.Consent));
                    signedAuthorized = signed && options.SignedCopy &&
                        signedConsent?.Invoke() == true;
                    visualAuthorized = signed ? signedAuthorized : canRebuild && options.AllowVisualCopy;
                    if (visualAuthorized)
                    {
                        scratch.Position = 0;
                        scratch.SetLength(0);
                        scratch.Flush();
                        result = await ExecuteWorker(guard, scratch,
                            options with { AllowVisualCopy = true, SignedCopy = signedAuthorized }, token, progress);
                        attempts.AddRange(result.Attempts);
                    }
                    else
                        attempts.Add(new(ReductionStage.Consent, ReductionCause.ConsentDeclined));
                }
            }
            catch (OperationCanceledException)
            {
                result = Fail(ReductionStatus.Cancelled, ReductionStage.Publication, ReductionCause.Cancelled);
            }

            progress?.Report(new(ReductionPhase.Validating));
            guard.Position = 0;
            var after = await SHA256.HashDataAsync(guard, CancellationToken.None);
            if (!CryptographicOperations.FixedTimeEquals(before, after))
                return Fail(ReductionStatus.OriginalChanged, ReductionStage.Publication, ReductionCause.ChangedOriginal);

            token.ThrowIfCancellationRequested();
            result = result with
            {
                Original = size, Attempts = attempts.ToArray(), TargetBytes = options.Target, MaximumBytes = options.Maximum
            };
            if (!result.Saved) return result;
            long actual = scratch.Length;
            if (result.Candidate != actual || actual <= 0 || actual >= size || actual > options.Maximum ||
                (result.VisualCopy && !visualAuthorized) ||
                (result.Kind == PdfKind.Signed && (!signedAuthorized || !result.VisualCopy)) ||
                (signedAuthorized && result.Kind != PdfKind.Signed))
                return Fail(ReductionStatus.Unverified, ReductionStage.Publication, ReductionCause.WorkerUnavailable);
            try
            {
                if (signedAuthorized)
                {
                    var stem = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output));
                    output = stem + UnsignedCopySuffix;
                    for (int suffix = 2; Path.Exists(output); suffix++)
                        output = $"{stem} ({suffix})" + UnsignedCopySuffix;
                }
                output = LocalPath(output, true);
                progress?.Report(new(ReductionPhase.Saving));
                var commitPath = Path.Combine(Path.GetDirectoryName(output)!, $".unifiles-commit-{Guid.NewGuid():N}.tmp");
                using (var commit = new FileStream(commitPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    temporary = commitPath;
                    scratch.Position = 0;
                    await scratch.CopyToAsync(commit, token);
                    commit.Flush(flushToDisk: true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(commitPath, output);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail(ReductionStatus.Destination, ReductionStage.Publication, ReductionCause.Destination, ex.HResult);
            }
            temporary = null;
            return result with { Output = output, Original = size };
        }
        catch (OperationCanceledException) { return Fail(ReductionStatus.Cancelled, ReductionStage.Publication, ReductionCause.Cancelled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail(ReductionStatus.Invalid, ReductionStage.Input, ReductionCause.InvalidInput, ex.HResult);
        }
        finally
        {
            if (temporary != null) File.Delete(temporary);
        }
    }

    internal static string LocalPath(string path, bool output)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        if (root.Length != 3 || full.AsSpan(root.Length).Contains(':') ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new IOException("Escolha um disco local.");
        var components = new Stack<string>();
        for (var current = output ? Path.GetDirectoryName(full) : full; current != null; current = Path.GetDirectoryName(current))
            components.Push(current);
        const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
        const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
        foreach (var current in components)
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline |
                RecallOnDataAccess | RecallOnOpen)) != 0)
                throw new IOException("Escolha um caminho local sem redirecionamentos.");
        return full;
    }

    private static async Task<Reduction> ExecuteWorker(FileStream source, FileStream scratch, ReductionOptions options,
        CancellationToken token, IProgress<ReductionProgress>? progress)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "UniFiles.exe"), "--reduce-worker")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var name in start.Environment.Keys.Where(key =>
            key.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(name);
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        start.Environment["PATH"] = Environment.SystemDirectory;
        try
        {
            using var job = new ReductionJob();
            using var process = Process.Start(start) ?? throw new IOException();
            var received = new List<ReductionAttempt>();
            var response = Task.Run(() => ReadWorker(process.StandardOutput.BaseStream, received, progress));
            try
            {
                job.Attach(process);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(120));
                using var payload = new MemoryStream();
                using (var writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(DuplicateFor(source.SafeFileHandle, process).ToInt64());
                    writer.Write(DuplicateFor(scratch.SafeFileHandle, process).ToInt64());
                    writer.Write(options.Target ?? 0);
                    writer.Write((byte)options.Quality);
                    writer.Write(options.Sed);
                    writer.Write(options.AllowVisualCopy);
                    writer.Write(options.SignedCopy);
                }
                await process.StandardInput.BaseStream.WriteAsync(payload.ToArray(), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                var result = await response;
                return process.ExitCode == 0 && result != null ? result :
                    WorkerFailure(ReductionCause.WorkerUnavailable, process.ExitCode, received);
            }
            catch (OperationCanceledException)
            {
                await StopWorker(process);
                await response;
                return token.IsCancellationRequested
                    ? new(ReductionStatus.Cancelled) { Attempts = received.ToArray() }
                    : WorkerFailure(ReductionCause.TimeLimit, received: received);
            }
            finally
            {
                await StopWorker(process);
                await response;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException
            or InvalidOperationException or UnauthorizedAccessException)
        {
            return WorkerFailure(ReductionCause.WorkerUnavailable, ex.HResult);
        }
    }

    private static Reduction? ReadWorker(Stream output, List<ReductionAttempt> received, IProgress<ReductionProgress>? progress)
    {
        try
        {
            using var reader = new BinaryReader(output);
            byte next = reader.ReadByte();
            int progressFrames = 0;
            while (next is ReductionTrace.FrameMarker or ReductionTrace.ProgressMarker)
            {
                if (next == ReductionTrace.FrameMarker)
                {
                    if (received.Count >= ReductionDiagnosis.MaximumAttempts) return null;
                    received.Add(ReductionAttempt.Read(reader));
                }
                else
                {
                    var phase = (ReductionPhase)reader.ReadByte();
                    int done = reader.ReadInt32(), total = reader.ReadInt32(), edge = reader.ReadInt32();
                    if (++progressFrames > 6000 || !Enum.IsDefined(phase) || total is < 0 or > 500 ||
                        done < 0 || done > total || edge is < 0 or > 2600) return null;
                    progress?.Report(new(phase, done, total, edge));
                }
                next = reader.ReadByte();
            }
            var status = (ReductionStatus)next;
            var kind = (PdfKind)reader.ReadByte();
            long bytes = reader.ReadInt64();
            bool visual = reader.ReadBoolean();
            bool canOffer = reader.ReadBoolean();
            int pages = reader.ReadInt32(), sections = reader.ReadInt32();
            return Enum.IsDefined(status) && Enum.IsDefined(kind)
                ? new(status, kind, Candidate: bytes > 0 ? bytes : null, VisualCopy: visual)
                    { CanOfferVisual = canOffer, Pages = pages, Sections = sections, Attempts = received.ToArray() }
                : null;
        }
        catch (IOException) { return null; }
    }

    private static async Task StopWorker(Process process)
    {
        if (process.HasExited) return;
        try { process.Kill(); }
        catch (InvalidOperationException) when (process.HasExited) { }
        await process.WaitForExitAsync();
    }

    private static Reduction WorkerFailure(ReductionCause cause, int code = 0, List<ReductionAttempt>? received = null)
        => new(ReductionStatus.Limit)
    {
        Attempts = [.. received ?? [], new(ReductionStage.Inspection, cause, ErrorCode: code)]
    };

    private static IntPtr DuplicateFor(SafeFileHandle source, Process destination)
    {
        if (!DuplicateHandle(new IntPtr(-1), source, destination.SafeHandle, out var duplicate, 0, false, 2))
            throw new System.ComponentModel.Win32Exception();
        return duplicate;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, SafeFileHandle source, SafeProcessHandle targetProcess,
        out IntPtr target, uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritable, uint options);
}
