using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.IO.Compression;
using UniFiles;
using UglyToad.PdfPig;

if (args is ["--delete-on-close-probe", var scratchPath])
{
    using var scratch = new FileStream(scratchPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
        4096, FileOptions.DeleteOnClose);
    scratch.WriteByte(123);
    scratch.Flush();
    Console.WriteLine("READY");
    await Task.Delay(TimeSpan.FromSeconds(20));
    return;
}
if (args is ["--reduction-ui-fixtures", var fixtureDirectory])
{
    Version04.Fixture(fixtureDirectory, "campo-vazio.pdf", Version04.Form.EmptySignature, noise: true, dangling: true);
    Version04.Fixture(fixtureDirectory, "assinado.pdf", Version04.Form.Signed, noise: true, inkAnnotation: true, embeddedFile: true);
    return;
}

var temp = Directory.CreateTempSubdirectory("UniFiles-test-").FullName;
try
{
    var fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
    foreach (var fixture in Directory.GetFiles(fixtures))
        File.Copy(fixture, Path.Combine(temp, Path.GetFileName(fixture)));
    var a = Path.Combine(temp, "A.pdf");
    var b = Path.Combine(temp, "B.pdf");
    if (args.Contains("--reduction-only")) { Version04.Run(temp); return; }
    if (args.Contains("--engineering-only")) { Engineering05.Run(temp); return; }
    if (args.Contains("--visual-repro")) { VisualRegression.Reproduce(temp); return; }
    if (args.Contains("--visual-only")) { VisualRegression.Run(temp); return; }
    var output = Path.Combine(temp, "saída com espaço.pdf");
    var aBytes = File.ReadAllBytes(a);
    var bBytes = File.ReadAllBytes(b);
    Check(PdfMerge.Save([b, a], output) == 3, "page count");
    using (var pdf = PdfDocument.Open(output))
    {
        var pages = pdf.GetPages().ToArray();
        Check(pages.Select(p => p.Text).SequenceEqual(["charlie", "alpha", "bravo"]), "page order and searchable text");
        Check(pages[0].Width > pages[0].Height && pages[1].Width < pages[1].Height, "page orientations");
    }
    var saved = File.ReadAllBytes(output);
    Reject<IOException>(() => PdfMerge.Save([a, b], output));
    Check(saved.SequenceEqual(File.ReadAllBytes(output)), "existing output preserved");
    Reject<IOException>(() => PdfMerge.Save([a, b], a));
    Check(aBytes.SequenceEqual(File.ReadAllBytes(a)) && bBytes.SequenceEqual(File.ReadAllBytes(b)), "inputs preserved");

    var other = Path.Combine(temp, "other.pdf");
    File.WriteAllText(Path.Combine(temp, "broken.pdf"), "invalid PDF");
    foreach (var name in new[] { "missing.pdf", "broken.pdf", "locked.pdf", "form.pdf" })
    {
        var error = Reject<PdfInputException>(() => PdfMerge.Save([b, Path.Combine(temp, name)], other));
        Check(error.InputPath == Path.Combine(temp, name) && error.Message.Contains(name) && !File.Exists(other), $"identified {name} and left no output");
    }
    Reject<ArgumentException>(() => PdfMerge.Save([], other));
    Reject<IOException>(() => PdfMerge.Save([a, b], Path.Combine(temp, "other.txt")));
    Check(!Directory.EnumerateFiles(temp, "*.tmp").Any(), "temporary files cleaned up");
    Check(PdfMerge.Save([a, b], other) == 3, "retry after failure");

    var singlePdf = Path.Combine(temp, "single.pdf");
    Check(PdfMerge.Save([a], singlePdf) == 2 && aBytes.SequenceEqual(File.ReadAllBytes(singlePdf)), "single PDF copied after validation");
    TestConversions(temp, a, b);
    Version03.Run(temp, a, b);
    Version04.Run(temp);
    Engineering05.Run(temp);
    VisualRegression.Run(temp);
    UpdateRegression.Run(temp);
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    Environment.ExitCode = 1;
}
finally
{
    Directory.Delete(temp, recursive: true);
}

