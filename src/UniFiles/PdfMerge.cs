using UglyToad.PdfPig;
using UglyToad.PdfPig.Writer;

namespace UniFiles;

internal sealed class PdfInputException(string path, Exception cause)
    : IOException($"Falha ao ler “{Path.GetFileName(path)}”. {cause.Message}", cause)
{
    public string InputPath { get; } = path;
}

internal static class PdfMerge
{
    internal static void Validate(PdfDocument pdf, Stream stream)
    {
        if (pdf.IsEncrypted) throw new InvalidDataException("PDF protegido.");
        if (pdf.TryGetForm(out _)) throw new InvalidDataException("O PDF contém um formulário ou campo de assinatura. Use um PDF simples.");
        if (pdf.NumberOfPages == 0) throw new InvalidDataException("O PDF está vazio.");
        if (pdf.NumberOfPages > 500) throw new InvalidDataException("O PDF excede 500 páginas.");
        var analysis = new PdfReductionInspection(ReductionWorker.ReadObjects(pdf));
        if (analysis.Kind is PdfKind.Signed or PdfKind.Xfa || analysis.ActiveContent)
            throw new InvalidDataException("O PDF contém assinatura digital ou conteúdo ativo.");
        if (pdf.Structure.CrossReferenceTable.Parts.Count > 1 &&
            PdfRevisionHistory.Inspect(stream, pdf, ParsingOptions.LenientParsingOff) is not null)
            throw new InvalidDataException("Não foi possível verificar as revisões do PDF para esta operação.");
    }

    public static Task<int> SaveAsync(IReadOnlyList<string> sources, string destination, CancellationToken token = default)
    {
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(Save(sources, destination, token)); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    public static int Save(IReadOnlyList<string> sources, string destination, CancellationToken token = default)
    {
        if (sources.Count == 0)
            throw new ArgumentException("Adicione pelo menos um arquivo.");

        var output = PdfReduction.LocalPath(destination, true);
        if (!string.Equals(Path.GetExtension(output), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use a extensão .pdf para o arquivo de saída.");
        if (File.Exists(output))
            throw new IOException("Esse arquivo já existe. Escolha um novo nome para salvar.");

        var inputs = new List<Stream>();
        var directory = Path.GetDirectoryName(output)!;
        var temporary = Path.Combine(directory, $".unifiles-{Guid.NewGuid():N}.tmp");
        bool created = false;
        DirectoryInfo? conversions = null;
        try
        {
            int pages = 0;
            long totalBytes = 0;
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var inputPath = PdfReduction.LocalPath(source, false);
                    if (new FileInfo(inputPath).Length > ReductionOptions.MaxInput)
                        throw new InvalidDataException("O arquivo excede 128 MiB.");
                    if (InputConversion.Extension(source) != ".pdf")
                    {
                        conversions ??= Directory.CreateTempSubdirectory("UniFiles-");
                        PdfReduction.LocalPath(conversions.FullName, false);
                        inputPath = Path.Combine(conversions.FullName, $"{inputs.Count}.pdf");
                        InputConversion.Export(source, inputPath);
                    }
                    var stream = File.Open(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    inputs.Add(stream);
                    totalBytes += stream.Length;
                    if (totalBytes > 256L * 1024 * 1024)
                        throw new InvalidDataException("A fila excede 256 MiB após a conversão.");
                    using (var pdf = PdfDocument.Open(stream))
                    {
                        Validate(pdf, stream);
                        pages = checked(pages + pdf.NumberOfPages);
                        if (pages > 1000) throw new InvalidDataException("A fila excede 1.000 páginas.");
                    }
                    stream.Position = 0;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    throw new PdfInputException(source, ex);
                }
            }

            token.ThrowIfCancellationRequested();
            using (var sink = File.Open(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                created = true;
                if (inputs.Count == 1)
                    inputs[0].CopyTo(sink);
                else
                    PdfMerger.Merge(inputs, sink);
            }
            using (var result = PdfDocument.Open(temporary))
            {
                if (result.NumberOfPages != pages)
                    throw new InvalidDataException("A contagem de páginas do resultado está incorreta.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, output);
            created = false;
            return pages;
        }
        finally
        {
            foreach (var input in inputs)
                input.Dispose();
            try
            {
                if (created)
                    File.Delete(temporary);
            }
            finally
            {
                conversions?.Delete(recursive: true);
            }
        }
    }
}
