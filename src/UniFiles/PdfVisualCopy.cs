using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;
using Windows.Data.Pdf;
using Pig = UglyToad.PdfPig.PdfDocument;

namespace UniFiles;

internal static class PdfVisualCopy
{
    internal const string Title = "Cópia visual UniFiles";
    internal const string SignedTitle = "Cópia visual sem assinatura de original assinado";
    private static readonly (int Edge, int Quality)[] Profiles =
        [(2600, 88), (2150, 82), (1800, 76), (1500, 71), (1300, 66)];
    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    internal static long? TryWrite(Stream original, Stream scratch, long originalSize, long target, long maximum,
        Dictionary<int, List<VisualField>> fields, int inspectedPages, bool signed, ReductionTrace attempts) =>
        WriteAsync(original, scratch, originalSize, target, maximum, fields, inspectedPages, signed, attempts)
            .GetAwaiter().GetResult();

    private static async Task<long?> WriteAsync(Stream original, Stream scratch, long originalSize, long target, long maximum,
        Dictionary<int, List<VisualField>> fields, int inspectedPages, bool signed, ReductionTrace attempts)
    {
        using var source = original.AsRandomAccessStream();
        PdfDocument document;
        try { document = await PdfDocument.LoadFromStreamAsync(source); }
        catch (Exception ex) when (IsVisualFailure(ex))
        {
            attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualRender, ErrorCode: ex.HResult));
            return null;
        }
        if (document.PageCount is 0 or > 500)
        {
            attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualPageLimit));
            return null;
        }
        if (document.PageCount != inspectedPages)
        {
            attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualPageCount));
            return null;
        }

        var sizes = new List<(double Width, double Height)>();
        for (int index = 1; index <= document.PageCount; index++)
        {
            try
            {
                using var page = document.GetPage((uint)(index - 1));
                double width = page.Size.Width * 0.75, height = page.Size.Height * 0.75;
                if (!(width is > 0 and <= 14_400 && height is > 0 and <= 14_400))
                {
                    attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualPageSize, Page: index));
                    return null;
                }
                sizes.Add((width, height));
            }
            catch (Exception ex) when (IsVisualFailure(ex))
            {
                attempts.Add(new(ReductionStage.Visual, ReductionCause.VisualRender, Page: index, ErrorCode: ex.HResult));
                return null;
            }
        }

        // For large documents estimate the best likely profile from evenly spaced pages.
        // The estimate only orders attempts; a completed PDF must still pass every validation.
        var ordered = await OrderProfiles(document, sizes, fields, maximum, attempts);
        foreach (var (edge, quality) in ordered)
        {
            attempts.Add(new(ReductionStage.Visual, ReductionCause.Started, Edge: edge, JpegQuality: quality));
            attempts.Progress(new(ReductionPhase.Rendering, 0, sizes.Count, edge));
            scratch.Position = 0;
            scratch.SetLength(0);
            int pageAt = 0;
            var expected = new List<byte[]>(sizes.Count);
            var cause = ReductionCause.VisualRender;
            try
            {
                // Large jobs need not finish writing a candidate that has already exceeded the real maximum.
                // Small jobs keep complete candidate measurements for precise diagnostics.
                long cap = sizes.Count >= 24 ? Math.Min(maximum, originalSize - 1) : originalSize + 1_048_576;
                using var bounded = new BoundedOutput(scratch, Math.Min(ReductionOptions.MaxInput, cap));
                using (var builder = new PdfDocumentBuilder(bounded))
                {
                    builder.DocumentInformation.Title = signed ? SignedTitle : Title;
                    builder.DocumentInformation.Subject =
                        "Páginas reconstruídas como imagens. Consulte o documento original para campos e texto.";
                    for (int index = 1; index <= sizes.Count; index++)
                    {
                        pageAt = index;
                        var (width, height) = sizes[index - 1];
                        using var bitmap = await PageTab.Thumbnail(document, index, edge);
                        double pixelsPerPoint = Math.Min(bitmap.Width / width, bitmap.Height / height);
                        if (fields.TryGetValue(index, out var widgets) && !VisualFields.Draw(bitmap, widgets, pixelsPerPoint))
                            throw new VisualRejectedException(ReductionCause.VisualFieldFit);
                        var image = Encode(bitmap, quality);
                        if (!LooksEquivalent(bitmap, image))
                            throw new VisualRejectedException(ReductionCause.VisualAppearance);
                        var page = builder.AddPage(width, height);
                        page.AddJpeg(image, new PdfRectangle(0, 0, width, height));
                        expected.Add(SHA256.HashData(image));
                        attempts.Progress(new(ReductionPhase.Rendering, index, sizes.Count, edge));
                    }
                }
                scratch.Flush();
                pageAt = 0;
                cause = ReductionCause.VisualCandidateRead;
                attempts.Progress(new(ReductionPhase.Validating, 0, sizes.Count, edge));
                if (Verify(scratch, sizes, expected, signed, attempts, edge, out pageAt) is { } mismatch)
                {
                    attempts.Add(new(ReductionStage.Visual, mismatch, scratch.Length, edge, quality, pageAt));
                    continue;
                }
            }
            catch (OutputSizeException ex)
            {
                attempts.Add(new(ReductionStage.Visual, ReductionCause.BudgetExceeded, ex.MinimumBytes, edge, quality, pageAt));
                continue;
            }
            catch (VisualRejectedException ex)
            {
                attempts.Add(new(ReductionStage.Visual, ex.Cause, Edge: edge, JpegQuality: quality, Page: pageAt));
                continue;
            }
            catch (Exception ex) when (IsVisualFailure(ex))
            {
                attempts.Add(new(ReductionStage.Visual, cause, Edge: edge, JpegQuality: quality, Page: pageAt, ErrorCode: ex.HResult));
                continue;
            }

            long bytes = scratch.Length;
            if (bytes >= originalSize)
                attempts.Add(new(ReductionStage.Visual, ReductionCause.NotSmaller, bytes, edge, quality));
            else if (bytes > maximum)
                attempts.Add(new(ReductionStage.Visual, ReductionCause.AboveMaximum, bytes, edge, quality));
            else
            {
                // The SED hard limit is sufficient. Do not degrade a valid copy just to hit 9.5 MB.
                attempts.Add(new(ReductionStage.Visual, bytes <= target ? ReductionCause.Accepted :
                    ReductionCause.RetainedWithinMaximum, bytes, edge, quality));
                return bytes;
            }
        }
        return null;
    }

    internal static int PreferredProfile(IReadOnlyList<long> estimates, long maximum)
    {
        // Allow a small estimation error in favor of higher quality; the real limit remains strict.
        for (int i = 0; i < estimates.Count; i++)
            if (estimates[i] <= maximum * 1.10) return i;
        return estimates.Count - 1;
    }

    private static async Task<(int Edge, int Quality)[]> OrderProfiles(PdfDocument document,
        List<(double Width, double Height)> sizes, Dictionary<int, List<VisualField>> fields,
        long maximum, ReductionTrace attempts)
    {
        if (sizes.Count < 24) return Profiles;
        var pages = Enumerable.Range(0, 5).Select(i => 1 + i * (sizes.Count - 1) / 4).Distinct().ToArray();
        var estimates = new List<long>();
        try
        {
            foreach (var (edge, quality) in Profiles)
            {
                long bytes = 0;
                attempts.Progress(new(ReductionPhase.Sampling, 0, pages.Length, edge));
                for (int i = 0; i < pages.Length; i++)
                {
                    int index = pages[i];
                    var (width, height) = sizes[index - 1];
                    using var bitmap = await PageTab.Thumbnail(document, index, edge);
                    double pixelsPerPoint = Math.Min(bitmap.Width / width, bitmap.Height / height);
                    if (fields.TryGetValue(index, out var widgets) && !VisualFields.Draw(bitmap, widgets, pixelsPerPoint))
                        return Profiles;
                    bytes += Encode(bitmap, quality).LongLength;
                    attempts.Progress(new(ReductionPhase.Sampling, i + 1, pages.Length, edge));
                }
                // Include allowance for PDF object overhead. Estimates are not measured final sizes.
                estimates.Add(bytes * sizes.Count / pages.Length + 2048L * sizes.Count + 8192);
                if (estimates[^1] <= maximum * 1.10) break;
            }
        }
        catch (Exception ex) when (IsVisualFailure(ex)) { return Profiles; }
        int start = PreferredProfile(estimates, maximum);
        attempts.Add(new(ReductionStage.Visual, ReductionCause.AdaptiveProfile, Edge: Profiles[start].Edge,
            JpegQuality: Profiles[start].Quality));
        // If the sample was misleading and all smaller profiles fail, try the skipped profiles too.
        return [.. Profiles.Skip(start), .. Profiles.Take(start)];
    }

    private static bool IsVisualFailure(Exception ex) => ex is ArgumentException or InvalidDataException or
        COMException or ExternalException or InvalidOperationException or NotSupportedException or
        UglyToad.PdfPig.Core.PdfDocumentFormatException;

    private static byte[] Encode(Bitmap bitmap, int quality)
    {
        using var image = new MemoryStream();
        using var settings = new EncoderParameters(1);
        settings.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
        bitmap.Save(image, Jpeg, settings);
        return image.ToArray();
    }

    // Compare decoded JPEG against the page pixels including any explicitly redrawn field values.
    private static bool LooksEquivalent(Bitmap baseline, byte[] jpeg)
    {
        using var imageBytes = new MemoryStream(jpeg, writable: false);
        using var result = new Bitmap(imageBytes);
        if (baseline.Size != result.Size) return false;

        return ComparePixels(baseline, result);
    }

    // Identical sample coordinates, RGB luminance and thresholds; bulk row access instead of GetPixel P/Invokes.
    internal static bool ComparePixels(Bitmap baseline, Bitmap result)
    {
        if (baseline.Size != result.Size) return false;
        // Restrict the fast path to non-premultiplied native RGB formats. No color conversion is needed.
        int firstBpp = BytesPerPixel(baseline.PixelFormat), secondBpp = BytesPerPixel(result.PixelFormat);
        if (firstBpp == 0 || secondBpp == 0) return ComparePixelsReference(baseline, result);
        int step = Math.Max(1, Math.Max(baseline.Width, baseline.Height) / 400);
        var rect = new Rectangle(0, 0, baseline.Width, baseline.Height);
        BitmapData? firstBits = null, secondBits = null;
        try
        {
            firstBits = baseline.LockBits(rect, ImageLockMode.ReadOnly, baseline.PixelFormat);
            secondBits = result.LockBits(rect, ImageLockMode.ReadOnly, result.PixelFormat);
            int firstSize = checked(rect.Width * firstBpp), secondSize = checked(rect.Width * secondBpp);
            if (Math.Abs((long)firstBits.Stride) < firstSize || Math.Abs((long)secondBits.Stride) < secondSize)
                throw new ArgumentException("Invalid bitmap stride.");
            var first = new byte[firstSize];
            var second = new byte[secondSize];
            long delta = 0, samples = 0, strong = 0, weakened = 0;
            for (int y = 0; y < rect.Height; y += step)
            {
                Marshal.Copy(IntPtr.Add(firstBits.Scan0, checked(y * firstBits.Stride)), first, 0, firstSize);
                Marshal.Copy(IntPtr.Add(secondBits.Scan0, checked(y * secondBits.Stride)), second, 0, secondSize);
                for (int x = 0; x < rect.Width; x += step)
                {
                    int i = x * firstBpp, j = x * secondBpp;
                    int a = Luminance(first[i + 2], first[i + 1], first[i]);
                    int b = Luminance(second[j + 2], second[j + 1], second[j]);
                    Accumulate(a, b, ref delta, ref samples, ref strong, ref weakened);
                }
            }
            return Equivalent(delta, samples, strong, weakened);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or NotSupportedException)
        {
            // Retain the original comparison if GDI+ cannot lock a supported bitmap.
        }
        finally
        {
            if (secondBits != null) result.UnlockBits(secondBits);
            if (firstBits != null) baseline.UnlockBits(firstBits);
        }
        return ComparePixelsReference(baseline, result);
    }

    internal static bool ComparePixelsReference(Bitmap baseline, Bitmap result)
    {
        if (baseline.Size != result.Size) return false;
        int step = Math.Max(1, Math.Max(baseline.Width, baseline.Height) / 400);
        long delta = 0, samples = 0, strong = 0, weakened = 0;
        for (int y = 0; y < baseline.Height; y += step)
        for (int x = 0; x < baseline.Width; x += step)
        {
            Color first = baseline.GetPixel(x, y), second = result.GetPixel(x, y);
            Accumulate(Luminance(first.R, first.G, first.B), Luminance(second.R, second.G, second.B),
                ref delta, ref samples, ref strong, ref weakened);
        }
        return Equivalent(delta, samples, strong, weakened);
    }

    private static int BytesPerPixel(PixelFormat format) => format switch
    {
        PixelFormat.Format24bppRgb => 3,
        PixelFormat.Format32bppArgb or PixelFormat.Format32bppRgb => 4,
        _ => 0
    };

    private static int Luminance(int r, int g, int b) => (r * 30 + g * 59 + b * 11) / 100;
    private static void Accumulate(int a, int b, ref long delta, ref long samples, ref long strong, ref long weakened)
    {
        delta += Math.Abs(a - b);
        samples++;
        if (a < 88)
        {
            strong++;
            if (b > 135) weakened++;
        }
    }

    private static bool Equivalent(long delta, long samples, long strong, long weakened) =>
        samples > 0 && delta <= samples * 20 && weakened * 10 <= Math.Max(20, strong);

    private static ReductionCause? Verify(Stream scratch, List<(double Width, double Height)> sizes,
        List<byte[]> expected, bool signed, ReductionTrace attempts, int edge, out int index)
    {
        index = 0;
        scratch.Position = 0;
        using var test = Pig.Open(scratch, UglyToad.PdfPig.ParsingOptions.LenientParsingOff);
        if (test.NumberOfPages != sizes.Count) return ReductionCause.VisualPageCount;
        if (signed && test.Information.Title != SignedTitle) return ReductionCause.VisualUnsignedMark;
        for (index = 1; index <= sizes.Count; index++)
        {
            var page = test.GetPage(index);
            var (width, height) = sizes[index - 1];
            if (Math.Abs(page.Width - width) >= .1 || Math.Abs(page.Height - height) >= .1 || page.Rotation.Value != 0)
                return ReductionCause.VisualGeometry;
            var images = page.GetImages().Take(2).ToArray();
            if (images.Length != 1) return ReductionCause.VisualImage;
            var image = images[0];
            var rect = image.BoundingBox;
            var bounds = new PdfRectangle(0, 0, width, height);
            if (Math.Abs(rect.Left - bounds.Left) >= .1 || Math.Abs(rect.Bottom - bounds.Bottom) >= .1 ||
                Math.Abs(rect.Right - bounds.Right) >= .1 || Math.Abs(rect.Top - bounds.Top) >= .1)
                return ReductionCause.VisualGeometry;
            // No watermark, extra letters or reduced page area is permitted.
            if (page.Letters.Any()) return ReductionCause.VisualGeometry;
            if (!SHA256.HashData(image.RawBytes).AsSpan().SequenceEqual(expected[index - 1]))
                return ReductionCause.VisualImage;
            attempts.Progress(new(ReductionPhase.Validating, index, sizes.Count, edge));
        }
        return null;
    }

    private sealed class VisualRejectedException(ReductionCause cause) : IOException
    {
        internal ReductionCause Cause { get; } = cause;
    }
}

