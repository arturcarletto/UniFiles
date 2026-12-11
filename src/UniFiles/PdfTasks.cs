using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Pig = UglyToad.PdfPig.PdfDocument;

namespace UniFiles;

internal record PageItem(int Original, int Angle = 0)
{
    public override string ToString() => $"Página original {Original} · {Angle}°";
}

internal static class PdfTasks
{
    public static int Inspect(Stream stream)
    {
        if (stream.Length > ReductionOptions.MaxInput) throw new InvalidDataException("O arquivo excede 128 MiB.");
        using var pdf = Pig.Open(stream);
        PdfMerge.Validate(pdf, stream);
        return pdf.NumberOfPages;
    }

    public static PageItem[] Extract(IEnumerable<PageItem> current, string range)
    {
        var pages = current.ToDictionary(p => p.Original);
        var result = new List<PageItem>();
        var seen = new HashSet<int>();
        foreach (var part in range.Split(','))
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || !int.TryParse(ends[0], out var first) ||
                !int.TryParse(ends[^1], out var last) || first <= 0 || last < first || (long)last-first >= pages.Count)
                throw new FormatException($"Intervalo inválido: “{part}”. Use números originais, como 2, 5-7.");
            for (long n = first; n <= last; n++)
            {
                if (!pages.TryGetValue((int)n, out var page) || !seen.Add((int)n))
                    throw new FormatException($"Página original {n} ausente ou repetida. Confira a prévia.");
                result.Add(page);
            }
        }
        return result.ToArray();
    }

    public static void Organize(string source, PageItem[] pages, string output, CancellationToken token = default)
    {
        if (pages.Length == 0) throw new IOException("Mantenha pelo menos uma página.");
        source = PdfReduction.LocalPath(source, false);
        output = PdfReduction.LocalPath(output, true);
        using var guard = File.OpenRead(source);
        Inspect(guard);
        using var input = PdfReader.Open(source, PdfDocumentOpenMode.Import);
        using var doc = new PdfDocument();
        foreach (var p in pages)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var copy = doc.AddPage(input.Pages[p.Original-1]);
                copy.Rotate = ((copy.Rotate + p.Angle) % 360 + 360) % 360;
            }
            catch (Exception ex) { throw new IOException($"Confira a página original {p.Original} de {Path.GetFileName(source)}.", ex); }
        }
        WriteCopy(doc, output, pages.Length, token: token);
    }

    internal static long WriteCopy(PdfDocument doc, string output, int count, long smallerThan = long.MaxValue, CancellationToken token = default)
    {
        output = PdfReduction.LocalPath(output, true);
        if (!Path.GetExtension(output).Equals(".pdf", StringComparison.OrdinalIgnoreCase) || File.Exists(output))
            throw new IOException("Escolha um nome novo com extensão .pdf.");
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".unifiles-{Guid.NewGuid():N}.tmp");
        using (var created = new FileStream(temp, FileMode.CreateNew)) { }
        try
        {
            token.ThrowIfCancellationRequested();
            doc.Save(temp);
            token.ThrowIfCancellationRequested();
            long size = new FileInfo(temp).Length;
            if (size >= smallerThan) return size;
            using (var stream = File.OpenRead(temp))
                if (Inspect(stream) != count) throw new IOException("A cópia não contém todas as páginas. Confira a origem.");
            token.ThrowIfCancellationRequested();
            File.Move(temp, output);
            return size;
        }
        finally { File.Delete(temp); }
    }

    public static async Task<string> SaveBatchItem(string source, string folder, CancellationToken token = default)
    {
        folder = PdfReduction.LocalPath(folder, false);
        string stem = Path.GetFileNameWithoutExtension(source);
        for (int n = 1; ; n++)
        {
            token.ThrowIfCancellationRequested();
            string name = n == 1 ? stem : $"{stem} ({n})";
            string path = Path.Combine(folder, name + ".pdf");
            if (Path.Exists(path)) continue;
            try { await PdfMerge.SaveAsync([source], path, token); return path; }
            catch (IOException ex) when (ex is not PdfInputException && File.Exists(path)) { }
        }
    }
}
