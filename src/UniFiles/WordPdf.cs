using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace UniFiles;

internal static class WordPdf
{
    public const string Unavailable = "A conversão DOCX está desabilitada nesta distribuição portátil. PDFs e imagens continuam disponíveis.";

    // The portable distribution deliberately does not start Word or any Office process.
    public static void Export(string source, string output) =>
        throw new InvalidOperationException(Unavailable);

    internal static void CheckLocalContent(string file)
    {
        // Hyperlinks are passive. External templates, linked media and fields that fetch
        // content could otherwise reach out when Word opens or lays out the document.
        using var package = ZipFile.OpenRead(file);
        if (package.Entries.Count > 4096) throw new InvalidDataException("O DOCX contém partes demais.");
        long expanded = 0;
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in package.Entries)
        {
            if (part.Length > 20L * 1024 * 1024 || (expanded += part.Length) > 128L * 1024 * 1024 ||
                !unique.Add(part.FullName) || part.FullName.Contains('\\') || part.FullName.Contains(':') ||
                part.FullName.Split('/').Any(piece => piece == "..") ||
                part.FullName.StartsWith("word/embeddings/", StringComparison.OrdinalIgnoreCase) ||
                part.FullName.StartsWith("word/activeX/", StringComparison.OrdinalIgnoreCase) ||
                part.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("O DOCX contém partes ativas, ambíguas ou acima do limite.");
            if (part.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            {
                if (LoadXml(part).Descendants().Any(link =>
                    ((string?)link.Attribute("TargetMode"))?.Equals("External", StringComparison.OrdinalIgnoreCase) == true ||
                    ((string?)link.Attribute("Target")) is string target &&
                    (target.Contains(':') || target.StartsWith("//", StringComparison.Ordinal) || target.Contains('\\'))))
                    throw new InvalidDataException("O DOCX depende de conteúdo externo. Incorpore esse conteúdo ao documento antes de converter.");
            }
            else if (part.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase) &&
                     part.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                if (HasExternalFields(LoadXml(part)))
                    throw new InvalidDataException("O DOCX contém campos ou partes que podem carregar conteúdo externo. Salve uma cópia com conteúdo incorporado.");
            }
        }
    }

    private static XDocument LoadXml(ZipArchiveEntry part)
    {
        using var data = part.Open();
        using var xml = XmlReader.Create(data, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 20L * 1024 * 1024
        });
        return XDocument.Load(xml);
    }

    private static bool HasExternalFields(XDocument part)
    {
        var fields = new Stack<StringBuilder>();
        foreach (var element in part.Descendants())
        {
            switch (element.Name.LocalName)
            {
                case "altChunk":
                case "object":
                case "control":
                    return true;
                case "fldSimple" when IsExternalField(Attribute(element, "instr")):
                    return true;
                case "fldChar":
                    var kind = Attribute(element, "fldCharType");
                    if (kind == "begin")
                        fields.Push(new StringBuilder());
                    else if (kind == "end" && fields.TryPop(out var field) && IsExternalField(field.ToString()))
                        return true;
                    break;
                case "instrText" when fields.TryPeek(out var field):
                    field.Append(element.Value);
                    break;
            }
        }
        return fields.Any(field => IsExternalField(field.ToString()));
    }

    private static string? Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value;

    private static bool IsExternalField(string? code)
    {
        var instruction = code?.TrimStart() ?? "";
        var length = 0;
        while (length < instruction.Length && char.IsAsciiLetter(instruction[length]))
            length++;

        return instruction[..length].ToUpperInvariant() is
            "INCLUDETEXT" or "INCLUDEPICTURE" or "LINK" or "DDE" or "DDEAUTO" or "DATABASE" or "RD" or "IMPORT";
    }
}
