using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UniFiles;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using Windows.Storage;

internal static class Engineering05
{
    private const int Width = 2400, Height = 1350;
    private static readonly ReductionOptions Sed = new(ReductionOptions.SedTarget, ImageQuality.Balanced, Sed: true);
    // QR payload "hello", UTF-8, EC H, mask 3, published ZXing EncoderTestCase vector.
    private static readonly string[] Qr =
    [
        "111111100000001111111", "100000100010101000001", "101110100101001011101",
        "101110100110101011101", "101110101010101011101", "100000100001010000001",
        "111111101010101111111", "000000001110000000000", "001100111100011010000",
        "001110000011000101110", "010101110101000001111", "110010011001111010110",
        "000010111100000100100", "000000001111001110001", "111111101110101100100",
        "100000100010011111101", "101110100100001100000", "101110101110100110000",
        "101110101100010010000", "100000100001101010110", "111111100101110110000"
    ];
    private static readonly int[] Code39 = [0x094, 0x109, 0x121, 0x094];

    internal static void Run(string root)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "engenharia-05")).FullName;
        foreach (int mb in new[] { 10, 20, 50, 100 })
        {
            string name = $"administrativo-{mb}MB";
            string source = Path.Combine(folder, name + ".pdf");
            var kinds = Corpus(source, mb / 10, mb * 1_000_000L);
            string before = Hash(source);
            var clock = Stopwatch.StartNew();
            var result = PdfReduction.RunAsync(source, Path.Combine(folder, name + "-novo.pdf"), Sed).GetAwaiter().GetResult();
            if (mb == 10)
            {
                Check(result.Status == ReductionStatus.AlreadyWithinMaximum && result.Output == null && before == Hash(source),
                    "original de exatamente 10 MB já atende ao máximo SED, sem reescrita");
                // Keep the prior 10 MB compression/visual benchmark with an explicitly smaller limit.
                clock.Restart();
                result = PdfReduction.RunAsync(source, Path.Combine(folder, name + "-novo.pdf"),
                    new(9_500_000, ImageQuality.Balanced)).GetAwaiter().GetResult();
            }
            Report(name, $"UniFiles {UpdateManifest.CurrentVersion}", source, result.Output, result.Status.ToString(), clock.ElapsedMilliseconds);
            Check(result.Saved && result.Candidate <= ReductionOptions.SedMaximum && result.Original == mb * 1_000_000L,
                $"compactação para entrada de exatamente {mb} MB");
            using (var pdf = PdfDocument.Open(result.Output!, ParsingOptions.LenientParsingOff))
            {
                Check(pdf.NumberOfPages == kinds && pdf.GetPages().Select((p, i) =>
                    p.Text == $"OCR SINTETICO {i + 1}" && p.Width == 720 && p.Height == 405 &&
                    p.GetImages().Count() == 1).All(x => x), $"OCR e dimensões por página, {mb} MB");
            }
            using (var original = Render(source))
            using (var candidate = Render(result.Output!))
            {
                Check(original.Size == candidate.Size && VisualDelta(original, candidate) < 0.12,
                    $"comparação visual dos textos pequenos, carimbo e tabela, {mb} MB");
                Check(Symbols(original) && Symbols(candidate), $"centros dos módulos QR e barras Code 39 preservados, {mb} MB");
                if (mb == 100 && Environment.GetEnvironmentVariable("UNIFILES_V05_ARTIFACTS") is { Length: > 0 } artifacts)
                {
                    using var pair = new Bitmap(original.Width + candidate.Width, original.Height);
                    using var graphics = Graphics.FromImage(pair);
                    graphics.DrawImageUnscaled(original, 0, 0);
                    graphics.DrawImageUnscaled(candidate, original.Width, 0);
                    pair.Save(Path.Combine(artifacts, "administrativo-100MB.png"), ImageFormat.Png);
                }
            }
            CompareBaseline(folder, name, source);
            Check(before == Hash(source), $"SHA-256 do original de {mb} MB");
        }

        string mono = Path.Combine(folder, "monocromatico.pdf");
        Corpus(mono, 1, 1_000_000, monochrome: true);
        var monoResult = PdfReduction.RunAsync(mono, Path.Combine(folder, "mono-novo.pdf"), new(150_000, ImageQuality.Lossless)).GetAwaiter().GetResult();
        Check(monoResult.Saved, "imagem de um bit em PDF monocromático compactada sem perdas");
        using (var a = Render(mono))
        using (var b = Render(monoResult.Output!))
            Check(VisualDelta(a, b) == 0 && Symbols(b), "pixel a pixel idêntico e códigos preservados no monocromático");
        var compact = PdfReduction.RunAsync(monoResult.Output!, Path.Combine(folder, "ja-compacto.pdf"), Sed).GetAwaiter().GetResult();
        Check(compact.Status == ReductionStatus.AlreadyWithinTarget, "PDF já compactado mantém cópia existente");

        // Exercise the long-document sampling path independently of structural compression.
        string longScan = Path.Combine(folder, "visual-24-paginas.pdf");
        Corpus(longScan, 24, 12_000_000, monochrome: true);
        string longHash = Hash(longScan);
        var progressEvents = new List<ReductionProgress>();
        var trace = new ReductionTrace(progress: value => progressEvents.Add(value));
        using (var input = File.OpenRead(longScan))
        using (var output = new MemoryStream())
        {
            var elapsed = Stopwatch.StartNew();
            long? visualBytes = PdfVisualCopy.TryWrite(input, output, input.Length,
                ReductionOptions.SedTarget, ReductionOptions.SedMaximum, [], 24, false, trace);
            Console.WriteLine($"BENCH visual-24-paginas {elapsed.ElapsedMilliseconds} ms, {visualBytes} bytes");
            Check(visualBytes is > 0 and <= ReductionOptions.SedMaximum && output.Length == visualBytes &&
                trace.Items.Any(a => a.Cause == ReductionCause.AdaptiveProfile),
                "amostragem adaptativa em documento sintético de 24 páginas respeita o máximo");
            output.Position = 0;
            using var rendered = PdfDocument.Open(output, ParsingOptions.LenientParsingOff);
            Check(rendered.NumberOfPages == 24 && rendered.GetPages().All(page => !page.Letters.Any() && page.GetImages().Count() == 1) &&
                progressEvents.Any(p => p.Phase == ReductionPhase.Sampling && p.Done == p.Total) &&
                progressEvents.Any(p => p.Phase == ReductionPhase.Validating && p.Done == 24 && p.Total == 24),
                "documento longo mantém páginas sem marca e reporta progresso de amostragem e validação");
        }
        Check(longHash == Hash(longScan), "original do documento longo permanece intacto");

        string grey = Path.Combine(folder, "entre-alvo-e-maximo.pdf");
        Minimal(grey, attachmentBytes: 9_700_000);
        var accepted = PdfReduction.RunAsync(grey, Path.Combine(folder, "margem-sed.pdf"), Sed).GetAwaiter().GetResult();
        Report("entre-alvo-e-maximo", $"UniFiles {UpdateManifest.CurrentVersion}", grey, accepted.Output, accepted.Status.ToString(), 0);
        Check(accepted.Status == ReductionStatus.SavedWithinMaximum && accepted.Candidate is > 9_500_000 and <= 10_000_000,
            "resultado na margem é aceito e classificado à parte");
        Check(PdfReduction.RunAsync(accepted.Output!, Path.Combine(folder, "margem-existente.pdf"), Sed)
            .GetAwaiter().GetResult().Status == ReductionStatus.AlreadyWithinMaximum, "original na margem é utilizável como está");
        var insufficient = PdfReduction.RunAsync(grey, Path.Combine(folder, "meta-rigida.pdf"),
            new(9_500_000, ImageQuality.Balanced)).GetAwaiter().GetResult();
        Check(insufficient.Status == ReductionStatus.TargetUnavailable, "meta personalizada continua rígida");

        string hybrid = Path.Combine(folder, "xref-hibrida.pdf");
        Minimal(hybrid, hybrid: true);
        var hybridResult = PdfReduction.RunAsync(hybrid, Path.Combine(folder, "hibrida-nova.pdf"), new(60_000, ImageQuality.Lossless)).GetAwaiter().GetResult();
        Console.WriteLine($"INFO xref híbrida {hybridResult.Status} {hybridResult.Candidate}");
        Check(hybridResult.Saved, "xref híbrida com objeto compactado preservada");
        using (var pdf = PdfDocument.Open(hybridResult.Output!))
        {
            var objects = ReductionWorker.ReadObjects(pdf);
            var extra = (DictionaryToken)objects[new IndirectReference(16, 0)].Data;
            Check(extra.Data["Value"] is StringToken { Data: "OBJETO COMPRIMIDO" }, "valor referenciado na xref híbrida permanece acessível");
        }

        var unsafePdf = Path.Combine(folder, "acao-inerte.pdf");
        Minimal(unsafePdf, externalAction: true);
        var denied = PdfReduction.RunAsync(unsafePdf, Path.Combine(folder, "acao-copia.pdf"), Sed with { AllowVisualCopy = true })
            .GetAwaiter().GetResult();
        Check(denied.Status == ReductionStatus.ActiveContent && denied.Output == null, "ação automática externa inerte bloqueada mesmo com autorização visual");
        CheckThrows<PdfInputException>(() => PdfMerge.Save([unsafePdf], Path.Combine(folder, "acao-uniao.pdf")),
            "união também bloqueia ações automáticas externas");
        CheckThrows<IOException>(() => PdfReduction.LocalPath(@"\\127.0.0.1\invalid\example.pdf", false),
            "UNC recusado antes de acessar a origem");
        CheckThrows<IOException>(() => PdfReduction.LocalPath(mono + ":dados", false), "fluxo alternativo NTFS recusado");

        var disk = PdfReduction.RunAsync(mono, Path.Combine(folder, "inexistente", "novo.pdf"), Sed).GetAwaiter().GetResult();
        Check(disk.Status == ReductionStatus.Destination, "falha de destino detectada sem criar cópia parcial");
        using (var bounded = new BoundedOutput(new MemoryStream(), 3))
            CheckThrows<OutputSizeException>(() => bounded.Write(new byte[4]), "limite de escrita interrompe antes de exceder a cota");
        Check(!Directory.EnumerateFiles(folder, "*.tmp").Any(), "nenhum temporário após operações de engenharia");
        DocxGate(folder);
        VerifyDeleteOnClose(folder);
    }

    private static int Corpus(string path, int pages, long desired, bool monochrome = false)
    {
        using var file = File.Create(path);
        var writer = new SyntheticPdf(file);
        writer.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        var kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{4 + 3 * i} 0 R"));
        writer.Object(2, $"<< /Type /Pages /Kids [{kids}] /Count {pages} >>");
        writer.Object(3, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (int i = 0; i < pages; i++)
        {
            int page = 4 + 3 * i;
            writer.Object(page, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 720 405] /Contents {page + 1} 0 R " +
                $"/Resources << /Font << /F1 3 0 R >> /XObject << /Im0 {page + 2} 0 R >> >> >>");
            writer.Stream(page + 1, "", Encoding.ASCII.GetBytes(
                $"q 720 0 0 405 0 0 cm /Im0 Do Q BT /F1 8 Tf 3 Tr 50 360 Td (OCR SINTETICO {i + 1}) Tj ET\n"));
            writer.Stream(page + 2, $"/Type /XObject /Subtype /Image /Width {Width} /Height {Height} " +
                (monochrome ? "/ColorSpace /DeviceGray /BitsPerComponent 1" : "/ColorSpace /DeviceRGB /BitsPerComponent 8"),
                Scene(i, monochrome));
        }
        writer.Padding(desired);
        writer.Complete();
        return pages;
    }

    private static byte[] Scene(int page, bool mono)
    {
        using var mask = new Bitmap(Width, Height);
        using (var g = Graphics.FromImage(mask))
        using (var title = new Font("Segoe UI", 52, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var text = new Font("Segoe UI", 23, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var miniature = new Font("Segoe UI", 15, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var signature = new Pen(Color.Navy, 5))
        using (var red = new Pen(Color.Firebrick, 7))
        {
            g.Clear(Color.White);
            g.DrawString($"FORMULÁRIO ADMINISTRATIVO SINTÉTICO · {page + 1}", title, Brushes.Black, 120, 100);
            for (int row = 0; row < 18; row++)
            {
                int y = 270 + row * 33;
                g.DrawRectangle(Pens.Black, 140, y, 1450, 33);
                g.DrawLine(Pens.Black, 430, y, 430, y + 33);
                g.DrawString($"Código {row + 1:000}", text, Brushes.Black, 150, y + 1);
                g.DrawString("Conferência, matrícula fictícia e instruções de uso", miniature, Brushes.Black, 460, y + 7);
            }
            g.DrawRectangle(red, 1780, 830, 390, 90);
            g.DrawString("AMOSTRA SINTÉTICA", text, Brushes.Firebrick, 1830, 857);
            g.DrawBeziers(signature, [new(200,1115), new(355,920), new(185,1080), new(550,1040),
                new(630,990), new(545,1120), new(777,1075)]);
            for (int y = 0; y < 21; y++)
            for (int x = 0; x < 21; x++)
                if (Qr[y][x] == '1') g.FillRectangle(Brushes.Black, 1820 + x * 13, 270 + y * 13, 13, 13);
            int left = 1740;
            foreach (int symbol in Code39)
            {
                for (int i = 0; i < 9; i++)
                {
                    int width = ((symbol >> (8 - i)) & 1) == 0 ? 8 : 20;
                    if (i % 2 == 0) g.FillRectangle(Brushes.Black, left, 650, width, 85);
                    left += width;
                }
                left += 8;
            }
        }
        var buffer = new byte[mono ? Width * Height / 8 : Width * Height * 3];
        var random = new Random(118421 + page);
        var noise = new byte[Width];
        var rowBytes = new byte[Width * 4];
        var bits = mask.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < Height; y++)
            {
                random.NextBytes(noise);
                Marshal.Copy(bits.Scan0 + y * bits.Stride, rowBytes, 0, rowBytes.Length);
                for (int x = 0; x < Width; x++)
                {
                    int index = y * Width + x;
                    int color = x * 4;
                    if (mono)
                    {
                        if (rowBytes[color + 1] >= 128) buffer[index / 8] |= (byte)(128 >> (index % 8));
                    }
                    else
                    {
                        for (int channel = 0; channel < 3; channel++)
                            buffer[index * 3 + channel] = (byte)(rowBytes[color + 2 - channel] * (220 + noise[x] % 36) / 255);
                    }
                }
            }
        }
        finally { mask.UnlockBits(bits); }
        return buffer;
    }

    private static bool Symbols(Bitmap bitmap)
    {
        bool Black(double x, double y) => bitmap.GetPixel((int)(x * bitmap.Width / Width),
            (int)(y * bitmap.Height / Height)).GetBrightness() < 0.48;
        for (int y = 0; y < 21; y++)
        for (int x = 0; x < 21; x++)
            if (Black(1826.5 + 13 * x, 276.5 + 13 * y) != (Qr[y][x] == '1')) return false;
        double left = 1740;
        foreach (int symbol in Code39)
        {
            for (int i = 0; i < 9; i++)
            {
                int width = ((symbol >> (8 - i)) & 1) == 0 ? 8 : 20;
                if (Black(left + width / 2d, 692) != (i % 2 == 0)) return false;
                left += width;
            }
            left += 8;
        }
        return true;
    }

    private static void Minimal(string path, int attachmentBytes = 0, bool hybrid = false, bool externalAction = false)
    {
        using var file = File.Create(path);
        var writer = new SyntheticPdf(file);
        string extra = (attachmentBytes == 0 ? "" : " /Names << /EmbeddedFiles << /Names [(fixture.bin) 6 0 R] >> >>") +
            (hybrid ? " /Supplement 16 0 R" : "") +
            (externalAction ? " /OpenAction << /S /URI /URI (https://example.invalid/unifiles-synthetic) >>" : "");
        writer.Object(1, $"<< /Type /Catalog /Pages 2 0 R {extra} >>");
        writer.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        writer.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 400] /Contents 4 0 R /Resources << >> >>");
        writer.Stream(4, "", Encoding.ASCII.GetBytes("0.2 0.4 0.5 rg 50 50 200 200 re f\n" + new string(' ', 600_000)));
        if (attachmentBytes > 0)
        {
            writer.Object(6, "<< /Type /Filespec /F (fixture.bin) /EF << /F 7 0 R >> >>");
            var bytes = new byte[attachmentBytes];
            new Random(9938).NextBytes(bytes);
            using var zipped = new MemoryStream();
            using (var zip = new ZLibStream(zipped, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(bytes);
            writer.Stream(7, "/Type /EmbeddedFile /Filter /FlateDecode", zipped.ToArray());
        }
        long? supplemental = null;
        if (hybrid)
        {
            writer.Stream(15, "/Type /ObjStm /N 1 /First 5", "16 0 << /Value (OBJETO COMPRIMIDO) >>"u8.ToArray());
            supplemental = file.Position;
            writer.Stream(17, "/Type /XRef /W [1 4 2] /Index [16 1] /Size 18 /Root 1 0 R", [2, 0, 0, 0, 15, 0, 0]);
        }
        writer.Complete(supplemental);
    }

    private sealed class SyntheticPdf
    {
        private readonly FileStream output;
        private readonly SortedDictionary<int, long> offsets = new();
        internal SyntheticPdf(FileStream output)
        {
            this.output = output;
            Text("%PDF-1.7\n");
        }
        internal void Object(int number, string value)
        {
            offsets[number] = output.Position;
            Text($"{number} 0 obj\n{value}\nendobj\n");
        }
        internal void Stream(int number, string attributes, byte[] bytes)
        {
            offsets[number] = output.Position;
            Text($"{number} 0 obj\n<< /Length {bytes.Length} {attributes} >>\nstream\n");
            output.Write(bytes);
            Text("\nendstream\nendobj\n");
        }
        internal void Padding(long size)
        {
            // The padding consists only of valid comments. Adjust exact final size with the fixed-width xref.
            using var tail = new MemoryStream();
            WriteTail(tail, output.Position);
            long gap = size - output.Position - tail.Length;
            int adjustedDigits = (output.Position + gap).ToString().Length - output.Position.ToString().Length;
            gap -= adjustedDigits;
            if (gap < 2) throw new InvalidDataException();
            byte[] block = Encoding.ASCII.GetBytes("%" + new string('p', 4094) + "\n");
            while (gap >= block.Length) { output.Write(block); gap -= block.Length; }
            if (gap > 1) Text("%" + new string('p', (int)gap - 2) + "\n");
            else if (gap == 1) Text("\n");
        }
        internal void Complete(long? supplemental = null) => WriteTail(output, output.Position, supplemental);
        private void WriteTail(Stream stream, long offset, long? supplemental = null)
        {
            void Write(string text) => stream.Write(Encoding.ASCII.GetBytes(text));
            Write("xref\n0 1\n0000000000 65535 f \n");
            foreach (var (id, position) in offsets)
                Write($"{id} 1\n{position:0000000000} 00000 n \n");
            Write($"trailer\n<< /Size {offsets.Keys.Max() + 1} /Root 1 0 R" +
                (supplemental.HasValue ? $" /XRefStm {supplemental}" : "") + $" >>\nstartxref\n{offset}\n%%EOF\n");
        }
        private void Text(string text) => output.Write(Encoding.ASCII.GetBytes(text));
    }

    private static void CompareBaseline(string folder, string sample, string source)
    {
        if (Environment.GetEnvironmentVariable("UNIFILES_V04_BASELINE") is { Length: > 0 } baseline)
        {
            string name = Path.Combine(folder, $".unifiles-reduce-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(name, []);
            var clock = Stopwatch.StartNew();
            var start = new ProcessStartInfo(baseline, "--reduce-worker")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
            };
            using var process = Process.Start(start)!;
            try
            {
                using (var writer = new BinaryWriter(process.StandardInput.BaseStream, Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(source); writer.Write(name); writer.Write(new FileInfo(source).Length);
                    writer.Write(ReductionOptions.SedTarget); writer.Write((byte)ImageQuality.Balanced);
                }
                process.StandardInput.Close();
                if (!process.WaitForExit(120_000)) { process.Kill(); process.WaitForExit(); Report(sample, "UniFiles 0.4", source, null, "timeout", clock.ElapsedMilliseconds); }
                else if (process.ExitCode == 0)
                {
                    using var reader = new BinaryReader(process.StandardOutput.BaseStream);
                    var status = (ReductionStatus)reader.ReadByte();
                    Report(sample, "UniFiles 0.4", source, status == ReductionStatus.Saved ? name : null, status.ToString(), clock.ElapsedMilliseconds);
                }
                else Report(sample, "UniFiles 0.4", source, null, $"exit-{process.ExitCode}", clock.ElapsedMilliseconds);
            }
            finally { File.Delete(name); }
        }
        if (Environment.GetEnvironmentVariable("UNIFILES_QPDF_BENCHMARK") is not { Length: > 0 } qpdf) return;
        foreach (bool jpeg in new[] { false, true })
        {
            string target = Path.Combine(folder, sample + "-qpdf.pdf");
            var start = new ProcessStartInfo(qpdf) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var flag in new[] { "--object-streams=generate", "--recompress-flate", "--compression-level=9" })
                start.ArgumentList.Add(flag);
            if (jpeg) { start.ArgumentList.Add("--optimize-images"); start.ArgumentList.Add("--jpeg-quality=78"); }
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(source); start.ArgumentList.Add(target);
            var clock = Stopwatch.StartNew();
            using var process = Process.Start(start)!;
            if (!process.WaitForExit(120_000)) { process.Kill(); process.WaitForExit(); }
            Report(sample, jpeg ? "QPDF 12.4.2 JPEG 78" : "QPDF 12.4.2 lossless", source,
                process.ExitCode == 0 ? target : null, $"exit-{process.ExitCode}", clock.ElapsedMilliseconds);
            File.Delete(target);
        }
    }

    private static void DocxGate(string folder)
    {
        string normal = Path.Combine(folder, "local.docx");
        using (var package = ZipFile.Open(normal, ZipArchiveMode.Create))
        {
            using var xml = new StreamWriter(package.CreateEntry("word/document.xml").Open());
            xml.Write("<root><text>Sintético</text></root>");
        }
        WordPdf.CheckLocalContent(normal);
        string external = Path.Combine(folder, "relacao-externa.docx");
        using (var package = ZipFile.Open(external, ZipArchiveMode.Create))
        {
            using var xml = new StreamWriter(package.CreateEntry("word/_rels/document.xml.rels").Open());
            xml.Write("<Relationships><Relationship Target='https://example.invalid/synthetic' TargetMode='External'/></Relationships>");
        }
        CheckThrows<InvalidDataException>(() => WordPdf.CheckLocalContent(external), "DOCX com relação externa bloqueado antes de iniciar Word");
        string dtd = Path.Combine(folder, "entidade.dtd.docx");
        using (var package = ZipFile.Open(dtd, ZipArchiveMode.Create))
        {
            using var xml = new StreamWriter(package.CreateEntry("word/document.xml").Open());
            xml.Write("<!DOCTYPE root [<!ENTITY x 'SINTETICO'>]><root>&x;</root>");
        }
        CheckThrows<System.Xml.XmlException>(() => WordPdf.CheckLocalContent(dtd), "DTD bloqueado na inspeção DOCX");
    }

    private static void VerifyDeleteOnClose(string folder)
    {
        string path = Path.Combine(folder, ".delete-probe.tmp");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Smoke.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        start.ArgumentList.Add("--delete-on-close-probe");
        start.ArgumentList.Add(path);
        using var probe = Process.Start(start)!;
        try
        {
            Check(probe.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult() == "READY",
                "temporário de teste aberto por processo descartável");
            probe.Kill();
            probe.WaitForExit();
            Check(!File.Exists(path), "Windows remove temporário DeleteOnClose após término forçado");
        }
        finally { if (!probe.HasExited) probe.Kill(); }
    }

    private static Bitmap Render(string path) => RenderAsync(path).GetAwaiter().GetResult();
    private static async Task<Bitmap> RenderAsync(string path)
    {
        var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        return await PageTab.Thumbnail(doc, 1, 1600);
    }

    private static double VisualDelta(Bitmap before, Bitmap after)
    {
        long delta = 0;
        for (int y = 1; y < before.Height; y += 3)
        for (int x = 1; x < before.Width; x += 3)
        {
            var a = before.GetPixel(x, y);
            var b = after.GetPixel(x, y);
            delta += Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
        }
        return delta * 9d / (before.Width * before.Height * 765L);
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static void Report(string sample, string tool, string source, string? output, string state, long elapsed) =>
        Console.WriteLine($"BENCH\t{sample}\t{tool}\t{new FileInfo(source).Length}\t{(output == null ? null : new FileInfo(output).Length)}\t{state}\t{elapsed}");
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }
    private static void CheckThrows<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { Check(true, message); return; }
        throw new Exception(message);
    }
}
