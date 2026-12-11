using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.CrossReference;
using UglyToad.PdfPig.Tokens;

namespace UniFiles;

internal static partial class PdfRevisionHistory
{
    private const int MaxRevisions = 12;
    private const int MaxSectionCount = MaxRevisions * 2;
    private const long InspectionBudget = 384 * 1024 * 1024;
    private static readonly HashSet<string> StreamKeys = ["Type", "W", "Index", "Length", "Filter", "DecodeParms"];

    [GeneratedRegex(@"(?:^|[\r\n])startxref[ \t]*[\r\n]{1,2}[ \t]*[0-9]{1,19}[ \t]*[\r\n]{1,2}%%EOF[ \t]*(?:[\r\n]|\z)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex RevisionEnd();

    internal static ReductionStatus? Inspect(Stream input, PdfDocument document, ParsingOptions parsing, bool scanAllRevisions = false)
    {
        var parts = document.Structure.CrossReferenceTable.Parts;
        if (parts.Count == 0 || parts.Count > MaxSectionCount) return ReductionStatus.Limit;
        var known = parts.Select(part => part.Offset).ToHashSet();
        var primary = parts.Where(part => !part.TiedToXrefAtOffset.HasValue || part.Type == CrossReferenceType.Table)
            .Select(part => part.Offset).ToHashSet();
        var endings = FindEndings(input);
        if (endings.Count == 0 || !primary.Contains(endings[^1].Offset) ||
            !OnlyWhitespaceFollows(input, endings[^1].End)) return ReductionStatus.Invalid;
        if (endings.Count > MaxRevisions || endings.Sum(e => e.End) > InspectionBudget) return ReductionStatus.Limit;

        bool hasSignature = false;
        foreach (var end in endings.Take(endings.Count - 1))
        {
            if (!known.Contains(end.Offset)) return ReductionStatus.Unverified;
            using var prefix = new RevisionStream(input, end.End);
            using var revision = PdfDocument.Open(prefix, parsing);
            if (!revision.Structure.CrossReferenceTable.Parts.Any(part => part.Offset == end.Offset))
                return ReductionStatus.Unverified;
            if (revision.IsEncrypted || revision.Structure.Trailer.EncryptionToken != null) return ReductionStatus.Protected;
            var objects = ReductionWorker.ReadObjects(revision);
            if (new PdfReductionInspection(objects).Kind == PdfKind.Signed)
            {
                if (!scanAllRevisions) return ReductionStatus.Signed;
                hasSignature = true;
            }
        }

        // The parser may expose hybrid supplement streams as independent sections. Every /Prev
        // in the primary history still needs a physical EOF whose prefix was inspected.
        var inspected = endings.Select(end => end.Offset).ToHashSet();
        if (parts.Any(part => primary.Contains(part.Offset) && part.Previous is > 0 &&
            !inspected.Contains(part.Previous.Value) &&
            !parts.Any(table => inspected.Contains(table.Offset) && table.TiedToXrefAtOffset == part.Previous)))
            return ReductionStatus.Unverified;
        return hasSignature ? ReductionStatus.Signed : null;
    }

    internal static DictionaryToken ConsolidatedTrailer(PdfDocument pdf)
    {
        var entries = new Dictionary<NameToken, IToken>();
        var parts = pdf.Structure.CrossReferenceTable.Parts;
        foreach (var part in parts.OrderBy(part => part.Offset))
        {
            foreach (var entry in part.Dictionary.Data)
            {
                if (entry.Key is "Prev" or "XRefStm" ||
                    part.Type == CrossReferenceType.Stream && StreamKeys.Contains(entry.Key)) continue;
                entries[NameToken.Create(entry.Key)] = entry.Value;
            }
        }
        var root = new IndirectReferenceToken(pdf.Structure.Trailer.Root);
        entries[NameToken.Root] = root;
        if (pdf.Structure.Trailer.Info is { } info) entries[NameToken.Info] = info;
        return new DictionaryToken(entries);
    }

    private static List<(long Offset, long End)> FindEndings(Stream stream)
    {
        const int overlap = 160;
        var endings = new List<(long, long)>();
        byte[] buffer = new byte[64 * 1024 + overlap];
        int tail = 0, read;
        long total = 0;
        stream.Position = 0;
        while ((read = stream.Read(buffer, tail, buffer.Length - tail)) > 0)
        {
            var chunk = Encoding.Latin1.GetString(buffer, 0, read + tail);
            foreach (Match match in RevisionEnd().Matches(chunk))
            {
                int end = match.Index + match.Length;
                if (end < tail || end == chunk.Length && total + read < stream.Length) continue;
                long absoluteEnd = total - tail + end;
                if (endings.Count > 0 && endings[^1].Item2 >= absoluteEnd) continue;
                var field = match.ValueSpan;
                int digits = field.IndexOfAnyInRange('0', '9');
                if (digits < 0) continue;
                var number = field[digits..];
                int length = 0;
                while (length < number.Length && char.IsAsciiDigit(number[length])) length++;
                if (long.TryParse(number[..length], NumberStyles.None, CultureInfo.InvariantCulture, out long offset))
                    endings.Add((offset, absoluteEnd));
                if (endings.Count > MaxRevisions) return endings;
            }
            total += read;
            tail = Math.Min(overlap, read + tail);
            buffer.AsSpan(chunk.Length - tail, tail).CopyTo(buffer);
        }
        return endings;
    }

    private static bool OnlyWhitespaceFollows(Stream input, long end)
    {
        if (input.Length - end > 1024) return false;
        input.Position = end;
        int value;
        while ((value = input.ReadByte()) >= 0)
            if (value is not (0 or 9 or 10 or 12 or 13 or 32)) return false;
        return true;
    }

    private sealed class RevisionStream(Stream source, long size) : Stream
    {
        private long position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => size;
        public override long Position { get => position; set => Seek(value, SeekOrigin.Begin); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (position >= size) return 0;
            source.Position = position;
            int read = source.Read(buffer[..(int)Math.Min(size - position, buffer.Length)]);
            position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long next = checked((origin switch { SeekOrigin.Begin => 0, SeekOrigin.Current => position, _ => size }) + offset);
            if (next < 0) throw new IOException();
            return position = next;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}




