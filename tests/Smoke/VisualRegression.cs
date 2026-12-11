using System.Security.Cryptography;
using UniFiles;
using UglyToad.PdfPig;
using Windows.Storage;

internal static class VisualRegression
{
    private static readonly ReductionOptions Sed = new(ReductionOptions.SedTarget, ImageQuality.Balanced, Sed: true);

    internal static void Reproduce(string folder)
    {
        var options = Sed with { AllowVisualCopy = true };
        foreach (var test in new[] { ("form-normal", false, options), ("form-ref", true, options),
            ("form-custom", false, new ReductionOptions(600_000, ImageQuality.Balanced, AllowVisualCopy: true)) })
        {
            string source = Version04.Fixture(folder, test.Item1 + ".pdf", Version04.Form.Text, noise: true, dangling: test.Item2);
            var result = PdfReduction.RunAsync(source, Path.Combine(folder, test.Item1 + "-out.pdf"), test.Item3).GetAwaiter().GetResult();
            Console.WriteLine($"fixture={test.Item1} consent={test.Item3.AllowVisualCopy} max={test.Item3.Maximum} status={result.Status} kind={result.Kind} visual={result.VisualCopy} bytes={result.Candidate}");
        }
    }

    internal static void Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "casos-visuais")).FullName;
        var conventional = Version04.Fixture(folder, "simples-local.pdf", Version04.Form.None);
        var source = Version04.Fixture(folder, "FORM-SINTETICO-IDENTIFICADOR.pdf", Version04.Form.Text,
            noise: true, dangling: true);
        var rotated = Version04.Fixture(folder, "sem-aparencia.pdf", Version04.Form.Text, noise: true,
            dangling: true, blankAppearance: true, rotateFirst: true);
        string original = Digest(source);

        var visual = Sed with { AllowVisualCopy = true };
        var ordinary = RunOne(conventional, "simples-saida.pdf", new(30_000, ImageQuality.Balanced, AllowVisualCopy: true));
        Check(ordinary.Saved && !ordinary.VisualCopy, "compactação convencional tem prioridade sobre a cópia visual");

        var result = RunOne(source, "referencia-saida.pdf", visual);
        Check(result.Saved && result.VisualCopy && result.Candidate <= Sed.Maximum &&
            result.Attempts.Any(a => a.Cause == ReductionCause.MissingReference),
            "referência ausente aciona o fallback automático com a opção visual ligada");
        Check(result.Attempts.Any(a => a.Stage == ReductionStage.Visual && a.Cause == ReductionCause.Accepted),
            "worker confirmou reconstrução e validação do candidato");
        var report = ReductionDiagnosis.LocalReport(result);
        Check(!report.Contains(source) && !report.Contains("FORM-SINTETICO-IDENTIFICADOR") &&
            !report.Contains("VALOR SINTETICO") && !report.Contains(original),
            "diagnóstico exclui caminhos, nomes, valores de campos e hashes");
        WriteEvidence("referencia-ausente", report);

        var lossless = RunOne(source, "sem-perdas.pdf", visual with { Quality = ImageQuality.Lossless });
        Check(!lossless.Saved && lossless.Attempts.All(a => a.Stage != ReductionStage.Visual),
            "modo Sem perdas impede fallback visual mesmo quando solicitado");
        var batch = new List<Reduction>();
        var batchOptions = new ReductionOptions(Sed.Target, ImageQuality.Balanced, AllowVisualCopy: true);
        PdfReduction.RunBatchAsync([source, conventional], folder, batchOptions, (_, item) => batch.Add(item),
            CancellationToken.None).GetAwaiter().GetResult();
        Check(batch[0].Saved && batch[0].VisualCopy && !batch[1].VisualCopy,
            "lote aplica fallback automático apenas ao documento que precisa");

        var ink = Version04.Fixture(folder, "tinta.pdf", Version04.Form.None, dangling: true, inkAnnotation: true);
        var inkBlocked = RunOne(ink, "tinta-saida.pdf", new(30_000, ImageQuality.Balanced, AllowVisualCopy: true));
        Check(!inkBlocked.Saved && inkBlocked.Kind == PdfKind.Standard &&
            inkBlocked.Attempts.Any(a => a.Cause == ReductionCause.VisualEssentialContent),
            "anotação manuscrita não é assinatura criptográfica e não pode desaparecer da cópia");

        var compact = RunOne(source, "limite-330k.pdf", new(330_000, ImageQuality.Balanced, AllowVisualCopy: true));
        WriteEvidence("limite-personalizado", ReductionDiagnosis.LocalReport(compact));
        Check(compact.Saved && compact.VisualCopy && compact.Candidate <= 330_000 &&
            compact.Attempts.Any(a => a.Cause == ReductionCause.AboveMaximum && a.Bytes > 330_000) &&
            compact.Attempts.Any(a => a.Cause == ReductionCause.Accepted && a.Edge < 1800),
            "perfil visual adicional atingiu limite estrito que os perfis anteriores excederam");

        var impossible = RunOne(source, "meta-impossivel.pdf", new(8_192, ImageQuality.Balanced, AllowVisualCopy: true));
        var measured = impossible.Attempts.Where(a => a.Stage == ReductionStage.Visual &&
            a.Cause == ReductionCause.AboveMaximum && a.Bytes.HasValue).ToArray();
        Check(impossible.Status == ReductionStatus.TargetUnavailable && measured.Length == 5 &&
            impossible.SmallestVerified == measured.Min(a => a.Bytes) && impossible.SmallestVerified > 8_192,
            "meta impossível informa o menor PDF completo e o descarte de cada perfil");
        WriteEvidence("meta-impossivel", ReductionDiagnosis.LocalReport(impossible));

        var visualForm = RunOne(rotated, "valor-rotacionado.pdf", visual);
        WriteEvidence("valor-rotacionado", ReductionDiagnosis.LocalReport(visualForm));
        Check(visualForm.Saved && visualForm.VisualCopy, "campo preenchido com aparência em branco foi reconstruído");
        using (var pdf = PdfDocument.Open(visualForm.Output!))
            Check(pdf.NumberOfPages == 2 && pdf.GetPage(1).Width > pdf.GetPage(1).Height &&
                pdf.GetPage(2).Width > pdf.GetPage(2).Height && !pdf.TryGetForm(out _),
                "cópia visual conserva contagem e orientação visível sem exigir formulário ou OCR");
        using (var before = Render(rotated))
        using (var after = Render(visualForm.Output!))
        {
            int originalInk = FieldInk(before);
            int rebuiltInk = FieldInk(after);
            Check(rebuiltInk > originalInk + 100,
                $"valor preenchido ganhou pixels legíveis no widget rotacionado ({originalInk} -> {rebuiltInk})");
            if (Environment.GetEnvironmentVariable("UNIFILES_V05_ARTIFACTS") is { Length: > 0 } artifacts)
            {
                using var pair = new Bitmap(before.Width + after.Width, Math.Max(before.Height, after.Height));
                using var graphics = Graphics.FromImage(pair);
                graphics.DrawImageUnscaled(before, 0, 0);
                graphics.DrawImageUnscaled(after, before.Width, 0);
                pair.Save(Path.Combine(artifacts, "campo-rotacionado.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        Check(Digest(source) == original, "original permanece idêntico após consentimentos, recusas e publicação");

        var signed = Version04.Fixture(folder, "assinado-sintetico.pdf", Version04.Form.Signed, noise: true);
        string signedHash = Digest(signed);
        var normalSigned = RunOne(signed, "assinado-na-fila.pdf", visual);
        Check(normalSigned.Status == ReductionStatus.Signed,
            "fallback visual comum não autoriza cópia de original assinado");
        int signedPrompts = 0;
        var blocked = PdfReduction.RunAsync(signed, Path.Combine(folder, "assinado-recusado.pdf"), visual,
            CancellationToken.None, () => { signedPrompts++; return false; }).GetAwaiter().GetResult();
        Check(blocked.Status == ReductionStatus.Signed && signedPrompts == 1 &&
            !Directory.EnumerateFiles(folder, "*" + PdfReduction.UnsignedCopySuffix).Any(),
            "recusa na confirmação única preserva o original sem publicar cópia");
        var signedOptions = Sed with { SignedCopy = true };
        using var losslessInput = File.OpenRead(signed);
        using var scratch = new MemoryStream();
        var empty = Version04.Fixture(folder, "assinatura-vazia.pdf", Version04.Form.EmptySignature, noise: true, dangling: true);
        var emptyCopy = RunOne(empty, "assinatura-vazia-saida.pdf", visual);
        Check(emptyCopy.Saved && emptyCopy.VisualCopy && emptyCopy.Kind == PdfKind.EmptySignature &&
            emptyCopy.Candidate <= ReductionOptions.SedMaximum,
            "campo de assinatura vazio é elegível ao fallback automático abaixo do limite SED");
        var signedLossless = ReductionWorker.Reduce(losslessInput, scratch,
            signedOptions with { Quality = ImageQuality.Lossless, AllowVisualCopy = true }, new ReductionTrace());
        Check(signedLossless.Status == ReductionStatus.Signed && !signedLossless.CanOfferVisual && scratch.Length == 0,
            "modo Sem perdas bloqueia reconstrução assinada mesmo com consentimento visual");
        signedPrompts = 0;
        var unsigned = PdfReduction.RunAsync(signed, Path.Combine(folder, "assinado-aprovado.pdf"), visual,
            CancellationToken.None, () => { signedPrompts++; return true; }).GetAwaiter().GetResult();
        Check(signedPrompts == 1 && unsigned.Saved && unsigned.VisualCopy &&
            unsigned.Candidate <= ReductionOptions.SedMaximum &&
            unsigned.Output!.EndsWith(PdfReduction.UnsignedCopySuffix, StringComparison.Ordinal),
            $"confirmação única gera cópia identificada abaixo de 10 MB ({unsigned.Candidate} bytes)");
        using var document = PdfDocument.Open(unsigned.Output!);
        Check(document.Information.Title == PdfVisualCopy.SignedTitle && !document.TryGetForm(out _) &&
            document.GetPages().All(page => !page.Letters.Any() && page.GetImages().Count() == 1) &&
            new PdfReductionInspection(ReductionWorker.ReadObjects(document)).Kind != PdfKind.Signed &&
            Digest(signed) == signedHash, "cópia identificada no metadado, sem texto adicionado nas páginas e original íntegro");

        // Regression: signed PDFs with annotations and/or embedded files may produce only a disclosed page copy.
        foreach (var (tag, inkNote, embedded) in new[] { ("anotacao", true, false), ("anexo", false, true), ("ambos", true, true) })
        {
            var input = Version04.Fixture(folder, $"assinado-{tag}.pdf", Version04.Form.Signed,
                noise: true, inkAnnotation: inkNote, embeddedFile: embedded);
            var hash = Digest(input);
            var denied = PdfReduction.RunAsync(input, Path.Combine(folder, $"recusado-{tag}.pdf"), visual,
                CancellationToken.None, () => false).GetAwaiter().GetResult();
            Check(!denied.Saved && Digest(input) == hash &&
                denied.Attempts.Any(a => a.Cause == ReductionCause.ConsentDeclined),
                $"original assinado com {tag}: recusa mantém original e não publica cópia");
            int prompts = 0;
            var copy = PdfReduction.RunAsync(input, Path.Combine(folder, $"copia-{tag}.pdf"), visual,
                CancellationToken.None, () => { prompts++; return true; }).GetAwaiter().GetResult();
            Check(copy.Saved && prompts == 1 && copy.VisualCopy && copy.Candidate <= Sed.Maximum && Digest(input) == hash,
                $"original assinado com {tag}: cópia visual após confirmação específica");
            Check((!inkNote || copy.Attempts.Any(a => a.Cause == ReductionCause.VisualAnnotationsAtRisk)) &&
                (!embedded || copy.Attempts.Any(a => a.Cause == ReductionCause.VisualAttachmentsOmitted)),
                $"diagnóstico distingue {tag}");
            using var pageCopy = PdfDocument.Open(copy.Output!);
            var inspected = new PdfReductionInspection(ReductionWorker.ReadObjects(pageCopy));
            Check(pageCopy.NumberOfPages == 2 && !inspected.HasEmbeddedFiles && !inspected.HasOtherAnnotations &&
                inspected.Kind != PdfKind.Signed && pageCopy.GetPages().All(page => !page.Letters.Any()),
                $"cópia de {tag}: sem texto adicional nas páginas, original preservado");
        }

        Check(PdfVisualCopy.PreferredProfile([25_000_000L, 18_000_000L, 10_500_000L, 8_000_000L], 10_000_000) == 2 &&
            PdfVisualCopy.PreferredProfile([30_000_000L, 22_000_000L, 15_000_000L], 10_000_000) == 2 &&
            PdfVisualCopy.PreferredProfile([9_900_000L, 7_000_000L], 10_000_000) == 0,
            "estimativa adaptativa prioriza o maior perfil provavelmente viável");
        var progressEvents = new List<ReductionProgress>();
        var progressOutput = PdfReduction.RunAsync(source, Path.Combine(folder, "progresso.pdf"), visual,
            CancellationToken.None, progress: new InlineProgress(progressEvents)).GetAwaiter().GetResult();
        Check(progressOutput.Saved && progressEvents.Any(p => p.Phase == ReductionPhase.Rendering && p.Done == 2 && p.Total == 2) &&
            progressEvents.Any(p => p.Phase == ReductionPhase.Validating && p.Done == 2 && p.Total == 2) &&
            progressEvents.Any(p => p.Phase == ReductionPhase.Saving), "progresso real do worker chega ao processo principal");
        ComparePixelImplementations();

        Reduction RunOne(string input, string name, ReductionOptions options)
        {
            var output = Path.Combine(folder, name);
            var status = PdfReduction.RunAsync(input, output, options).GetAwaiter().GetResult();
            Check(status.Saved == File.Exists(output), $"publicação corresponde à decisão em {name}");
            return status;
        }
    }

    private sealed class InlineProgress(List<ReductionProgress> events) : IProgress<ReductionProgress>
    {
        public void Report(ReductionProgress value) { lock (events) events.Add(value); }
    }

    private static void ComparePixelImplementations()
    {
        using var baseline = new Bitmap(1201, 803, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(baseline))
        {
            graphics.Clear(Color.White);
            graphics.FillRectangle(Brushes.Black, 12, 15, 620, 400);
            graphics.FillRectangle(Brushes.CornflowerBlue, 650, 400, 400, 160);
        }
        using var matching = new Bitmap(baseline);
        using var degraded = new Bitmap(baseline);
        using (var graphics = Graphics.FromImage(degraded)) graphics.Clear(Color.White);
        Check(PdfVisualCopy.ComparePixels(baseline, matching) &&
            PdfVisualCopy.ComparePixels(baseline, matching) == PdfVisualCopy.ComparePixelsReference(baseline, matching) &&
            !PdfVisualCopy.ComparePixels(baseline, degraded) &&
            PdfVisualCopy.ComparePixels(baseline, degraded) == PdfVisualCopy.ComparePixelsReference(baseline, degraded),
            "comparação otimizada mantém decisões de aprovação e rejeição");
        using var rgb24 = new Bitmap(baseline.Width, baseline.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(rgb24)) graphics.DrawImageUnscaled(baseline, 0, 0);
        Check(PdfVisualCopy.ComparePixels(baseline, rgb24) == PdfVisualCopy.ComparePixelsReference(baseline, rgb24) &&
            PdfVisualCopy.ComparePixels(baseline, rgb24), "comparação RGB24/ARGB32 com stride não alinhado preserva decisão");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 5; i++) PdfVisualCopy.ComparePixelsReference(baseline, matching);
        long referenceMs = watch.ElapsedMilliseconds;
        watch.Restart();
        for (int i = 0; i < 5; i++) PdfVisualCopy.ComparePixels(baseline, matching);
        Console.WriteLine($"BENCH comparação visual (5 repetições) GetPixel={referenceMs} ms LockBits={watch.ElapsedMilliseconds} ms");
    }

    private static int FieldInk(Bitmap page)
    {
        int ink = 0;
        // Original CropBox [5 10 595 790], widget [40 688 280 725], Rotate 90.
        for (int y = (int)(page.Height * .07); y < (int)(page.Height * .22); y++)
        for (int x = (int)(page.Width * .884); x < (int)(page.Width * .912); x++)
            if (page.GetPixel(x, y).GetBrightness() < .4) ink++;
        return ink;
    }

    private static Bitmap Render(string path) => RenderAsync(path).GetAwaiter().GetResult();

    private static async Task<Bitmap> RenderAsync(string path)
    {
        var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        return await PageTab.Thumbnail(doc, 1, 1200);
    }

    private static void WriteEvidence(string name, string report)
    {
        if (Environment.GetEnvironmentVariable("UNIFILES_V05_ARTIFACTS") is { Length: > 0 } artifacts)
            File.WriteAllText(Path.Combine(artifacts, name + ".txt"), report);
    }

    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
}


