using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using UniFiles;
using Windows.Storage;

internal static class Version04
{
    private static readonly ReductionOptions Sed = new(ReductionOptions.SedTarget, ImageQuality.Balanced);

    internal static void Run(string temp)
    {
        var folder = Directory.CreateDirectory(Path.Combine(temp, "redução sintética")).FullName;
        var conventional = Fixture(folder, "Convencional.pdf", Form.None);
        var filled = Fixture(folder, "Formulário.pdf", Form.Text);
        var empty = Fixture(folder, "Campo vazio.pdf", Form.EmptySignature);
        var signed = Fixture(folder, "Assinado.pdf", Form.Signed);
        var xfa = Fixture(folder, "XFA.pdf", Form.Xfa);
        var scan = Fixture(folder, "Digitalizado grande.pdf", Form.None, true);
        var largeForm = Fixture(folder, "Formulário grande.pdf", Form.Text, true);
        var protectedPdf = Path.Combine(temp, "locked.pdf");
        var permissions = Path.Combine(folder, "Somente restrições.pdf");
        using (var secured = PdfSharp.Pdf.IO.PdfReader.Open(conventional, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify))
        {
            secured.SecuritySettings.OwnerPassword = "proprietario-sintetico";
            secured.SecuritySettings.PermitModifyDocument = false;
            secured.Save(permissions);
        }
        var corrupt = Path.Combine(folder, "Corrompido.pdf");
        File.WriteAllBytes(corrupt, File.ReadAllBytes(conventional)[..^150]);
        var originals = new[] { conventional, filled, empty, signed, xfa, scan, largeForm, protectedPdf, permissions, corrupt };
        var hashes = originals.ToDictionary(x => x, Hash);
        var outputs = Directory.CreateDirectory(Path.Combine(folder, "resultados")).FullName;

        var usual = RunOne(conventional, "convencional.pdf", new(30_000, ImageQuality.Balanced));
        Check(usual.Saved && usual.Candidate <= 30_000 && usual.Kind == PdfKind.Standard, "limite personalizado e PDF convencional");
        ValidatePages(conventional, usual.Output!);
        Check(RenderDifference(conventional, usual.Output!, 1) == 0 && RenderDifference(conventional, usual.Output!, 2) == 0,
            "PDF convencional visualmente idêntico em duas páginas");

        var form = RunOne(filled, "form.pdf", new(30_000, ImageQuality.Balanced));
        Check(form.Saved && form.Kind == PdfKind.AcroForm, "AcroForm preenchido compactado sem perdas");
        ValidateForm(filled, form.Output!, false);
        var unsigned = RunOne(empty, "vazio.pdf", new(30_000, ImageQuality.Balanced));
        Check(unsigned.Saved && unsigned.Kind == PdfKind.EmptySignature, "campo de assinatura vazio mantido");
        ValidateForm(empty, unsigned.Output!, true);

        Check(RunOne(signed, "assinado.pdf", Sed with { AllowVisualCopy = true }).Status == ReductionStatus.Signed,
            "assinatura CMS válida bloqueada mesmo com autorização visual");
        Check(RunOne(xfa, "xfa.pdf", Sed).Status == ReductionStatus.Xfa, "XFA bloqueado");
        Check(RunOne(protectedPdf, "protegido.pdf", Sed).Status == ReductionStatus.Protected, "PDF criptografado bloqueado");
        Check(RunOne(permissions, "restrições.pdf", Sed).Status == ReductionStatus.Protected,
            "PDF protegido por permissões bloqueado mesmo sem senha de abertura");
        Check(RunOne(corrupt, "corrompido.pdf", Sed).Status == ReductionStatus.Invalid, "PDF truncado rejeitado");
        var incremental = Path.Combine(folder, "revisado.pdf");
        AppendRevision(conventional, incremental);
        Check(RunOne(incremental, "revisado.pdf", new(30_000, ImageQuality.Balanced)).Status == ReductionStatus.Saved,
            "revisão incremental sem assinatura compactada");
        var updatedForm = Path.Combine(folder, "formulário-revisado.pdf");
        AppendRevision(filled, updatedForm, changeValue: true);
        var updatedResult = RunOne(updatedForm, "form-revisado.pdf", new(30_000, ImageQuality.Balanced));
        Check(updatedResult.Saved && updatedResult.Kind == PdfKind.AcroForm, "AcroForm com edição incremental compactado");
        using (var updated = PdfDocument.Open(updatedResult.Output!))
        {
            var fields = ReductionWorker.ReadObjects(updated);
            var widget = (DictionaryToken)fields[new UglyToad.PdfPig.Core.IndirectReference(7, 0)].Data;
            Check(widget.Data["V"] is StringToken { Data: "VALOR REVISTO" }, "último valor incremental preservado");
        }
        var historical = Path.Combine(folder, "assinado-revisado.pdf");
        AppendRevision(signed, historical, hideSignature: true);
        Check(RunOne(historical, "assinado-revisado.pdf", new(30_000, ImageQuality.Balanced, AllowVisualCopy: true)).Status ==
            ReductionStatus.Signed, "assinatura de revisão anterior detectada e protegida");

        var scanned = RunOne(scan, "digitalizado.pdf", Sed);
        Check(scanned.Original > 10_000_000 && scanned.Saved && scanned.Candidate <= ReductionOptions.SedTarget,
            "digitalização acima de 10 MB atende ao limite SED");
        ValidatePages(scan, scanned.Output!);
        double visual = RenderDifference(scan, scanned.Output!, 1);
        Check(visual is > 0 and < 0.18, $"digitalização renderizada preserva leitura e contraste (diferença relativa {visual:P2})");
        var balanced = RunOne(scan, "digitalizado-menor.pdf", new(2_500_000, ImageQuality.Balanced));
        Check(balanced.Saved && balanced.Candidate <= 2_500_000 && balanced.Candidate < scanned.Candidate,
            "etapa de imagem adicional entra em ação quando a alta qualidade fica acima da meta");
        Check(RenderDifference(scan, balanced.Output!, 1) < 0.18, "etapa equilibrada mantém a legibilidade visual");
        var losslessForm = RunOne(largeForm, "formulário-grande.pdf", Sed);
        Check(losslessForm.Original > 10_000_000 && losslessForm.Status == ReductionStatus.TargetUnavailable,
            "formulário acima do limite fica sem cópia se apenas a redução com perdas atingiria a meta");
        var visualForm = RunOne(largeForm, "formulário-visual.pdf", Sed with { AllowVisualCopy = true });
        Check(visualForm.Saved && visualForm.VisualCopy && visualForm.Candidate <= Sed.Target,
            "cópia visual de formulário só após autorização");
        using (var visualCopy = PdfDocument.Open(visualForm.Output!))
            Check(visualCopy.Information.Title == PdfVisualCopy.Title && !visualCopy.TryGetForm(out _) &&
                visualCopy.NumberOfPages == 2 && visualCopy.GetPage(1).Text.Length == 0 &&
                visualCopy.GetPage(2).Width > visualCopy.GetPage(2).Height, "cópia visual identificada, com páginas e orientação visual");
        Check(RunOne(conventional, "dentro.pdf", Sed).Status == ReductionStatus.AlreadyWithinTarget,
            "PDF que já atende ao SED não gera segunda cópia");
        Check(RunOne(conventional, "impossível.pdf", new(1, ImageQuality.Lossless)).Status == ReductionStatus.TargetUnavailable,
            "limite impossível informado sem gravar candidato");
        Check(PdfReduction.RunAsync(conventional, conventional, Sed).GetAwaiter().GetResult().Status ==
            ReductionStatus.Destination, "origem não pode ser escolhida como destino");
        Check(PdfReduction.RunAsync(conventional, usual.Output!, Sed).GetAwaiter().GetResult().Status ==
            ReductionStatus.Destination, "saída existente não é substituída");
        var oversized = Path.Combine(folder, "Acima do limite de entrada.pdf");
        using (var oversizedFile = File.Create(oversized)) oversizedFile.SetLength(ReductionOptions.MaxInput + 1);
        Check(RunOne(oversized, "acima-do-limite.pdf", Sed).Status == ReductionStatus.Limit,
            "entrada maior que 128 MiB é recusada");

        var batchFolder = Directory.CreateDirectory(Path.Combine(folder, "lote")).FullName;
        var collision = Path.Combine(batchFolder, "Convencional - reduzido.pdf");
        File.WriteAllText(collision, "sentinela");
        var batch = new List<Reduction>();
        PdfReduction.RunBatchAsync([conventional, corrupt, filled], batchFolder, new(30_000, ImageQuality.Balanced),
            (_, result) => batch.Add(result), CancellationToken.None).GetAwaiter().GetResult();
        Check(batch.Select(r => r.Status).SequenceEqual([ReductionStatus.Saved, ReductionStatus.Invalid, ReductionStatus.Saved])
            && Path.GetFileName(batch[0].Output) == "Convencional - reduzido (2).pdf"
            && File.ReadAllText(collision) == "sentinela", "lote continua após falha e preserva colisão");

        using var cancel = new CancellationTokenSource();
        batch.Clear();
        PdfReduction.RunBatchAsync([conventional, scan, filled], batchFolder, new(30_000, ImageQuality.Balanced),
            (index, result) => { batch.Add(result); if (index == 0) cancel.Cancel(); }, cancel.Token).GetAwaiter().GetResult();
        Check(batch.Select(r => r.Status).SequenceEqual([ReductionStatus.Saved, ReductionStatus.Cancelled, ReductionStatus.Cancelled])
            && File.Exists(batch[0].Output), "cancelar lote mantém cópia concluída e marca fila restante");

        Check(CancelActive(scan, outputs).GetAwaiter().GetResult().Status == ReductionStatus.Cancelled,
            "cancelamento durante compactação interrompe o worker");
        Check(hashes.All(p => p.Value == Hash(p.Key)), "SHA-256 de todos os originais preservado");
        Check(!Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories).Any(), "temporários limpos após sucesso, falha e cancelamento");

