using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using UglyToad.PdfPig.Tokens;

namespace UniFiles;

internal static class ReductionImages
{
    private static readonly HashSet<string> SupportedKeys =
        ["Type", "Subtype", "Width", "Height", "BitsPerComponent", "ColorSpace", "Filter", "Length", "Interpolate"];

    internal static bool IsJpeg(StreamToken stream) =>
        stream.StreamDictionary.Data.GetValueOrDefault("Filter") is NameToken { Data: "DCTDecode" };

    internal static StreamToken? Reduce(StreamToken image, ImageQuality quality)
    {
        var d = image.StreamDictionary.Data;
        if (d.GetValueOrDefault("Subtype") is not NameToken { Data: "Image" } ||
            d.GetValueOrDefault("BitsPerComponent") is not NumericToken { Data: 8 } ||
            d.GetValueOrDefault("ColorSpace") is not NameToken { Data: "DeviceRGB" or "DeviceGray" } color ||
            d.GetValueOrDefault("Width") is not NumericToken width || d.GetValueOrDefault("Height") is not NumericToken height ||
            d.Keys.Any(key => !SupportedKeys.Contains(key))) return null;
        int w = width.Int, h = height.Int;
        if (w <= 0 || h <= 0 || w > 16_000 || h > 16_000 || (long)w * h > 20_000_000 || Math.Max(w,h) < 1000)
            return null;
        var filter = d.GetValueOrDefault("Filter");
        if (filter is not (null or NameToken { Data: "DCTDecode" or "FlateDecode" })) return null;

        bool jpeg = IsJpeg(image);
        bool gray = color.Data == "DeviceGray";
        using var input = jpeg ? new MemoryStream(image.Data.ToArray(), writable: false) : null;
        try
        {
            if (jpeg && !HasJpegSize(image.Data.Span, w, h, gray ? 1 : 3)) return null;
            int sampleCount = w * h * (gray ? 1 : 3);
            using var bitmap = jpeg ? new Bitmap(input!) :
                FromSamples(ReductionWorker.Decode(image, sampleCount), w, h, gray);
            if (bitmap == null || bitmap.Width != w || bitmap.Height != h) return null;

            var (maximum, jpegQuality) = quality switch
            {
                 ImageQuality.High => (3000d, 90L),
                 ImageQuality.Compact => (1750d, 70L),
                 _ => (2200d, 78L)
            };
            double scale = Math.Min(1, maximum / Math.Max(w,h));
            using var resized = new Bitmap(Math.Max(1,(int)Math.Round(w*scale)),
                Math.Max(1,(int)Math.Round(h*scale)), PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(resized))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(bitmap, new Rectangle(0,0,resized.Width,resized.Height), 0,0,w,h, GraphicsUnit.Pixel);
            }
            using var encoded = new MemoryStream();
            using var options = new EncoderParameters(1);
            options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, jpegQuality);
            resized.Save(encoded, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), options);
            return encoded.Length + 48 < image.Data.Length
                ? ReductionWorker.Replace(image, encoded.ToArray(), "DCTDecode", resized.Width, resized.Height)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or ReductionLimitException or InvalidDataException)
        {
            return null;
        }
    }

    // Check the JPEG dimensions before GDI+ can allocate pixels. ICC and EXIF can affect interpretation.
    private static bool HasJpegSize(ReadOnlySpan<byte> jpeg, int w, int h, int components)
    {
        if (!jpeg.StartsWith(new byte[] { 255, 216 })) return false;
        int offset = 2;
        bool sized = false;
        while (offset + 4 < jpeg.Length && jpeg[offset++] == 255)
        {
            while (offset < jpeg.Length && jpeg[offset] == 255) offset++;
            if (offset + 2 >= jpeg.Length) break;
            byte marker = jpeg[offset++];
            if (marker == 0xDA) return sized;
            if (marker is 0xE1 or 0xE2) return false;
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[offset..]);
            if (length < 2 || offset + length > jpeg.Length) return false;
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                if (length < 8 || jpeg[offset + 2] != 8 || jpeg[offset + 7] != components ||
                    BinaryPrimitives.ReadUInt16BigEndian(jpeg[(offset + 3)..]) != h ||
                    BinaryPrimitives.ReadUInt16BigEndian(jpeg[(offset + 5)..]) != w) return false;
                sized = true;
            }
            offset += length;
        }
        return false;
    }

    private static Bitmap? FromSamples(byte[] data, int w, int h, bool gray)
    {
        if (data.LongLength != (long)w*h*(gray ? 1 : 3)) return null;
        var bitmap = new Bitmap(w,h, PixelFormat.Format24bppRgb);
        var pixels = bitmap.LockBits(new Rectangle(0,0,w,h), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try
        {
            var row = new byte[w*3];
            int pos = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < row.Length; x += 3)
                {
                    byte red = data[pos++];
                    row[x+2] = red;
                    row[x+1] = gray ? red : data[pos++];
                    row[x] = gray ? red : data[pos++];
                }
                Marshal.Copy(row, 0, pixels.Scan0 + y*pixels.Stride, row.Length);
            }
        }
        finally { bitmap.UnlockBits(pixels); }
        return bitmap;
    }
}
