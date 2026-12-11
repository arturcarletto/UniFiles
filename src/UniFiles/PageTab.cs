using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace UniFiles;

internal sealed class PageTab : TabPage
{
    private readonly MainWindow host;
    private readonly ListBox list = new() { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed,
        SelectionMode = SelectionMode.MultiExtended, IntegralHeight = false, AllowDrop = true, AccessibleName = "Prévia em ordem de saída" };
    private readonly TextBox range = new() { Width = 155, PlaceholderText = "Ex.: 2, 5-7", AccessibleName = "Intervalo de páginas originais" };
    private readonly Label info = new() { AutoSize = true, Text = "Abra um PDF para organizar as páginas." };
    private readonly Button extract = MainWindow.MakeButton("Extrair intervalo"), rotate = MainWindow.MakeButton("↻ Girar 90°"),
        remove = MainWindow.MakeButton("− Remover"), up = MainWindow.MakeButton("↑ Mover"), down = MainWindow.MakeButton("↓ Mover"),
        save = MainWindow.MakeButton("Salvar nova cópia…");
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 80 };
    private readonly Dictionary<int, Bitmap> cache = new();
    private readonly Dictionary<int, string> errors = new();
    private PdfDocument? renderer;
    private FileStream? guard;
    private string source = "";
    private bool rendering;
    private Point dragStart;
    private readonly string dragId = Guid.NewGuid().ToString();
    private const string DragFormat = "UniFiles.Pages";

    public PageTab(MainWindow host) : base("Organizar páginas")
    {
        this.host = host;
        Padding = new Padding(12);
        var open = MainWindow.MakeButton("＋ Abrir PDF…");
        var header = MainWindow.Bar(open, new Label { Text = "Páginas originais", AutoSize = true, Anchor = AnchorStyles.Left }, range, extract);
        var footer = MainWindow.Bar(up, down, rotate, remove, save);
        save.Font = new Font(host.Font, FontStyle.Bold);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        foreach (var height in new[] {0,100,0,0}) layout.RowStyles.Add(new RowStyle(height == 0 ? SizeType.AutoSize : SizeType.Percent, height));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.Controls.Add(header,0,0); layout.Controls.Add(list,0,1); layout.Controls.Add(footer,0,2); layout.Controls.Add(info,0,3);
        Controls.Add(layout);
        list.ItemHeight = host.LogicalToDeviceUnits(104);
        list.DpiChangedAfterParent += (_,_) => list.ItemHeight = list.LogicalToDeviceUnits(104);
        open.Click += async (_,_) => await Open();
        extract.Click += (_,_) =>
        {
            try { Replace(PdfTasks.Extract(Pages(),range.Text)); }
            catch (FormatException ex) { info.Text = ex.Message; range.Focus(); }
        };
        save.Click += async (_,_) =>
        {
            var output = MainWindow.NewPdf(this, Path.GetFileNameWithoutExtension(source) + " - páginas.pdf");
            if (output == null) return;
            var pages = Pages();
            await host.Operate(async () =>
            {
                await Task.Run(() => PdfTasks.Organize(source, pages, output, host.Token));
                info.Text = $"Salvo: {output}";
            }, Path.GetFileName(source));
        };
        rotate.Click += (_,_) =>
        {
            var selected = Selected();
            Replace(Pages().Select(p => selected.Contains(p.Original) ? p with { Angle = (p.Angle+90)%360 } : p), selected);
        };
        remove.Click += (_,_) => { var selected = Selected(); Replace(Pages().Where(p => !selected.Contains(p.Original))); };
        up.Click += (_,_) => MovePages(-1);
        down.Click += (_,_) => MovePages(1);
        list.MouseDown += (_,e) => dragStart = e.Location;
        list.MouseMove += (_,e) =>
        {
            if (e.Button == MouseButtons.Left && list.SelectedIndices.Count > 0 &&
                (Math.Abs(e.X-dragStart.X) >= SystemInformation.DragSize.Width || Math.Abs(e.Y-dragStart.Y) >= SystemInformation.DragSize.Height))
                list.DoDragDrop(new DataObject(DragFormat, dragId), DragDropEffects.Move);
        };
        list.DragOver += (_,e) => e.Effect = Equals(e.Data?.GetData(DragFormat), dragId) ? DragDropEffects.Move : DragDropEffects.None;
        list.DragDrop += (_,e) =>
        {
            if (!Equals(e.Data?.GetData(DragFormat), dragId)) return;
            var point = list.PointToClient(new Point(e.X,e.Y));
            int i = list.IndexFromPoint(point);
            if (i < 0) i = list.Items.Count;
            else if (point.Y > list.GetItemRectangle(i).Top + list.ItemHeight/2) i++;
            var selected = Selected();
            var pages = Pages();
            int at = pages.Take(i).Count(p => !selected.Contains(p.Original));
            var moved = pages.Where(p => !selected.Contains(p.Original)).ToList();
            moved.InsertRange(at, pages.Where(p => selected.Contains(p.Original)));
            Replace(moved, selected);
        };
        range.TextChanged += (_,_) => Buttons();
        list.SelectedIndexChanged += (_,_) => Buttons();
        list.DrawItem += Draw;
        timer.Tick += async (_,_) => await RenderVisible();
        VisibleChanged += (_,_) => timer.Enabled = Visible && !IsDisposed;
        Buttons();
    }

    internal PageItem[] Pages() => list.Items.Cast<PageItem>().ToArray();
    private HashSet<int> Selected() => list.SelectedItems.Cast<PageItem>().Select(p => p.Original).ToHashSet();

    private async Task Open()
    {
        using var dlg = new OpenFileDialog { Filter = "Documento PDF (*.pdf)|*.pdf" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string file = dlg.FileName;
        await host.Operate(async () =>
        {
            FileStream? next = File.OpenRead(PdfReduction.LocalPath(file, false));
            try
            {
                int count = await Task.Run(() => PdfTasks.Inspect(next));
                var doc = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(file));
                if (doc.PageCount != count) throw new IOException("Não foi possível conferir a prévia.");
                host.Token.ThrowIfCancellationRequested();
                renderer = doc;
                guard?.Dispose(); guard = next; next = null;
                source = file;
                ClearCache(); range.Clear();
                Replace(Enumerable.Range(1,count).Select(i => new PageItem(i)));
            }
            finally { next?.Dispose(); }
        }, Path.GetFileName(file));
    }

    internal void Replace(IEnumerable<PageItem> pages, HashSet<int>? selection = null)
    {
        var items = pages.ToArray();
        int top = Math.Max(0,list.TopIndex);
        list.BeginUpdate();
        try
        {
            list.Items.Clear(); list.Items.AddRange(items);
            for (int i=0; i<items.Length; i++)
                if (selection?.Contains(items[i].Original) == true) list.SetSelected(i,true);
        }
        finally { list.EndUpdate(); }
        if (selection != null && items.Length > 0) list.TopIndex = Math.Min(top,items.Length-1);
        info.Text = $"{Path.GetFileName(source)} · {items.Length} página(s) na prévia";
        Buttons();
    }

    internal void MovePages(int direction)
    {
        var pages = Pages();
        var selected = Selected();
        var indices = list.SelectedIndices.Cast<int>().ToArray();
        if (direction > 0) Array.Reverse(indices);
        foreach (int i in indices)
            (pages[i],pages[i+direction]) = (pages[i+direction],pages[i]);
        Replace(pages,selected);
    }

    private void Buttons()
    {
        int n = list.Items.Count, s = list.SelectedIndices.Count;
        extract.Enabled = n > 0 && !string.IsNullOrWhiteSpace(range.Text);
        rotate.Enabled = s > 0;
        remove.Enabled = s > 0 && s < n;
        up.Enabled = s > 0 && !list.GetSelected(0);
        down.Enabled = s > 0 && !list.GetSelected(n-1);
        save.Enabled = n > 0;
    }

    private async Task RenderVisible()
    {
        var doc = renderer;
        if (rendering || doc == null || list.Items.Count == 0 || !Visible) return;
        int start = Math.Max(0,list.TopIndex), end = Math.Min(list.Items.Count,start+list.ClientSize.Height/list.ItemHeight+2);
        for (int i=start; i<end; i++)
        {
            int original = ((PageItem)list.Items[i]).Original;
            if (cache.ContainsKey(original) || errors.ContainsKey(original)) continue;
            rendering = true;
            try
            {
                using var image = await Thumbnail(doc, original);
                if (doc != renderer || IsDisposed) return;
                if (cache.Count >= Math.Max(32,2*(end-start)))
                {
                    var key = cache.Keys.First(k => !Enumerable.Range(start,end-start).Any(j => j < list.Items.Count && ((PageItem)list.Items[j]).Original == k));
                    cache[key].Dispose(); cache.Remove(key);
                }
                cache[original] = new Bitmap(image);
            }
            catch (Exception ex) { if (doc == renderer && !IsDisposed) errors[original] = ex.Message; }
            finally { rendering = false; if (!IsDisposed) list.Invalidate(); }
            break;
        }
    }

    internal static async Task<Bitmap> Thumbnail(PdfDocument doc, int original, int maxPixels = 200)
    {
        using var page = doc.GetPage((uint)(original-1));
        using var buffer = new InMemoryRandomAccessStream();
        double scale = maxPixels / Math.Max(page.Size.Width,page.Size.Height);
        await page.RenderToStreamAsync(buffer, new PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1,page.Size.Width*scale), DestinationHeight = (uint)Math.Max(1,page.Size.Height*scale) });
        buffer.Seek(0);
        using var stream = buffer.AsStreamForRead();
        using var image = Image.FromStream(stream);
        return new Bitmap(image);
    }

    private void Draw(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= list.Items.Count) return;
        var p = (PageItem)list.Items[e.Index];
        e.DrawBackground();
        int side = e.Bounds.Height-8, x = e.Bounds.Left+4, y = e.Bounds.Top+4;
        if (cache.TryGetValue(p.Original,out var image))
        {
            var state = e.Graphics.Save();
            e.Graphics.TranslateTransform(x+side/2f,y+side/2f);
            e.Graphics.RotateTransform(p.Angle);
            float scale = (float)side/Math.Max(image.Width,image.Height);
            e.Graphics.DrawImage(image,-image.Width*scale/2,-image.Height*scale/2,image.Width*scale,image.Height*scale);
            e.Graphics.Restore(state);
        }
        string caption = $"{e.Index+1}.   {p}";
        if (errors.ContainsKey(p.Original)) caption += " · Prévia indisponível. Confira esta página no original.";
        TextRenderer.DrawText(e.Graphics,caption,e.Font,new Rectangle(x+side+10,y,e.Bounds.Width-side-18,side),e.ForeColor,TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        e.DrawFocusRectangle();
    }

    private void ClearCache() { foreach (var image in cache.Values) image.Dispose(); cache.Clear(); errors.Clear(); }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); renderer = null; guard?.Dispose(); ClearCache(); }
        base.Dispose(disposing);
    }
}
