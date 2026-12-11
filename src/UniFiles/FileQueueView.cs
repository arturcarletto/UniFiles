using System.Drawing.Drawing2D;

namespace UniFiles;

internal sealed class FileQueueView : ListView
{
    private readonly ImageList icons = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly ToolTip pathTip = new() { ShowAlways = true };
    private readonly System.Windows.Forms.Timer hoverDelay = new() { Interval = Math.Max(1, SystemInformation.MouseHoverTime) };
    private ListViewItem? hovered;
    private Point hoverPoint;
    private bool customWidths;
    private bool refreshPending;

    internal FileQueueView()
    {
        Dock = DockStyle.Fill;
        AccessibleName = "Arquivos em ordem de saída";
        View = View.Details;
        MultiSelect = false;
        FullRowSelect = true;
        HideSelection = false;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;
        Columns.Add("Tipo");
        Columns.Add("Nome do arquivo");
        Columns.Add("Pasta de origem");
        ColumnWidthChanging += (_, _) => customWidths = true;
        ColumnWidthChanged += (_, e) =>
        {
            if (e.ColumnIndex != 2 || refreshPending || !IsHandleCreated || Disposing) return;
            // The native header can resize while an item is being detached.
            refreshPending = true;
            BeginInvoke(() => { refreshPending = false; if (!IsDisposed) RefreshFolders(); });
        };
        SizeChanged += (_, _) => FitColumns();
        hoverDelay.Tick += (_, _) =>
        {
            hoverDelay.Stop();
            if (hovered != null && HitTest(hoverPoint).Item == hovered)
                pathTip.Show(hovered.ToolTipText, this, hoverPoint.X, hoverPoint.Y + LogicalToDeviceUnits(20), 8000);
        };
        UpdateIcons();
        DpiChangedAfterParent += (_, _) => { UpdateIcons(); FitColumns(); };
    }

    private void FitColumns()
    {
        if (customWidths || ClientSize.Width <= 0) return;
        int type = LogicalToDeviceUnits(84);
        int remaining = Math.Max(LogicalToDeviceUnits(300), ClientSize.Width - type - SystemInformation.VerticalScrollBarWidth);
        Columns[0].Width = type;
        Columns[1].Width = remaining * 55 / 100;
        Columns[2].Width = remaining - Columns[1].Width;
    }

    private void UpdateIcons()
    {
        int size = LogicalToDeviceUnits(16);
        icons.Images.Clear();
        icons.ImageSize = new Size(size, size);
        foreach (var (format, color) in new[] { ("PDF", Color.Firebrick),
            ("JPG", Color.DarkGoldenrod), ("PNG", Color.SeaGreen) })
        {
            using var bitmap = new Bitmap(size, size);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size / 16f, size / 16f);
            using var fill = new SolidBrush(color);
            g.FillPolygon(fill, new Point[] { new(2,1), new(9,1), new(14,6), new(14,15), new(2,15) });
            g.DrawLines(Pens.White, new Point[] { new(9,2), new(9,6), new(13,6) });
            if (format is "PNG" or "JPG")
                g.DrawLines(Pens.White, new Point[] { new(4,12), new(7,9), new(9,11), new(11,9) });
            else
            {
                g.DrawLine(Pens.White,4,9,11,9);
                g.DrawLine(Pens.White,4,12,9,12);
            }
            icons.Images.Add(format,bitmap);
            // Materialize the native copy before disposing the drawing.
            _ = icons.Handle;
        }
        SmallImageList = icons;
    }

    internal void RefreshFolders()
    {
        foreach (ListViewItem row in Items) row.SubItems[2].Text = FolderLabel(row.Name);
    }

    private string FolderLabel(string path)
    {
        string folder = Path.GetDirectoryName(path) ?? "";
        int available = Columns[2].Width - LogicalToDeviceUnits(12);
        bool Fits(string value) => TextRenderer.MeasureText(value, Font, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width <= available;
        if (Fits(folder)) return folder;

        // Keep the distinguishing end of a long directory visible.
        for (int slash = folder.IndexOf('\\'); slash >= 0; slash = folder.IndexOf('\\', slash + 1))
        {
            string suffix = "…" + folder[slash..];
            if (Fits(suffix)) return suffix;
        }
        return Path.GetFileName(folder) is { Length: > 0 } name ? name : folder;
    }

    internal ListViewItem Row(string path)
    {
        string type = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        if (type == "JPEG") type = "JPG";
        var row = new ListViewItem(new[] { type, Path.GetFileName(path), FolderLabel(path) });
        row.ImageKey = type;
        row.Name = path;
        row.ToolTipText = path;
        return row;
    }

    internal int Selection => SelectedIndices.Count == 0 ? -1 : SelectedIndices[0];

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var row = HitTest(e.Location).Item;
        hoverPoint = e.Location;
        if (row == hovered) return;
        hoverDelay.Stop();
        pathTip.Hide(this);
        hovered = row;
        if (row != null) hoverDelay.Start();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoverDelay.Stop();
        hovered = null;
        pathTip.Hide(this);
    }

    internal void SelectRow(int index)
    {
        if (index < 0 || index >= Items.Count) return;
        Items[index].Selected = true;
        Items[index].Focused = true;
        Items[index].EnsureVisible();
        Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { SmallImageList = null; icons.Dispose(); hoverDelay.Dispose(); pathTip.Dispose(); }
        base.Dispose(disposing);
    }
}
