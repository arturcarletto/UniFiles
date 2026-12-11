using System.Drawing.Drawing2D;
using System.Drawing.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.AcroForms.Fields;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace UniFiles;

internal sealed record VisualField(RectangleF Area, string? Text, bool Multiline, bool? Checked, bool Radio, int Rotation);
internal sealed record VisualFieldRead(Dictionary<int, List<VisualField>> Fields, ReductionCause? Error = null, int Page = 0);

internal static class VisualFields
{
    internal static VisualFieldRead Read(PdfDocument pdf, Dictionary<IndirectReference, ObjectToken> objects, bool hasForm)
    {
        var pages = new Dictionary<int, List<VisualField>>();
        if (!hasForm) return new(pages);
        try
        {
            if (!pdf.TryGetForm(out var form)) return new(pages, ReductionCause.VisualFieldUnsupported);
            var pending = new Stack<AcroFieldBase>(form.Fields);
            int count = 0;
            while (pending.TryPop(out var field))
            {
                if (++count > 4000) return new(pages, ReductionCause.ResourceLimit);
                if (field is AcroNonTerminalField group)
                {
                    foreach (var child in group.Children) pending.Push(child);
                    continue;
                }
                if (field is AcroSignatureField or AcroPushButtonField) continue;
                var dictionary = field.Dictionary.Data;
                var annotationFlags = dictionary.GetValueOrDefault("F");
                if (annotationFlags is IndirectReferenceToken refFlags)
                    annotationFlags = objects.GetValueOrDefault(refFlags.Data)?.Data;
                if (annotationFlags is not (null or NumericToken)) return new(pages, ReductionCause.VisualFieldUnsupported);
                if (annotationFlags is NumericToken flag && (flag.Int & (1 | 2 | 32)) != 0) continue;

                string? text = null;
                bool multiline = false;
                bool? mark = null;
                bool radio = false;
                switch (field)
                {
                    case AcroTextField filled when !string.IsNullOrWhiteSpace(filled.Value):
                        if ((filled.Flags & (AcroTextFieldFlags.Password | AcroTextFieldFlags.FileSelect |
                            AcroTextFieldFlags.Comb | AcroTextFieldFlags.RichText)) != 0)
                            return new(pages, ReductionCause.VisualFieldUnsupported, field.PageNumber ?? 0);
                        text = filled.Value;
                        multiline = filled.IsMultiline;
                        break;
                    case AcroTextField:
                        continue;
                    case AcroCheckboxField checkbox:
                        mark = checkbox.IsChecked;
                        break;
                    case AcroRadioButtonField button:
                        mark = button.IsSelected;
                        radio = true;
                        break;
                    case AcroComboBoxField combo when combo.SelectedOptions.Count == 1:
                        string selected = combo.SelectedOptions[0];
                        var label = combo.Options.Where(choice => choice.ExportValue == selected ||
                            choice.Name == selected).Select(choice => choice.Name).Distinct().Take(2).ToArray();
                        if (label.Length > 1) return new(pages, ReductionCause.VisualFieldUnsupported, field.PageNumber ?? 0);
                        text = label.Length == 1 ? label[0] : selected;
                        break;
                    case AcroComboBoxField combo when combo.SelectedOptions.Count == 0:
                    case AcroListBoxField list when list.SelectedOptions.Count == 0:
                        continue;
                    default:
                        return new(pages, ReductionCause.VisualFieldUnsupported, field.PageNumber ?? 0);
                }
                if (text != null && !SupportedText(text))
                    return new(pages, ReductionCause.VisualFieldUnsupported, field.PageNumber ?? 0);
                if (field.PageNumber is not int page || page < 1 || page > pdf.NumberOfPages ||
                    field.Bounds is not { } bounds)
                    return new(pages, ReductionCause.VisualFieldMissing, field.PageNumber ?? 0);
                var sourcePage = pdf.GetPage(page);
                var area = InVisiblePage(bounds, sourcePage.CropBox.Bounds, sourcePage.Rotation.Value);
                if (area.IsEmpty || area.Left < -0.002f || area.Top < -0.002f ||
                    area.Right > 1.002f || area.Bottom > 1.002f)
                    return new(pages, ReductionCause.VisualFieldMissing, page);
                if (!pages.TryGetValue(page, out var fields)) pages[page] = fields = [];
                if (fields.Any(other => other.Area.IntersectsWith(area)))
                    return new(pages, ReductionCause.VisualFieldUnsupported, page);
                fields.Add(new(area, text, multiline, mark, radio, sourcePage.Rotation.Value));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or
            UglyToad.PdfPig.Core.PdfDocumentFormatException or NotSupportedException)
        {
            return new(pages, ReductionCause.VisualFieldUnsupported);
        }
        return new(pages);
    }

    private static bool SupportedText(string text) => text.Length <= 1000 && text.All(c =>
        c is '\r' or '\n' || (!char.IsControl(c) &&
        (c <= '\u024f' || c is '’' or '‘' or '“' or '”' or '–' or '—' or '…' or '€')));

    private static RectangleF InVisiblePage(PdfRectangle field, PdfRectangle crop, int rotation)
    {
        if (crop.Width <= 0 || crop.Height <= 0 || field.Width <= 0 || field.Height <= 0) return RectangleF.Empty;
        var a = Rotate((field.Left - crop.Left) / crop.Width, (crop.Top - field.Top) / crop.Height, rotation);
        var b = Rotate((field.Right - crop.Left) / crop.Width, (crop.Top - field.Bottom) / crop.Height, rotation);
        return RectangleF.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }

    private static PointF Rotate(double x, double y, int rotation) => ((rotation % 360 + 360) % 360) switch
    {
        90 => new((float)(1 - y), (float)x),
        180 => new((float)(1 - x), (float)(1 - y)),
        270 => new((float)y, (float)(1 - x)),
        _ => new((float)x, (float)y)
    };

    internal static bool Draw(Bitmap page, IReadOnlyList<VisualField> fields, double pixelsPerPoint)
    {
        // Sample the widget background before drawing and keep the original border intact.
        var boxes = fields.Select(field =>
        {
            var area = field.Area;
            var pixels = RectangleF.FromLTRB(area.Left * page.Width, area.Top * page.Height,
                area.Right * page.Width, area.Bottom * page.Height);
            int margin = (int)Math.Clamp(Math.Round(pixelsPerPoint), 1, 4);
            pixels.Inflate(-margin, -margin);
            var color = page.GetPixel(Math.Clamp((int)pixels.Right - 1, 0, page.Width - 1),
                Math.Clamp((int)pixels.Top + 1, 0, page.Height - 1));
            return (Field: field, Rect: pixels, Color: Color.FromArgb(color.R, color.G, color.B));
        }).ToArray();

        using var destination = Graphics.FromImage(page);
        foreach (var box in boxes)
        {
            var placement = box.Rect;
            int rotation = (box.Field.Rotation % 360 + 360) % 360;
            bool quarterTurn = rotation is 90 or 270;
            var rect = new Rectangle(
                0, 0, (int)(quarterTurn ? placement.Height : placement.Width),
                (int)(quarterTurn ? placement.Width : placement.Height));
            if (rect.Width < 10 || rect.Height < 10) return false;
            using var patch = new Bitmap(rect.Width, rect.Height);
            using var graphics = Graphics.FromImage(patch);
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var background = new SolidBrush(box.Color);
            Color color = box.Color.GetBrightness() < .48 ? Color.White : Color.Black;
            using var foreground = new SolidBrush(color);
            graphics.FillRectangle(background, rect);
            if (box.Field.Checked == true && box.Field.Radio)
            {
                float diameter = Math.Min(rect.Width, rect.Height) * .43f;
                graphics.FillEllipse(foreground, rect.Left + (rect.Width - diameter) / 2,
                    rect.Top + (rect.Height - diameter) / 2, diameter, diameter);
            }
            else if (box.Field.Checked == true)
            {
                using var stroke = new Pen(color, Math.Max(1.5f, Math.Min(rect.Height, rect.Width) / 9));
                graphics.DrawLines(stroke, new PointF[] { new(rect.Left + rect.Width * .18f, rect.Top + rect.Height * .52f),
                    new(rect.Left + rect.Width * .4f, rect.Top + rect.Height * .76f),
                    new(rect.Left + rect.Width * .82f, rect.Top + rect.Height * .22f) });
            }
            if (box.Field.Text is { } text)
            {
                var inset = new RectangleF(rect.X + 1, rect.Y, rect.Width - 2, rect.Height);
                using var fmt = new StringFormat(box.Field.Multiline ? StringFormat.GenericDefault : StringFormat.GenericTypographic);
                fmt.FormatFlags |= StringFormatFlags.LineLimit;
                if (!box.Field.Multiline) fmt.FormatFlags |= StringFormatFlags.NoWrap;
                fmt.LineAlignment = box.Field.Multiline ? StringAlignment.Near : StringAlignment.Center;
                bool fits = false;
                float largest = (float)Math.Min(rect.Height * .78, pixelsPerPoint * 12);
                float smallest = (float)Math.Max(9, 6 * pixelsPerPoint);
                for (float size = largest; size >= smallest; size -= 1)
                {
                    using var font = new Font("Segoe UI", size, GraphicsUnit.Pixel);
                    var dimensions = graphics.MeasureString(text, font, inset.Size, fmt, out int characters, out _);
                    if (characters != text.Length || dimensions.Width > inset.Width + .1f ||
                        dimensions.Height > inset.Height + .1f) continue;
                    graphics.DrawString(text, font, foreground, inset, fmt);
                    fits = true;
                    break;
                }
                if (!fits) return false;
            }
            graphics.Flush();
            patch.RotateFlip(rotation switch
            {
                90 => RotateFlipType.Rotate90FlipNone,
                180 => RotateFlipType.Rotate180FlipNone,
                270 => RotateFlipType.Rotate270FlipNone,
                _ => RotateFlipType.RotateNoneFlipNone
            });
            destination.DrawImage(patch, placement);
        }
        return true;
    }
}