        if (Environment.GetEnvironmentVariable("UNIFILES_V04_ARTIFACTS") is { Length: > 0 } artifacts)
        {
            Directory.CreateDirectory(artifacts);
            SaveComparison(scan, scanned.Output!, 1, Path.Combine(artifacts, "digitalizado.png"));
            SaveComparison(filled, form.Output!, 1, Path.Combine(artifacts, "acroform.png"));
            SaveComparison(empty, unsigned.Output!, 1, Path.Combine(artifacts, "assinatura-vazia.png"));
        }
        return;

        Reduction RunOne(string source, string name, ReductionOptions options)
        {
            string target = Path.Combine(outputs, name);
            var result = PdfReduction.RunAsync(source, target, options).GetAwaiter().GetResult();
            Console.WriteLine($"{name} | {result.Status} | {result.Kind} | {result.Original} -> {result.Final} (candidato {result.Candidate})");
            Check(File.Exists(target) == result.Saved && (!result.Saved || new FileInfo(target).Length == result.Final),
                $"estado reflete saída em disco ({name})");
            return result;
        }
    }

    private static async Task<Reduction> CancelActive(string source, string folder)
    {
        using var cts = new CancellationTokenSource();
        string target = Path.Combine(folder, "cancelado.pdf");
        var task = PdfReduction.RunAsync(source, target, Sed, cts.Token);
        while (!task.IsCompleted && !Directory.EnumerateFiles(folder, ".unifiles-reduce-*.tmp").Any())
            await Task.Delay(5);
        await Task.Delay(40);
        cts.Cancel();
        var result = await task;
        Check(!File.Exists(target), "cancelamento ativo não publica o destino");
        return result;
    }

    internal enum Form { None, Text, EmptySignature, Signed, Xfa }

    internal static string Fixture(string folder, string name, Form form, bool noise = false, bool dangling = false,
        bool blankAppearance = false, bool rotateFirst = false, bool inkAnnotation = false, bool embeddedFile = false)
    {
        string path = Path.Combine(folder, name);
        using (var file = File.Create(path))
        {
            var offsets = new List<long> { 0 };
            string catalog = "<< /Type /Catalog /Pages 2 0 R /Metadata 11 0 R";
            if (form != Form.None) catalog += " /AcroForm 6 0 R";
            if (dangling) catalog += " /SyntheticMissing 999 0 R";
            if (embeddedFile) catalog += " /Names << /EmbeddedFiles << /Names [(synthetic.txt) 15 0 R] >> >>";
            var resources = "/Resources << /Font << /F1 5 0 R >>" + (noise ? " /XObject << /Im0 13 0 R >>" : "") + " >>";
            Text("%PDF-1.7\n");
            Object(catalog + " >>");
            Object($"<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 {resources} >>");
            string annots = inkAnnotation ? (form == Form.None ? " /Annots [14 0 R]" : " /Annots [7 0 R 14 0 R]") :
                form != Form.None ? " /Annots [7 0 R]" : "";
            Object("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /CropBox [5 10 595 790] /Contents 8 0 R" +
                (rotateFirst ? " /Rotate 90" : "") + annots + " >>");
            Object("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 320 600] /Rotate 90 /Contents 10 0 R >>");
            Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            if (form == Form.None) { Object("null"); Object("null"); }
            else
            {
                Object("<< /Fields [7 0 R] /DA (/F1 12 Tf 0 g) /DR << /Font << /F1 5 0 R >> >>" +
                    (form == Form.Xfa ? " /XFA 14 0 R" : "") + " >>");
                string field = form is Form.Signed or Form.EmptySignature
                    ? "/FT /Sig /T (Assinatura de teste)" + (form == Form.Signed ? " /V 9 0 R" : " /V null")
                    : "/FT /Tx /T (Campo de teste) /V (VALOR SINTETICO) /DV (INICIAL)";
                Object("<< /Type /Annot /Subtype /Widget /Rect [40 688 280 725] /P 3 0 R /F 4 /AP << /N 12 0 R >> " + field + " >>");
            }
            string imageOps = noise ? "q 520 0 0 347 40 145 cm /Im0 Do Q\n" : "";
            string padding = string.Concat(Enumerable.Repeat("% sintético - preenchimento de stream para o teste 0123456789\n", 2800));
            StreamObject("", Encoding.Latin1.GetBytes("BT /F1 24 Tf 40 745 Td (TEXTO SELECIONAVEL) Tj ET\n" +
                "0.2 0.4 0.8 RG 4 w 40 625 m 550 625 l S\n" + imageOps + padding));
            if (form == Form.Signed)
                Object("<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached " +
                    "/ByteRange [0000000000 0000000000 0000000000 0000000000] /Contents <" + new string('0', 16_384) + "> >>");
            else Object("null");
            StreamObject("", "BT /F1 14 Tf 30 250 Td (SEGUNDA PAGINA) Tj ET\n 0.5 g 30 100 120 60 re f\n"u8.ToArray());
            StreamObject("/Type /Metadata /Subtype /XML", "<?xml version='1.0'?><synthetic />"u8.ToArray());
            StreamObject("/Type /XObject /Subtype /Form /BBox [0 0 240 37] /Resources << /Font << /F1 5 0 R >> >>",
                Encoding.ASCII.GetBytes("0.9 g 0 0 240 37 re f 0 G 0 0 240 37 re S 0 g " +
                    (blankAppearance ? "" : "BT /F1 12 Tf 7 13 Td (" +
                    (form == Form.EmptySignature ? "CAMPO DE ASSINATURA VAZIO" : "VALOR SINTETICO") + ") Tj ET\n")));
            if (noise)
            {
                const int width = 2400, height = 1600;
                var pixels = new byte[width * height * 3];
                new Random(195274).NextBytes(pixels);
                using (var mask = new Bitmap(width, height))
                {
                    using (var g = Graphics.FromImage(mask))
                    using (var font = new Font("Segoe UI", 100, FontStyle.Bold))
                    {
                        g.Clear(Color.White);
                        g.DrawString("DOCUMENTO SINTÉTICO\nUNIFILES 0123456789", font, Brushes.Black, 95, 140);
                    }
                    var bits = mask.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        var row = new byte[width * 4];
                        for (int y = 0; y < height; y++)
                        {
                            System.Runtime.InteropServices.Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
                            for (int x = 0; x < width; x++)
                            {
                                int i = (y * width + x) * 3;
                                for (int channel = 0; channel < 3; channel++)
                                    pixels[i + channel] = row[x * 4] < 128 ? (byte)(pixels[i + channel] / 3) :
                                        (byte)Math.Min(255, 20 + pixels[i + channel]);
                            }
                        }
                    }
                    finally { mask.UnlockBits(bits); }
                }
                StreamObject($"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8", pixels);
            }
            else Object("null");
            if (form == Form.Xfa) StreamObject("", "<xdp:xdp xmlns:xdp='http://ns.adobe.com/xdp/'/>"u8.ToArray());
            if (inkAnnotation)
                Object("<< /Type /Annot /Subtype /Ink /Rect [40 40 200 90] /InkList [[45 45 90 80 190 45]] /C [0 0 0] /F 4 >>");
            if (embeddedFile)
            {
                // Object 14 is reserved for XFA or an annotation. Fill it when neither is present.
                if (offsets.Count == 14) Object("null");
                Object("<< /Type /Filespec /F (synthetic.txt) /EF << /F 16 0 R >> >>");
                StreamObject("/Type /EmbeddedFile", "SYNTHETIC ATTACHMENT"u8.ToArray());
            }
            long xref = file.Position;
            Text($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
            foreach (var offset in offsets.Skip(1)) Text($"{offset:0000000000} 00000 n \n");
            Text($"trailer\n<< /Size {offsets.Count} /Root 1 0 R /ID [<0123456789AB> <0123456789AB>] >>\nstartxref\n{xref}\n%%EOF\n");

            void Text(string value) => file.Write(Encoding.ASCII.GetBytes(value));
            void Object(string value)
            {
                offsets.Add(file.Position);
                Text($"{offsets.Count - 1} 0 obj\n{value}\nendobj\n");
            }
            void StreamObject(string attributes, byte[] bytes)
            {
                offsets.Add(file.Position);
                Text($"{offsets.Count - 1} 0 obj\n<< {attributes} /Length {bytes.Length} >>\nstream\n");
                file.Write(bytes);
                Text("\nendstream\nendobj\n");
            }
        }
        if (form == Form.Signed) Sign(path);
        return path;
    }

    private static void Sign(string path)
    {
        var data = File.ReadAllBytes(path);
        const string placeholder = "/ByteRange [0000000000 0000000000 0000000000 0000000000]";
        int range = data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(placeholder));
        int start = data.AsSpan().IndexOf("/Contents <000"u8) + "/Contents ".Length;
        int end = start + 16_386;
        Encoding.ASCII.GetBytes($"/ByteRange [{0:0000000000} {start:0000000000} {end:0000000000} {data.Length - end:0000000000}]")
            .CopyTo(data, range);
        var unsigned = new ContentInfo([.. data[..start], .. data[end..]]);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=UniFiles Synthetic Test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var cms = new SignedCms(unsigned, detached: true);
        cms.ComputeSignature(new CmsSigner(cert));
        byte[] signature = cms.Encode();
        Encoding.ASCII.GetBytes(Convert.ToHexString(signature)).CopyTo(data, start + 1);
        File.WriteAllBytes(path, data);
        var validation = new SignedCms(new ContentInfo([.. data[..start], .. data[end..]]), detached: true);
        validation.Decode(Convert.FromHexString(Encoding.ASCII.GetString(data, start + 1, signature.Length * 2)));
        validation.CheckSignature(verifySignatureOnly: true);
        Check(true, "fixture assinada tem assinatura CMS criptograficamente válida");
    }

    private static void AppendRevision(string source, string output, bool hideSignature = false, bool changeValue = false)
    {
        var original = File.ReadAllBytes(source);
        var text = Encoding.Latin1.GetString(original);
        int start = text.LastIndexOf("startxref\n", StringComparison.Ordinal) + "startxref\n".Length;
        string previous = text[start..text.IndexOf('\n', start)];
        string revisions = hideSignature
            ? "7 0 obj\n<< /Type /Annot /Subtype /Widget /Rect [40 688 280 725] /P 3 0 R /FT /Sig /T (Assinatura de teste) >>\nendobj\n9 0 obj\nnull\nendobj\n"
            : changeValue
                ? "7 0 obj\n<< /Type /Annot /Subtype /Widget /Rect [40 688 280 725] /P 3 0 R /F 4 /AP << /N 12 0 R >> /FT /Tx /T (Campo de teste) /V (VALOR REVISTO) /DV (INICIAL) >>\nendobj\n"
                : "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /Metadata 11 0 R >>\nendobj\n";
        int xref = original.Length + revisions.Length;
        string offsets = hideSignature
            ? $"7 1\n{original.Length:0000000000} 00000 n \n9 1\n{original.Length + revisions.IndexOf("9 0 obj", StringComparison.Ordinal):0000000000} 00000 n \n"
            : $"{(changeValue ? 7 : 1)} 1\n{original.Length:0000000000} 00000 n \n";
        File.WriteAllBytes(output, [.. original, .. Encoding.ASCII.GetBytes(revisions + $"xref\n{offsets}trailer\n<< /Size 30 /Root 1 0 R /Prev {previous} >>\nstartxref\n{xref}\n%%EOF\n")]);
    }

    private static void ValidatePages(string source, string output)
    {
        using var a = PdfDocument.Open(source);
        using var b = PdfDocument.Open(output);
        Check(a.NumberOfPages == b.NumberOfPages && a.GetPages().Zip(b.GetPages()).All(p =>
            p.First.Text == p.Second.Text && p.First.Rotation.Value == p.Second.Rotation.Value &&
            p.First.MediaBox.Bounds.Equals(p.Second.MediaBox.Bounds) && p.First.CropBox.Bounds.Equals(p.Second.CropBox.Bounds) &&
            p.First.Paths.Count == p.Second.Paths.Count && p.Second.Paths.Count > 0), "texto, orientação, caixas, vetores e páginas preservados");
    }

    private static void ValidateForm(string source, string output, bool signature)
    {
        ValidatePages(source, output);
        using var a = PdfDocument.Open(source);
        using var b = PdfDocument.Open(output);
        var first = ReductionWorker.ReadObjects(a);
        var second = ReductionWorker.ReadObjects(b);
        var id = new UglyToad.PdfPig.Core.IndirectReference(7, 0);
        var widget = (DictionaryToken)second[id].Data;
        Check(first[id].Data.Equals(widget) && widget.Data["FT"] is NameToken type && type.Data == (signature ? "Sig" : "Tx") &&
            (signature ? widget.Data["V"] is NullToken : widget.Data["V"] is StringToken { Data: "VALOR SINTETICO" }),
            "widget interativo, tipo, nome, valor e referência de aparência preservados");
        var ap = new UglyToad.PdfPig.Core.IndirectReference(12, 0);
        Check(((StreamToken)first[ap].Data).Data.Span.SequenceEqual(((StreamToken)second[ap].Data).Data.Span),
            "stream da aparência do widget preservado byte a byte");
        Check(RenderDifference(source, output, 1) == 0, "formulário renderizado visualmente idêntico");
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static double RenderDifference(string source, string output, uint page)
    {
        using var a = Render(source, page);
        using var b = Render(output, page);
        Check(a.Size == b.Size, "dimensão idêntica na renderização");
        long delta = 0, ink = 0;
        for (int y = 0; y < a.Height; y++)
        for (int x = 0; x < a.Width; x++)
        {
            var first = a.GetPixel(x, y);
            var second = b.GetPixel(x, y);
            delta += Math.Abs(first.R - second.R) + Math.Abs(first.G - second.G) + Math.Abs(first.B - second.B);
            ink += 765 - first.R - first.G - first.B;
        }
        return (double)delta / ink;
    }

    private static Bitmap Render(string path, uint page) => RenderAsync(path, page).GetAwaiter().GetResult();

    private static async Task<Bitmap> RenderAsync(string path, uint page)
    {
        var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        return await PageTab.Thumbnail(doc, checked((int)page), 800);
    }

    private static void SaveComparison(string source, string output, uint page, string path)
    {
        using var a = Render(source, page);
        using var b = Render(output, page);
        using var pair = new Bitmap(a.Width + b.Width + 12, Math.Max(a.Height, b.Height));
        using var graphics = Graphics.FromImage(pair);
        graphics.Clear(Color.SlateGray);
        graphics.DrawImageUnscaled(a, 0, 0);
        graphics.DrawImageUnscaled(b, a.Width + 12, 0);
        pair.Save(path, ImageFormat.Png);
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine($"PASS {name}");
    }
}




