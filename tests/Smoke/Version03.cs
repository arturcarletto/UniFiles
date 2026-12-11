using System.Drawing.Imaging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using UniFiles;
using Windows.Storage;

internal static class Version03
{
    internal static void Run(string temp, string a, string b)
    {
        var mixed = new[] { b, Path.Combine(temp,"art.png"), a };
        var eight = Path.Combine(temp,"eight.pdf");
        var organized = Path.Combine(temp,"organized.pdf");
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (int i=1; i<=8; i++)
            builder.AddPage(300,450).AddText($"Page{i}",24,new PdfPoint(30,300),font);
        File.WriteAllBytes(eight,builder.Build());
        var initial = Enumerable.Range(1,8).Select(n => new PageItem(n)).ToArray();
        foreach (var invalid in new[] {"","2,","0","9","5-2","2,2","1-999999999","a"})
        {
            try { PdfTasks.Extract(initial,invalid); throw new Exception("Intervalo aceito: "+invalid); }
            catch (FormatException) { }
        }
        var preview = PdfTasks.Extract(initial,"2, 5-7");
        Require(preview.Select(p=>p.Original).SequenceEqual([2,5,6,7]),"extract original page numbers");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainWindow();
                form.AddFiles(mixed); form.ClearQueue();
                Require(form.QueuePaths.Length == 0,"clear mixed queue");
                form.UndoClear(); Require(form.QueuePaths.SequenceEqual(mixed),"restore exact mixed queue");
                var reduce = form.Controls.OfType<TabControl>().Single().TabPages.OfType<ReduceTab>().Single();
                reduce.AddFiles([a, b]);
                var reduceList = reduce.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<ListView>().Single();
                Require(reduceList.Items.Count == 2 && reduceList.Items.Cast<ListViewItem>().All(row =>
                    row.SubItems[1].Text != "—" && row.SubItems[2].Text == "—"), "original size populated immediately in reduction queue");
                var tab = form.Controls.OfType<TabControl>().Single().TabPages.OfType<PageTab>().Single();
                tab.Replace(preview.Select(p=>p.Original == 5 ? p with {Angle=90} : p), [5]);
                tab.MovePages(-1);
                preview = tab.Pages();
                Require(preview.Select(p=>p.Original).SequenceEqual([5,2,6,7]),"preview reordered with move button operation");
            }
            catch(Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure != null) throw new Exception("WinForms test failed",failure);
        PdfTasks.Organize(eight,preview,organized);
        using (var pdf = PdfDocument.Open(organized))
        {
            Require(pdf.GetPages().Select(p=>p.Text).SequenceEqual(["Page5","Page2","Page6","Page7"]),"saved order matches preview");
            Require(pdf.GetPages().Select(p=>p.Rotation.Value).SequenceEqual([90,0,0,0]),"only original page 5 rotated");
        }
        using (var thumb = Render(organized))
            Require(thumb.Width>thumb.Height,"Windows rendered rotated page thumbnail");
        var folder = Directory.CreateDirectory(Path.Combine(temp,"batch")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(temp,"other")).FullName;
        var same = Path.Combine(other,Path.GetFileName(a)); File.Copy(b,same);
        string first = PdfTasks.SaveBatchItem(a,folder).GetAwaiter().GetResult();
        string second = PdfTasks.SaveBatchItem(same,folder).GetAwaiter().GetResult();
        Require(first != second && File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(a)) &&
            File.ReadAllBytes(second).SequenceEqual(File.ReadAllBytes(b)),"batch collision preserves names and both contents");

        var scan = Path.Combine(temp,"scan.pdf"); var reduced = Path.Combine(temp,"reduced.pdf");
        using var image = new Bitmap(2800,1400);
        using (var g = Graphics.FromImage(image))
        using (var type = new Font("Segoe UI",88))
        {
            g.Clear(Color.White);
            for (int i=0;i<12;i++) g.DrawString("Amostra 0123456789",type,Brushes.Black,i%2*150, i*135);
        }
        using var data = new MemoryStream(); image.Save(data,ImageFormat.Jpeg);
        var sheet = new PdfDocumentBuilder(); var page = sheet.AddPage(600,800);
        page.AddJpeg(data.ToArray(),new PdfRectangle(20,200,580,480));
        page.AddText("Selectable",24,new PdfPoint(24,510),sheet.AddStandard14Font(Standard14Font.Helvetica));
        page.DrawLine(new PdfPoint(10,30),new PdfPoint(400,30),3);
        File.WriteAllBytes(scan,sheet.Build());
        var stats = PdfReduction.Run(scan,reduced,false);
        Console.WriteLine($"Scan: {stats.Original} -> {stats.Candidate} bytes");
        Require(stats.Saved && stats.Candidate == new FileInfo(reduced).Length && stats.Original == new FileInfo(scan).Length,"scan reduced in bytes");
        using (var pdf = PdfDocument.Open(reduced))
        {
            var p = pdf.GetPage(1);
            Require(pdf.NumberOfPages == 1 && p.Text == "Selectable" && p.Paths.Count>0,"selectable text, vector line and page count preserved");
        }
        using var before = Render(scan); using var after = Render(reduced);
        long difference = 0, ink = 0;
        for (int y=0;y<before.Height;y++)
            for (int x=0;x<before.Width;x++)
            {
                int original = before.GetPixel(x,y).R;
                difference += Math.Abs(original-after.GetPixel(x,y).R);
                ink += 255-original;
            }
        Require(ink>0 && difference < ink*0.15,"rendered scan retains contrast and content");
        if (Environment.GetEnvironmentVariable("UNIFILES_SMOKE_ARTIFACTS") is { Length: > 0 } artifacts)
        {
            Directory.CreateDirectory(artifacts);
            File.Copy(eight,Path.Combine(artifacts,"Oito-paginas.pdf"),true);
            File.Copy(scan,Path.Combine(artifacts,"Digitalizacao.pdf"),true);
            after.Save(Path.Combine(artifacts,"preview.png"),ImageFormat.Png);
        }
        string skipped = Path.Combine(temp,"compact-output.pdf");
        var compact = PdfReduction.RunAsync(a,skipped,new(ReductionOptions.SedTarget, ImageQuality.Balanced)).GetAwaiter().GetResult();
        Console.WriteLine($"Compact: {compact.Original} -> {compact.Candidate} bytes");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { PdfTasks.Organize(eight,preview,skipped,cancel.Token); throw new Exception("Cancel ignored"); }
        catch (OperationCanceledException) { }
        Require(!File.Exists(skipped) && !Directory.EnumerateFiles(temp,".unifiles-*.tmp").Any(),"canceled operation leaves no output or temporary");
        Require(compact.Status == ReductionStatus.AlreadyWithinTarget && !File.Exists(skipped),"compact PDF produces no larger copy");
    }

    private static Bitmap Render(string path) => RenderAsync(path).GetAwaiter().GetResult();
    private static async Task<Bitmap> RenderAsync(string path)
    {
        var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        return await PageTab.Thumbnail(doc,1,1000);
    }

    private static void Require(bool ok,string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS "+label);
    }
}

