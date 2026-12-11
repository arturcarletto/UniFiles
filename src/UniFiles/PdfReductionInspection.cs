using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace UniFiles;

internal sealed class PdfReductionInspection
{
    private static readonly string[] SignaturePermissions = ["DocMDP", "UR", "UR3", "FieldMDP"];
    private static readonly string[] ImageMasks = ["Mask", "SMask", "Alternates"];
    private static readonly HashSet<string> ExternalOrExecutableActions =
        ["JavaScript", "Launch", "SubmitForm", "ImportData", "GoToR", "GoToE", "Rendition", "RichMediaExecute"];
    private readonly Dictionary<IndirectReference, ObjectToken> objects;
    private readonly List<DictionaryToken> signatureFields = [];
    internal HashSet<IndirectReference> Masks { get; } = [];
    internal PdfKind Kind { get; private set; }
    internal bool HasForm { get; }
    internal bool HasXfa { get; }
    internal bool ColorManaged { get; private set; }
    internal bool ActiveContent { get; private set; }
    internal bool HasEmbeddedFiles { get; private set; }
    internal bool HasOtherAnnotations { get; private set; }
    internal bool VisualContentAtRisk => HasEmbeddedFiles || HasOtherAnnotations;

    internal PdfReductionInspection(Dictionary<IndirectReference, ObjectToken> objects)
    {
        this.objects = objects;
        bool form = false, xfa = false, signed = false;
        int visited = 0;
        var pending = new Stack<IToken>(objects.Values.Select(x => x.Data));
        while (pending.TryPop(out var item))
        {
            if (++visited > 500_000) throw new ReductionLimitException();
            switch (item)
            {
                case ArrayToken array:
                    foreach (var child in array.Data) pending.Push(child);
                    break;
                case StreamToken stream:
                    ActiveContent |= stream.StreamDictionary.Data.ContainsKey("F");
                    pending.Push(stream.StreamDictionary);
                    break;
                case DictionaryToken dictionary:
                    var data = dictionary.Data;
                    HasEmbeddedFiles |= data.ContainsKey("EmbeddedFiles") || data.ContainsKey("EF") ||
                        data.ContainsKey("AF") || IsName(data.GetValueOrDefault("Subtype"), "FileAttachment");
                    HasOtherAnnotations |= data.ContainsKey("Rect") &&
                        Resolve(data.GetValueOrDefault("Subtype")) is NameToken subtype &&
                        (subtype.Data != "Widget" && (subtype.Data != "Link" || data.ContainsKey("AP")));
                    ActiveContent |= data.ContainsKey("JS") || data.ContainsKey("JavaScript") ||
                        IsName(data.GetValueOrDefault("Subtype"), "RichMedia") ||
                        Resolve(data.GetValueOrDefault("S")) is NameToken action && ExternalOrExecutableActions.Contains(action.Data) ||
                        ContainsExternalAutomaticAction(data.GetValueOrDefault("OpenAction")) ||
                        data.TryGetValue("AA", out var automatic) && Resolve(automatic) is DictionaryToken actions &&
                        actions.Data.Values.Any(ContainsExternalAutomaticAction);
                    form |= data.ContainsKey("AcroForm") || IsName(data.GetValueOrDefault("Subtype"), "Widget");
                    xfa |= data.ContainsKey("XFA");
                    ColorManaged |= data.ContainsKey("OutputIntents") || data.ContainsKey("DefaultRGB") ||
                        data.ContainsKey("DefaultGray") || data.ContainsKey("Group");
                    signed |= data.ContainsKey("ByteRange") || SignaturePermissions.Any(data.ContainsKey) ||
                        IsName(data.GetValueOrDefault("Type"), "Sig") || IsName(data.GetValueOrDefault("Type"), "DocTimeStamp");
                    if (IsName(data.GetValueOrDefault("FT"), "Sig")) signatureFields.Add(dictionary);
                    foreach (var key in ImageMasks)
                        if (data.TryGetValue(key, out var mask)) CollectMasks(mask);
                    foreach (var child in data.Values) pending.Push(child);
                    break;
            }
        }
        signed |= HasSignatureValue();
        HasForm = form;
        HasXfa = xfa;
        Kind = signed ? PdfKind.Signed : xfa ? PdfKind.Xfa : signatureFields.Count > 0 ? PdfKind.EmptySignature :
            form ? PdfKind.AcroForm : PdfKind.Standard;
    }

    private bool IsName(IToken? token, string name) => Resolve(token) is NameToken value && value.Data == name;

    private bool ContainsExternalAutomaticAction(IToken? token) =>
        Resolve(token) is DictionaryToken action && (action.Data.ContainsKey("Next") ||
            Resolve(action.Data.GetValueOrDefault("S")) is NameToken { Data: not "GoTo" });

    private IToken? Resolve(IToken? token)
    {
        for (int i = 0; token is IndirectReferenceToken reference; i++)
        {
            if (i == 64 || !objects.TryGetValue(reference.Data, out var item)) throw new InvalidDataException();
            token = item.Data;
        }
        return token;
    }

    private bool HasSignatureValue()
    {
        var seen = new HashSet<DictionaryToken>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<DictionaryToken>(signatureFields);
        while (pending.TryPop(out var field))
        {
            if (!seen.Add(field)) continue;
            if (Resolve(field.Data.GetValueOrDefault("V")) is not (null or NullToken) ||
                Resolve(field.Data.GetValueOrDefault("DV")) is not (null or NullToken)) return true;
            var kids = Resolve(field.Data.GetValueOrDefault("Kids"));
            if (kids is null or NullToken) continue;
            if (kids is not ArrayToken array) throw new InvalidDataException();
            foreach (var child in array.Data)
                pending.Push(Resolve(child) as DictionaryToken ?? throw new InvalidDataException());
        }
        // Some widgets inherit their field type through /Parent instead of appearing in /Kids.
        foreach (var item in objects.Values)
        {
            if (item.Data is not DictionaryToken dictionary ||
                Resolve(dictionary.Data.GetValueOrDefault("V")) is null or NullToken) continue;
            for (int depth = 0; Resolve(dictionary.Data.GetValueOrDefault("Parent")) is DictionaryToken parent; depth++)
            {
                if (depth == 64) throw new InvalidDataException();
                if (seen.Contains(parent)) return true;
                dictionary = parent;
            }
        }
        return false;
    }

    private void CollectMasks(IToken mask)
    {
        // /Alternates can refer to image dictionaries through an array of dictionaries.
        var pending = new Stack<IToken>();
        pending.Push(mask);
        int steps = 0;
        while (pending.TryPop(out var item))
        {
            if (++steps > 1000) throw new ReductionLimitException();
            if (item is IndirectReferenceToken reference && Masks.Add(reference.Data) && Resolve(reference) is { } target)
                pending.Push(target);
            if (item is DictionaryToken dictionary && dictionary.Data.TryGetValue("Image", out var image))
                pending.Push(image);
            if (item is ArrayToken array)
                foreach (var entry in array.Data) pending.Push(entry);
        }
    }
}