static void TestConversions(string temp, string a, string b)
{
    var png = Path.Combine(temp, "art.png");
    var jpeg = Path.Combine(temp, "camera.jpeg");
    byte[] tiff = [73, 73, 42, 0, 8, 0, 0, 0,
                   1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
    using (var art = new Bitmap(120, 60))
    {
        using (var canvas = Graphics.FromImage(art))
        {
            canvas.Clear(Color.White);
            canvas.FillRectangle(Brushes.Red, 0, 0, 60, 60);
        }
        art.Save(png, ImageFormat.Png);
        using var photo = new MemoryStream();
        art.Save(photo, ImageFormat.Jpeg);
        var bytes = photo.ToArray();
        // APP1/EXIF with orientation 6 (90 degrees clockwise), followed by the original JPEG.
        byte[] exif = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. tiff];
        File.WriteAllBytes(jpeg, [.. bytes[..2], .. exif, .. bytes[2..]]);
    }
    var pngBytes = File.ReadAllBytes(png);
    var pngPdf = Path.Combine(temp, "art.pdf");
    Check(PdfMerge.Save([png], pngPdf) == 1 && pngBytes.SequenceEqual(File.ReadAllBytes(png)), "single PNG and original preserved");
    using (var pdf = PdfDocument.Open(pngPdf))
        CheckImage(pdf.GetPage(1), 120, 60);

    var jpgPdf = Path.Combine(temp, "camera.pdf");
    Check(PdfMerge.Save([jpeg], jpgPdf) == 1, "single JPEG with camera orientation");
    using (var pdf = PdfDocument.Open(jpgPdf))
        CheckImage(pdf.GetPage(1), 60, 120);

    var cameraPng = Path.Combine(temp, "camera.png");
    var cameraPngPdf = Path.Combine(temp, "camera-png.pdf");
    byte[] chunk = [0, 0, 0, (byte)tiff.Length, .. "eXIf"u8, .. tiff, 0, 0, 0, 0];
    uint crc = uint.MaxValue;
    foreach (byte value in chunk.AsSpan(4, 4 + tiff.Length))
    {
        crc ^= value;
        for (int bit = 0; bit < 8; bit++)
            crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0);
    }
    BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), ~crc);
    const int afterIhdr = 33;
    File.WriteAllBytes(cameraPng, [.. pngBytes[..afterIhdr], .. chunk, .. pngBytes[afterIhdr..]]);
    Check(PdfMerge.Save([cameraPng], cameraPngPdf) == 1, "single PNG with camera orientation");
    using (var pdf = PdfDocument.Open(cameraPngPdf))
        CheckImage(pdf.GetPage(1), 60, 120);

    var conversionDirectories = ConversionDirectories();
    var result = Path.Combine(temp, "mixed.pdf");
    var error = Reject<PdfInputException>(() => PdfMerge.Save([png, Path.Combine(temp, "locked.pdf")], result));
    Check(Path.GetFileName(error.InputPath) == "locked.pdf" && !File.Exists(result) &&
          conversionDirectories.SetEquals(ConversionDirectories()), "mixed failure identifies original and cleans converted files");

    var docx = Path.Combine(temp, "synthetic.docx");
    CreateDocx(docx);
    var docxBytes = File.ReadAllBytes(docx);
    Check(!InputConversion.Supports(docx), "DOCX is not advertised as a supported format");
    var unavailable = Reject<PdfInputException>(() => PdfMerge.SaveAsync([docx], result).GetAwaiter().GetResult());
    Check(unavailable.Message.Contains(WordPdf.Unavailable) && !File.Exists(result) &&
          docxBytes.SequenceEqual(File.ReadAllBytes(docx)) &&
          conversionDirectories.SetEquals(ConversionDirectories()), "DOCX is disabled, original preserved and no output or temporary files left");
    var directOutput = Path.Combine(temp, "disabled-word.pdf");
    Reject<InvalidOperationException>(() => WordPdf.Export(docx, directOutput));
    Check(!File.Exists(directOutput), "direct DOCX conversion is disabled before creating output");
    Check(PdfMerge.Save([b, png, a], result) == 4, "mixed PDF and image without Word");
    Check(conversionDirectories.SetEquals(ConversionDirectories()), "conversion files cleaned after success");
}

static HashSet<string> ConversionDirectories() =>
    Directory.EnumerateDirectories(Path.GetTempPath(), "UniFiles-*")
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

static void CheckImage(UglyToad.PdfPig.Content.Page page, int width, int height)
{
    var image = page.GetImages().Single();
    var bounds = image.BoundingBox;
    Check(image.WidthInSamples == width && image.HeightInSamples == height &&
          Math.Abs(bounds.Width / bounds.Height - (double)width / height) < 0.01 &&
          bounds.Left > 0 && bounds.Bottom > 0 && bounds.Right < page.Width && bounds.Top < page.Height &&
          (page.Width > page.Height) == (width > height), "image orientation, proportions and uncropped placement");
    Check(image.TryGetPng(out var png), "image included in PDF");
    using var stream = new MemoryStream(png!);
    using var pixels = new Bitmap(stream);
    var red = pixels.GetPixel(width / 4, height / 4);
    var white = pixels.GetPixel(3 * width / 4, 3 * height / 4);
    Check(red.R > 200 && red.G < 50 && red.B < 50 && white.R > 200 && white.G > 200 && white.B > 200, "image colors retained");
}

static void CreateDocx(string file)
{
    using var package = ZipFile.Open(file, ZipArchiveMode.Create);
    Add("[Content_Types].xml", """
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
          <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
        </Types>
        """);
    Add("_rels/.rels", """
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
        </Relationships>
        """);
    Add("word/document.xml", """
        <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
          <w:body><w:p><w:r><w:t>DeltaWord</w:t></w:r></w:p><w:sectPr><w:pgSz w:w="11906" w:h="16838"/></w:sectPr></w:body>
        </w:document>
        """);

    void Add(string name, string text)
    {
        using var writer = new StreamWriter(package.CreateEntry(name).Open());
        writer.Write(text);
    }
}

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"PASS {name}");
}

static T Reject<T>(Action act) where T : Exception
{
    try { act(); }
    catch (T error) { return error; }
    throw new Exception($"Expected {typeof(T).Name}");
}


