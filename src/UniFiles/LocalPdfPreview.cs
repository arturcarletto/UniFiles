using Windows.Data.Pdf;

namespace UniFiles;

internal static class LocalPdfPreview
{
    internal static async Task ShowAsync(Control owner, string path)
    {
        try
        {
            using var file = File.OpenRead(PdfReduction.LocalPath(path, false));
            if (file.Length > ReductionOptions.MaxInput) throw new IOException();
            using var stream = file.AsRandomAccessStream();
            var document = await PdfDocument.LoadFromStreamAsync(stream);
            using var dialog = new Form
            {
                Text = "Prévia local do PDF", ClientSize = new Size(800, 690),
                StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.Dpi
            };
            var picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
            var previous = MainWindow.MakeButton("Página anterior");
            var next = MainWindow.MakeButton("Página seguinte");
            var status = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
            var bar = MainWindow.Bar(previous, next, status);
            bar.Dock = DockStyle.Top;
            dialog.Controls.Add(picture);
            dialog.Controls.Add(bar);
            int index = 1;
            bool rendering = false;
            async Task Render()
            {
                rendering = true;
                previous.Enabled = next.Enabled = false;
                try
                {
                    var bitmap = await PageTab.Thumbnail(document, index, 1500);
                    picture.Image?.Dispose();
                    picture.Image = bitmap;
                    status.Text = $"Página {index} de {document.PageCount}";
                }
                catch (Exception) { status.Text = "Não foi possível abrir esta página."; }
                finally
                {
                    rendering = false;
                    previous.Enabled = index > 1;
                    next.Enabled = index < document.PageCount;
                }
            }

            dialog.FormClosing += (_, args) => args.Cancel = rendering && args.CloseReason == CloseReason.UserClosing;
            previous.Click += async (_, _) => { index--; await Render(); };
            next.Click += async (_, _) => { index++; await Render(); };
            dialog.Shown += async (_, _) => await Render();
            dialog.ShowDialog(owner);
            picture.Image?.Dispose();
        }
        catch (Exception) { MessageBox.Show(owner, "A prévia local do PDF está indisponível.", "UniFiles"); }
    }
}
