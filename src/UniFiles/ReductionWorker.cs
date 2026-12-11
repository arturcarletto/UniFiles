using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace UniFiles;

internal static class ReductionWorker
{
    private const int MaxPages = 500;
    private const int MaxObjects = 60_000;
    private const int MaxDecodedStream = 64 * 1024 * 1024;
    private static readonly ParsingOptions Strict = new() { UseLenientParsing = false, MaxStackDepth = 128 };

    internal static void Run()
    {
        using var writer = new BinaryWriter(Console.OpenStandardOutput());
        var attempts = new ReductionTrace(attempt =>
        {
            writer.Write(ReductionTrace.FrameMarker);
            attempt.Write(writer);
            writer.Flush();
        }, progress =>
        {
            writer.Write(ReductionTrace.ProgressMarker);
            writer.Write((byte)progress.Phase);
            writer.Write(progress.Done);
            writer.Write(progress.Total);
            writer.Write(progress.Edge);
            writer.Flush();
        });
        Reduction Failure(ReductionStatus status, ReductionCause cause, int code = 0, PdfKind kind = PdfKind.Standard)
        {
            attempts.Add(new(ReductionStage.Inspection, cause, ErrorCode: code));
            return new(status, kind) { Attempts = attempts.Items.ToArray() };
        }

        Reduction result;
        try
        {
            using var reader = new BinaryReader(Console.OpenStandardInput());
            using var originalHandle = new SafeFileHandle((nint)reader.ReadInt64(), true);
            using var scratchHandle = new SafeFileHandle((nint)reader.ReadInt64(), true);
            long target = reader.ReadInt64();
            var quality = (ImageQuality)reader.ReadByte();
            bool sed = reader.ReadBoolean(), visual = reader.ReadBoolean(), signedCopy = reader.ReadBoolean();
            if (target is < 0 or > ReductionOptions.MaxInput || !Enum.IsDefined(quality) ||
                (sed && target != ReductionOptions.SedTarget))
                throw new InvalidDataException();
            using var input = new FileStream(originalHandle, FileAccess.Read);
            using var scratch = new FileStream(scratchHandle, FileAccess.ReadWrite);
            if (input.Length is <= 0 or > ReductionOptions.MaxInput || scratch.Length != 0)
                throw new InvalidDataException();
            result = Reduce(input, scratch, new(target == 0 ? null : target, quality, sed, visual) { SignedCopy = signedCopy },
                attempts);
        }
        catch (PdfDocumentEncryptedException)
        {
            result = Failure(ReductionStatus.Protected, ReductionCause.Protected, kind: PdfKind.Protected);
        }
        catch (Exception ex) when (ex is ReductionLimitException or OutOfMemoryException)
        {
            result = Failure(ReductionStatus.Limit, ReductionCause.ResourceLimit, ex.HResult);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 39 or 112)
        {
            result = Failure(ReductionStatus.Destination, ReductionCause.Destination, ex.HResult);
        }
        catch (Exception ex)
        {
            result = Failure(ReductionStatus.Invalid, ReductionCause.InvalidStructure, ex.HResult);
        }
        writer.Write((byte)result.Status);
        writer.Write((byte)result.Kind);
        writer.Write(result.Candidate ?? 0);
        writer.Write(result.VisualCopy);
        writer.Write(result.CanOfferVisual);
        writer.Write(result.Pages);
        writer.Write(result.Sections);
    }

