using System.Buffers.Binary;
using System.Drawing.Imaging;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace UniFiles;

internal static class InputConversion
{
    public static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant();

    public static bool Supports(string path) => Extension(path) is ".pdf" or ".jpg" or ".jpeg" or ".png";

    public static void Export(string source, string output)
    {
        switch (Extension(source))
        {
            case ".docx":
                WordPdf.Export(source, output);
                break;
            case ".jpg":
            case ".jpeg":
            case ".png":
                ExportImage(source, output);
                break;
            default:
                throw new InvalidDataException("Formato não compatível.");
        }
    }

    private static void ExportImage(string source, string output)
    {
        using var input = File.OpenRead(source);
        var expected = Extension(source) == ".png" ? ImageFormat.Png : ImageFormat.Jpeg;
        CheckImageDimensions(input, expected == ImageFormat.Png);
        input.Position = 0;
        int pngOrientation = expected == ImageFormat.Png ? ReadPngOrientation(input) : 1;
        input.Position = 0;
        using var image = Image.FromStream(input, useEmbeddedColorManagement: true, validateImageData: true);
        if (!image.RawFormat.Equals(expected))
            throw new InvalidDataException("O conteúdo da imagem não corresponde à extensão do arquivo.");

        ApplyCameraOrientation(image, expected == ImageFormat.Png ? pngOrientation : ReadJpegOrientation(image));
        using var rgb = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(rgb))
        {
            graphics.Clear(Color.White);
            graphics.DrawImage(image, 0, 0, rgb.Width, rgb.Height);
        }

        using var pixels = new MemoryStream();
        rgb.Save(pixels, ImageFormat.Png);
        pixels.Position = 0;

        var pdf = new PdfDocumentBuilder();
        var page = pdf.AddPage(PageSize.A4, isPortrait: rgb.Width <= rgb.Height);
        const double margin = 24;
        var scale = Math.Min((page.PageSize.Width - 2 * margin) / rgb.Width,
                             (page.PageSize.Height - 2 * margin) / rgb.Height);
        var width = rgb.Width * scale;
        var height = rgb.Height * scale;
        var left = (page.PageSize.Width - width) / 2;
        var bottom = (page.PageSize.Height - height) / 2;
        page.AddPng(pixels, new PdfRectangle(left, bottom, left + width, bottom + height));
        File.WriteAllBytes(output, pdf.Build());
    }

    private static void CheckImageDimensions(Stream input, bool png)
    {
        const long MaxPixels = 24_000_000;
        int width = 0, height = 0;
        if (png)
        {
            Span<byte> header = stackalloc byte[24];
            input.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt64BigEndian(header) == 0x89504E470D0A1A0A && header[12..16].SequenceEqual("IHDR"u8))
            {
                width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
                height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
            }
        }
        else if (input.ReadByte() == 255 && input.ReadByte() == 216)
        {
            Span<byte> frame = stackalloc byte[5];
            while (input.Position < Math.Min(input.Length - 4, 512 * 1024) && input.ReadByte() == 255)
            {
                int marker;
                do { marker = input.ReadByte(); } while (marker == 255);
                if (marker is < 0 or 0xDA or 0xD9) break;
                int length = input.ReadByte() * 256 + input.ReadByte();
                if (length < 2 || input.Position + length - 2 > input.Length) break;
                if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && length >= 8)
                {
                    input.ReadExactly(frame);
                    height = BinaryPrimitives.ReadUInt16BigEndian(frame[1..3]);
                    width = BinaryPrimitives.ReadUInt16BigEndian(frame[3..5]);
                    break;
                }
                input.Position += length - 2;
            }
        }
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
            throw new InvalidDataException("Formato inválido ou imagem acima de 24 megapixels.");
    }

    private static int ReadJpegOrientation(Image image)
    {
        const int orientationTag = 0x0112;
        if (!image.PropertyIdList.Contains(orientationTag))
            return 1;

        var value = image.GetPropertyItem(orientationTag)?.Value;
        return value is { Length: >= 2 } ? (value[0] == 0 ? value[1] : value[0]) : 1;
    }

    private static int ReadPngOrientation(Stream png)
    {
        Span<byte> header = stackalloc byte[8];
        if (png.Length < header.Length)
            return 1;
        png.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt64BigEndian(header) != 0x89504E470D0A1A0A)
            return 1;

        while (png.Length - png.Position >= 12)
        {
            png.ReadExactly(header);
            uint size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size > png.Length - png.Position - 4 || header[4..].SequenceEqual("IEND"u8))
                break;
            if (header[4..].SequenceEqual("eXIf"u8))
                return ReadExifOrientation(png, size);
            png.Position += size + 4L; // Skip chunk data and its CRC.
        }
        return 1;
    }

    private static int ReadExifOrientation(Stream stream, long size)
    {
        var start = stream.Position;
        Span<byte> entry = stackalloc byte[12];
        if (size < 8)
            return 1;
        stream.ReadExactly(entry[..8]);
        bool little = entry[..4].SequenceEqual("II\x2a\0"u8);
        if (!little && !entry[..4].SequenceEqual("MM\0\x2a"u8))
            return 1;

        uint offset = UInt32(entry[4..], little);
        if (offset < 8 || offset > size - 2)
            return 1;
        stream.Position = start + offset;
        stream.ReadExactly(entry[..2]);
        int count = UInt16(entry, little);
        for (int i = 0; i < count && start + size - stream.Position >= entry.Length; i++)
        {
            stream.ReadExactly(entry);
            if (UInt16(entry, little) == 0x0112 && UInt16(entry[2..], little) == 3 &&
                UInt32(entry[4..], little) == 1)
                return UInt16(entry[8..], little);
        }
        return 1;

        static ushort UInt16(ReadOnlySpan<byte> bytes, bool little) =>
            little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
        static uint UInt32(ReadOnlySpan<byte> bytes, bool little) =>
            little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static void ApplyCameraOrientation(Image image, int orientation)
    {
        var transform = orientation switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone
        };
        if (transform != RotateFlipType.RotateNoneFlipNone)
            image.RotateFlip(transform);
    }
}