    internal static Reduction Reduce(Stream input, Stream scratch, ReductionOptions options,
        ReductionTrace attempts)
    {
        attempts.Progress(new(ReductionPhase.Inspecting));
        long original = input.Length;
        long maximum = options.Maximum ?? original - 1;
        long target = options.Target ?? original - 1;
        using var prefix = new BufferedStream(input, 64 * 1024);
        prefix.Position = 0;
        using var pdf = PdfDocument.Open(prefix, Strict);
        var kind = PdfKind.Standard;
        int pageCount = 0, sections = 0;
        Reduction Finish(ReductionStatus status, long? bytes = null, bool visual = false, bool offer = false) =>
            new(status, kind, Candidate: bytes, VisualCopy: visual)
            {
                CanOfferVisual = offer, Pages = pageCount, Sections = sections, Attempts = attempts.Items.ToArray()
            };
        Reduction Block(ReductionStatus status, ReductionCause cause)
        {
            attempts.Add(new(ReductionStage.Inspection, cause));
            return Finish(status);
        }

        if (pdf.IsEncrypted || pdf.Structure.Trailer.EncryptionToken != null)
        {
            kind = PdfKind.Protected;
            return Block(ReductionStatus.Protected, ReductionCause.Protected);
        }
        CheckCounts(pdf);
        pageCount = pdf.NumberOfPages;
        sections = pdf.Structure.CrossReferenceTable.Parts.Count;
        var objects = ReadObjects(pdf);
        var analysis = new PdfReductionInspection(objects);
        Reduction Offer(ReductionStatus status, long? bytes = null)
        {
            if (options.Quality == ImageQuality.Lossless) return Finish(status, bytes);
            if (analysis.VisualContentAtRisk && kind != PdfKind.Signed)
            {
                attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualEssentialContent));
                if (analysis.HasEmbeddedFiles) attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualAttachmentsOmitted));
                if (analysis.HasOtherAnnotations) attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualAnnotationsAtRisk));
                return Finish(status, bytes);
            }
            // A signed page-only derivative requires its own explicit consent in the parent.
            // Embedded files are never opened or extracted, and the original remains authoritative.
            if (kind == PdfKind.Signed)
            {
                if (analysis.HasEmbeddedFiles) attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualAttachmentsOmitted));
                if (analysis.HasOtherAnnotations) attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualAnnotationsAtRisk));
            }
            var fields = VisualFields.Read(pdf, objects, analysis.HasForm);
            if (fields.Error is not { } error) return Finish(status, bytes, offer: true);
            attempts.Add(new(ReductionStage.Visual, error, Page: fields.Page));
            return Finish(status, bytes);
        }

        kind = analysis.Kind;
        bool signedAllowed = options.SignedCopy && options.Quality != ImageQuality.Lossless;
        var signedBlock = ReductionCause.SignedConsentRequired;
        if (kind == PdfKind.Signed && !signedAllowed)
            return Block(ReductionStatus.Signed, signedBlock);
        var history = PdfRevisionHistory.Inspect(prefix, pdf, Strict, scanAllRevisions: signedAllowed);
        if (history == ReductionStatus.Signed) kind = PdfKind.Signed;
        else if (history is { } blocked)
            return Block(blocked, blocked == ReductionStatus.Protected ? ReductionCause.Protected :
                blocked == ReductionStatus.Limit ? ReductionCause.ResourceLimit : ReductionCause.UnverifiedHistory);
        if (kind == PdfKind.Signed && !signedAllowed)
            return Block(ReductionStatus.Signed, signedBlock);
        if (analysis.HasXfa) return Block(ReductionStatus.Xfa, ReductionCause.Xfa);
        if (analysis.ActiveContent) return Block(ReductionStatus.ActiveContent, ReductionCause.ActiveContent);
        if (kind == PdfKind.Signed) attempts.Add(new(ReductionStage.Inspection, ReductionCause.SignedVisualOnly));
        if (original <= options.Target)
            return Block(ReductionStatus.AlreadyWithinTarget, ReductionCause.WithinTarget);
        if (options.Sed && original <= maximum)
            return Block(ReductionStatus.AlreadyWithinMaximum, ReductionCause.WithinTarget);

        if (options.AllowVisualCopy && options.Quality != ImageQuality.Lossless)
        {
            if (analysis.VisualContentAtRisk && !(kind == PdfKind.Signed && signedAllowed))
                return Block(ReductionStatus.Unverified, ReductionCause.VisualEssentialContent);
            var fields = VisualFields.Read(pdf, objects, analysis.HasForm);
            if (fields.Error is { } error)
            {
                attempts.Add(new(ReductionStage.Visual, error, Page: fields.Page));
                return Finish(ReductionStatus.Unverified);
            }
            prefix.Position = 0;
            var rebuilt = PdfVisualCopy.TryWrite(prefix, scratch, original, target, maximum,
                fields.Fields, pageCount, kind == PdfKind.Signed, attempts);
            if (rebuilt is long bytes)
                return Finish(bytes <= target ? ReductionStatus.Saved : ReductionStatus.SavedWithinMaximum, bytes, visual: true);
            return Finish(attempts.Items.Any(a => a.Cause is ReductionCause.AboveMaximum or ReductionCause.NotSmaller or ReductionCause.BudgetExceeded)
                ? (options.Maximum.HasValue ? ReductionStatus.TargetUnavailable : ReductionStatus.NoGain)
                : ReductionStatus.Unverified);
        }

        if (kind == PdfKind.Signed)
            return Offer(ReductionStatus.Signed);

        long? smallest = null;
        bool couldNotVerify = false;
        var stage = ReductionStage.Lossless;
        try
        {
            attempts.Progress(new(ReductionPhase.Structural));
            attempts.Add(new(stage, ReductionCause.Started));
            var expected = Pages(pdf);
            var layout = new RewriteLayout(pdf.Version, PdfRevisionHistory.ConsolidatedTrailer(pdf), objects);
            var quality = kind == PdfKind.Standard && !analysis.ColorManaged ? options.Quality : ImageQuality.Lossless;
            if (quality != options.Quality)
                attempts.Add(new(ReductionStage.Inspection, kind == PdfKind.Standard
                    ? ReductionCause.ColorLosslessOnly : ReductionCause.FormLosslessOnly));

            ImageQuality[] stages = quality switch
            {
                ImageQuality.Balanced or ImageQuality.Compact when options.Target.HasValue
                    => [ImageQuality.Lossless, ImageQuality.High, ImageQuality.Balanced, ImageQuality.Compact],
                ImageQuality.High when options.Target.HasValue => [ImageQuality.Lossless, ImageQuality.High],
                ImageQuality.Lossless => [ImageQuality.Lossless],
                _ => [quality, ImageQuality.Lossless]
            };

            var lossless = new Dictionary<IndirectReference, StreamToken>();
            foreach (var (id, item) in layout.Live)
                if (item.Data is StreamToken stream && Compress(stream) is { } replacement)
                    lossless.Add(id, replacement);

            bool losslessTried = false;
            foreach (var profile in stages)
            {
                stage = profile switch
                {
                    ImageQuality.High => ReductionStage.High,
                    ImageQuality.Balanced => ReductionStage.Balanced,
                    ImageQuality.Compact => ReductionStage.Compact,
                    _ => ReductionStage.Lossless
                };
                if (stage != ReductionStage.Lossless) attempts.Add(new(stage, ReductionCause.Started));
                var changes = new Dictionary<IndirectReference, StreamToken>(lossless);
                if (profile != ImageQuality.Lossless)
                {
                    foreach (var (id, item) in layout.Live)
                        if (item.Data is StreamToken stream && !analysis.Masks.Contains(id) &&
                            ReductionImages.Reduce(stream, profile) is { } replacement &&
                            (!lossless.TryGetValue(id, out var exact) || replacement.Data.Length < exact.Data.Length))
                            changes[id] = replacement;
                }

                if (profile != ImageQuality.Lossless && changes.Count == lossless.Count &&
                    changes.All(pair => lossless.TryGetValue(pair.Key, out var equivalent) && ReferenceEquals(equivalent, pair.Value)))
                {
                    attempts.Add(new(stage, ReductionCause.NoImageChange));
                    if (losslessTried) continue;
                    losslessTried = true;
                }
                if (profile == ImageQuality.Lossless)
                {
                    if (losslessTried) continue;
                    losslessTried = true;
                }

                try
                {
                    // Complete candidates near the original size so no-gain can be distinguished from truncation.
                    layout.Write(scratch, Math.Min(ReductionOptions.MaxInput, original + 1_048_576), changes);
                    if (Verify(scratch, layout, changes, expected) is { } mismatch)
                    {
                        attempts.Add(new(stage, mismatch, scratch.Length));
                        couldNotVerify = true;
                        continue;
                    }
                }
                catch (OutputSizeException ex)
                {
                    attempts.Add(new(stage, ReductionCause.BudgetExceeded, ex.MinimumBytes));
                    continue;
                }
                catch (Exception ex) when (IsStructuralFailure(ex))
                {
                    attempts.Add(new(stage, ReductionCause.StructuralRead, ErrorCode: ex.HResult));
                    couldNotVerify = true;
                    continue;
                }

                long bytes = scratch.Length;
                smallest = smallest.HasValue ? Math.Min(smallest.Value, bytes) : bytes;
                if (bytes >= original)
                {
                    attempts.Add(new(stage, ReductionCause.NotSmaller, bytes));
                    continue;
                }
                if (bytes <= target)
                {
                    attempts.Add(new(stage, ReductionCause.Accepted, bytes));
                    return Finish(ReductionStatus.Saved, bytes);
                }
                if (options.Sed && bytes <= maximum)
                {
                    attempts.Add(new(stage, ReductionCause.RetainedWithinMaximum, bytes));
                    return Finish(ReductionStatus.SavedWithinMaximum, bytes);
                }
                attempts.Add(new(stage, ReductionCause.AboveMaximum, bytes));
            }
        }
        catch (MissingPdfReferenceException)
        {
            attempts.Add(new(stage, ReductionCause.MissingReference));
            couldNotVerify = true;
        }
        catch (Exception ex) when (IsStructuralFailure(ex))
        {
            attempts.Add(new(stage, ReductionCause.StructuralRead, ErrorCode: ex.HResult));
            couldNotVerify = true;
        }

        if (options.Sed && original <= maximum)
            return Block(ReductionStatus.AlreadyWithinMaximum, ReductionCause.WithinTarget);
        if (couldNotVerify && !smallest.HasValue) return Offer(ReductionStatus.Unverified);
        return Offer(options.Target.HasValue ? ReductionStatus.TargetUnavailable : ReductionStatus.NoGain, smallest);
    }

    private static bool IsStructuralFailure(Exception error) => error is InvalidDataException or ArgumentException or
        PdfDocumentFormatException or InvalidOperationException or NotSupportedException or KeyNotFoundException;


    private static void CheckCounts(PdfDocument pdf)
    {
        if (pdf.NumberOfPages <= 0) throw new InvalidDataException();
        if (pdf.NumberOfPages > MaxPages || pdf.Structure.CrossReferenceTable.ObjectOffsets.Count > MaxObjects)
            throw new ReductionLimitException();
    }

    internal static Dictionary<IndirectReference, ObjectToken> ReadObjects(PdfDocument pdf)
    {
        if (pdf.Structure.CrossReferenceTable.ObjectOffsets.Count > MaxObjects) throw new ReductionLimitException();
        var result = new Dictionary<IndirectReference, ObjectToken>();
        foreach (var id in pdf.Structure.CrossReferenceTable.ObjectOffsets.Keys)
        {
            if (id.ObjectNumber == 0) continue;
            var obj = pdf.Structure.GetObject(id);
            if (obj == null || !obj.Number.Equals(id)) throw new InvalidDataException();
            result.Add(id, obj);
        }
        return result;
    }

    private static PageEvidence[] Pages(PdfDocument pdf) =>
        pdf.GetPages().Select(p => new PageEvidence(p.Text, p.MediaBox.Bounds, p.CropBox.Bounds,
            p.Rotation.Value, p.Paths.Count, p.Operations.Count)).ToArray();

    private static ReductionCause? Verify(Stream scratch, RewriteLayout layout,
        Dictionary<IndirectReference, StreamToken> changes, PageEvidence[] pages)
    {
        scratch.Position = 0;
        using var candidate = PdfDocument.Open(scratch, Strict);
        CheckCounts(candidate);
        if (candidate.IsEncrypted || !pages.SequenceEqual(Pages(candidate))) return ReductionCause.PageEvidence;
        if (!EqualDictionaries(layout.Trailer, candidate.Structure.CrossReferenceTable.Parts.Single().Dictionary, "Size"))
            return ReductionCause.TrailerEvidence;
        var result = ReadObjects(candidate);
        if (layout.Live.Count != result.Count) return ReductionCause.ObjectEvidence;
        foreach (var (id, before) in layout.Live)
        {
            if (!result.TryGetValue(id, out var after)) return ReductionCause.ObjectEvidence;
            if (before.Data is StreamToken original)
            {
                var expected = changes.GetValueOrDefault(id) ?? original;
                if (after.Data is not StreamToken actual || !EqualDictionaries(expected.StreamDictionary, actual.StreamDictionary)
                    || !expected.Data.Span.SequenceEqual(actual.Data.Span)) return ReductionCause.StreamEvidence;
                if (expected != original && !ReductionImages.IsJpeg(expected) &&
                    !StreamDigest(original).AsSpan().SequenceEqual(StreamDigest(actual))) return ReductionCause.StreamEvidence;
            }
            else if (!before.Data.Equals(after.Data)) return ReductionCause.ObjectEvidence;
        }
        return null;
    }


    internal static bool EqualDictionaries(DictionaryToken a, DictionaryToken b, string? ignore = null) =>
        a.Data.Count(x => x.Key != ignore) == b.Data.Count(x => x.Key != ignore) &&
        a.Data.All(x => x.Key == ignore || (b.Data.TryGetValue(x.Key, out var v) && x.Value.Equals(v)));

    private static StreamToken? Compress(StreamToken stream)
    {
        var d = stream.StreamDictionary.Data;
        if (stream.Data.Length < 128 || d.ContainsKey("F") || d.ContainsKey("DecodeParms") ||
            d.GetValueOrDefault("Type") is NameToken { Data: "Metadata" }) return null;
        if (d.TryGetValue("Filter", out var filter) && filter is not NameToken { Data: "FlateDecode" }) return null;
        using var bytes = new MemoryStream();
        try
        {
            using var bounded = new BoundedOutput(bytes, stream.Data.Length - 24);
            using var zip = new ZLibStream(bounded, CompressionLevel.SmallestSize, leaveOpen: true);
            ReadDecoded(stream, zip.Write, MaxDecodedStream);
        }
        catch (Exception ex) when (ex is OutputSizeException or ReductionLimitException) { return null; }
        return Replace(stream, bytes.ToArray(), "FlateDecode");
    }

    private delegate void ReadBlock(ReadOnlySpan<byte> bytes);

    private static void ReadDecoded(StreamToken stream, ReadBlock write, int limit)
    {
        if (!stream.StreamDictionary.Data.ContainsKey("Filter"))
        {
            if (stream.Data.Length > limit) throw new ReductionLimitException();
            write(stream.Data.Span);
            return;
        }
        using var source = new MemoryStream(stream.Data.ToArray(), writable: false);
        using var zip = new ZLibStream(source, CompressionMode.Decompress);
        var buffer = new byte[32 * 1024];
        int read, count = 0;
        while ((read = zip.Read(buffer)) != 0)
        {
            count += read;
            if (count > limit) throw new ReductionLimitException();
            write(buffer.AsSpan(0, read));
        }
    }

    private static byte[] StreamDigest(StreamToken stream)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ReadDecoded(stream, hash.AppendData, MaxDecodedStream);
        return hash.GetHashAndReset();
    }

    internal static byte[] Decode(StreamToken stream, int limit = MaxDecodedStream)
    {
        using var output = new MemoryStream();
        ReadDecoded(stream, output.Write, limit);
        return output.ToArray();
    }

    internal static StreamToken Replace(StreamToken stream, byte[] bytes, string filter, int width = 0, int height = 0)
    {
        var attributes = stream.StreamDictionary.Data.ToDictionary(pair => NameToken.Create(pair.Key), pair => pair.Value);
        attributes[NameToken.Length] = new NumericToken(bytes.Length);
        attributes[NameToken.Filter] = NameToken.Create(filter);
        if (width > 0)
        {
            attributes[NameToken.Width] = new NumericToken(width);
            attributes[NameToken.Height] = new NumericToken(height);
            attributes[NameToken.ColorSpace] = NameToken.Create("DeviceRGB");
        }
        return new StreamToken(new DictionaryToken(attributes), bytes);
    }

    private sealed record PageEvidence(string Text, PdfRectangle Media, PdfRectangle Crop, int Rotation,
        int Paths, int Operations);

    private sealed class RewriteLayout
    {
        private readonly double version;
        internal Dictionary<IndirectReference, ObjectToken> Live { get; } = new();
        internal DictionaryToken Trailer { get; }

        internal RewriteLayout(double version, DictionaryToken trailer, Dictionary<IndirectReference, ObjectToken> objects)
        {
            this.version = version;
            Trailer = trailer;
            var pending = new Stack<IToken>(Trailer.Data.Values);
            while (pending.TryPop(out var token))
            {
                switch (token)
                {
                    case IndirectReferenceToken reference:
                        if (!Live.ContainsKey(reference.Data))
                        {
                            if (!objects.TryGetValue(reference.Data, out var item)) throw new MissingPdfReferenceException();
                            Live.Add(reference.Data, item);
                            pending.Push(item.Data);
                        }
                        break;
                    case StreamToken stream:
                        pending.Push(stream.StreamDictionary);
                        break;
                    case DictionaryToken dictionary:
                        foreach (var value in dictionary.Data.Values) pending.Push(value);
                        break;
                    case ArrayToken array:
                        foreach (var value in array.Data) pending.Push(value);
                        break;
                }
                if (pending.Count > 250_000) throw new ReductionLimitException();
            }
            if (Live.Count == 0 || Live.Keys.GroupBy(id => id.ObjectNumber).Any(group => group.Count() != 1))
                throw new InvalidDataException();
        }

        internal void Write(Stream scratch, long maximum, Dictionary<IndirectReference, StreamToken> changes)
        {
            scratch.Position = 0;
            scratch.SetLength(0);
            using var output = new BoundedOutput(scratch, maximum);
            WriteAscii(output, FormattableString.Invariant($"%PDF-{version:0.0}\n"));
            output.Write([37, 226, 227, 207, 211, 10]);
            var offsets = new Dictionary<IndirectReference, long>();
            var ordered = Live.Keys.OrderBy(id => id.ObjectNumber).ToArray();
            foreach (var id in ordered)
            {
                offsets.Add(id, output.Position);
                var item = changes.TryGetValue(id, out var replacement)
                    ? new ObjectToken(XrefLocation.File(0), id, replacement) : Live[id];
                TokenWriter.Instance.WriteToken(item, output);
            }
            long xref = output.Position;
            WriteAscii(output, "xref\n0 1\n0000000000 65535 f \n");
            int start = 0;
            while (start < ordered.Length)
            {
                int end = start + 1;
                while (end < ordered.Length && ordered[end].ObjectNumber == ordered[end - 1].ObjectNumber + 1) end++;
                WriteAscii(output, FormattableString.Invariant($"{ordered[start].ObjectNumber} {end - start}\n"));
                for (int i = start; i < end; i++)
                    WriteAscii(output, FormattableString.Invariant($"{offsets[ordered[i]]:0000000000} {ordered[i].Generation:00000} n \n"));
                start = end;
            }
            var trailer = Trailer.Data.ToDictionary(p => NameToken.Create(p.Key), p => p.Value);
            trailer[NameToken.Size] = new NumericToken(ordered[^1].ObjectNumber + 1);
            WriteAscii(output, "trailer\n");
            TokenWriter.Instance.WriteToken(new DictionaryToken(trailer), output);
            WriteAscii(output, FormattableString.Invariant($"\nstartxref\n{xref}\n%%EOF\n"));
            output.Flush();
        }

        private static void WriteAscii(Stream output, string text) => output.Write(Encoding.ASCII.GetBytes(text));
    }
}

internal sealed class BoundedOutput(Stream stream, long maximum) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => stream.Length;
    public override long Position { get => stream.Position; set => throw new NotSupportedException(); }
    public override void Flush() => stream.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] array, int offset, int count) => Write(array.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (Position + buffer.Length > maximum) throw new OutputSizeException(Position + buffer.Length);
        stream.Write(buffer);
    }
    public override void WriteByte(byte value)
    {
        if (Position >= maximum) throw new OutputSizeException(Position + 1);
        stream.WriteByte(value);
    }
}

internal sealed class OutputSizeException(long minimumBytes) : IOException { internal long MinimumBytes { get; } = minimumBytes; }
internal sealed class MissingPdfReferenceException : IOException;
internal sealed class ReductionLimitException : IOException;

