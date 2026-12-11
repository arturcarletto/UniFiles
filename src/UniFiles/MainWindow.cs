namespace UniFiles;

internal sealed class MainWindow : Form
{
    private readonly FileQueueView files = new();
    private readonly Button add = MakeButton("＋ Adicionar arquivos…");
    private readonly Button up = MakeButton("↑ Subir");
    private readonly Button down = MakeButton("↓ Descer");
    private readonly Button remove = MakeButton("− Remover selecionado");
    private readonly Button merge = MakeButton("Salvar como PDF");
    private readonly Button open = MakeButton("Abrir resultado");
    private readonly Label status = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button clear = MakeButton("Limpar fila"), undo = MakeButton("Desfazer");
    private readonly CheckBox batch = new() { Text = "Um PDF por arquivo", AutoSize = true };
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill, AccessibleName = "Tarefas" };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = 12, Style = ProgressBarStyle.Marquee, Visible = false };
    private readonly Button cancel = MakeButton("Cancelar operação");
    private CancellationTokenSource? cancellation;
    internal CancellationToken Token => cancellation?.Token ?? CancellationToken.None;
    private ListViewItem[]? cleared;
    private int clearedSelection;
    private string? lastOutput;
    private bool working;
    private readonly ToolStripMenuItem updates = new("Verificar atualizações…") { ToolTipText = "Consulta apenas versões no GitHub. Nenhum documento é enviado." };

    public MainWindow()
    {
        Text = "UniFiles";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(800, 490);
        MinimumSize = new Size(620, 420);
        Font = new Font("Segoe UI", 10);
        merge.Font = new Font(Font, FontStyle.Bold);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 6
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var row in new[] { 0, 0, 0, 100, 0, 0 })
            layout.RowStyles.Add(row == 0 ? new RowStyle(SizeType.AutoSize) : new RowStyle(SizeType.Percent, row));
        layout.Controls.Add(new Label { Text = "Criar PDF", AutoSize = true, Font = new Font("Segoe UI", 20, FontStyle.Bold) }, 0, 0);
        layout.Controls.Add(new Label { Text = "Adicione ou arraste PDF, JPG, JPEG ou PNG na ordem desejada.", Dock = DockStyle.Fill, AutoSize = true }, 0, 1);
        layout.Controls.Add(Bar(add, up, down, remove, clear, undo), 0, 2);
        layout.Controls.Add(files, 0, 3);
        layout.Controls.Add(Bar(batch, merge, open), 0, 4);
        layout.Controls.Add(status, 0, 5);
        var convert = new TabPage("Unir e converter") { AllowDrop = true };
        convert.Controls.Add(layout);
        tabs.TabPages.Add(convert);
        tabs.TabPages.Add(new PageTab(this));
        tabs.TabPages.Add(new ReduceTab(this));
        Controls.Add(tabs);
        Controls.Add(progress);
        cancel.Dock = DockStyle.Bottom; cancel.Visible = false;
        Controls.Add(cancel);
        var menu = new MenuStrip { ShowItemToolTips = true };
        var help = new ToolStripMenuItem("Ajuda");
        help.DropDownItems.Add(updates);
        menu.Items.Add(help);
        Controls.Add(menu);
        MainMenuStrip = menu;
        updates.Click += async (_, _) => await CheckUpdatesAsync();
        cancel.Click += (_,_) => { cancellation?.Cancel(); cancel.Enabled = false; cancel.Text = "Cancelando…"; };
        clear.Click += (_, _) => ClearQueue();
        undo.Click += (_, _) => UndoClear();
        batch.CheckedChanged += (_, _) => QueueChanged();

        add.Click += (_, _) => PickFiles();
        up.Click += (_, _) => MoveSelected(-1);
        down.Click += (_, _) => MoveSelected(1);
        remove.Click += (_, _) => RemoveSelected();
        merge.Click += async (_, _) => await SaveAsync();
        open.Click += async (_, _) => { if (lastOutput is { } path) await LocalPdfPreview.ShowAsync(this, path); };
        files.SelectedIndexChanged += (_, _) => UpdateButtons();
        DragEventHandler dragEnter = (_, e) =>
        {
            if (!working && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
                e.Effect = DragDropEffects.Copy;
        };
        DragEventHandler dragDrop = (_, e) =>
        {
            if (!working && e.Data?.GetData(DataFormats.FileDrop) is string[] paths)
                AddFiles(paths);
        };
        convert.DragEnter += dragEnter;
        convert.DragDrop += dragDrop;
        files.AllowDrop = true;
        files.DragEnter += dragEnter;
        files.DragDrop += dragDrop;
        FormClosing += (_, e) => { if (working && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        QueueChanged();
    }

    internal static Button MakeButton(string text) =>
        new() { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 2, 8, 2) };

    internal static FlowLayoutPanel Bar(params Control[] buttons)
    {
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Padding = new Padding(0, 5, 0, 5) };
        bar.Controls.AddRange(buttons);
        return bar;
    }

    internal void ClearQueue()
    {
        clearedSelection = files.Selection;
        cleared = files.Items.Cast<ListViewItem>().ToArray();
        files.Items.Clear();
        QueueChanged();
    }

    internal void UndoClear()
    {
        if (cleared is null) return;
        files.Items.AddRange(cleared);
        files.RefreshFolders();
        files.SelectRow(clearedSelection);
        cleared = null;
        QueueChanged();
    }

    private void SetBusy(bool value)
    {
        working = value;
        tabs.Enabled = !value;
        updates.Enabled = !value;
        progress.Visible = cancel.Visible = value;
        if (value)
        {
            SetOperationProgress(0, 0);
            cancellation = new CancellationTokenSource();
            cancel.Text = "Cancelar operação";
            cancel.Enabled = true;
        }
        else { cancellation?.Dispose(); cancellation = null; }
        UpdateButtons();
    }

    internal void SetOperationProgress(int done, int total)
    {
        if (total <= 0)
        {
            if (progress.Style != ProgressBarStyle.Marquee) progress.Style = ProgressBarStyle.Marquee;
            return;
        }
        if (progress.Style != ProgressBarStyle.Continuous) progress.Style = ProgressBarStyle.Continuous;
        if (progress.Maximum != total) { progress.Value = 0; progress.Maximum = total; }
        progress.Value = Math.Clamp(done, 0, total);
    }

    internal async Task Operate(Func<Task> action, string context)
    {
        SetBusy(true);
        try { await action(); }
        catch (OperationCanceledException) { MessageBox.Show(this, "Operação cancelada.", context); }
        catch (Exception ex) { MessageBox.Show(this, $"{context}\n{ex.Message}\nConfira o arquivo e escolha um destino disponível.", "UniFiles", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { SetBusy(false); }
    }

    private async Task CheckUpdatesAsync()
    {
        if (working) return;
        string? stage = null;
        bool handedOff = false;
        SetBusy(true);
        try
        {
            var release = await UpdateClient.Check(Token);
            if (!release.Manifest.IsNewerThan(UpdateManifest.CurrentVersion))
            {
                MessageBox.Show(this, "Nenhuma atualização mais recente disponível.", "UniFiles");
                return;
            }
            if (MessageBox.Show(this, $"Nova atualização disponível ({release.Manifest.Version}). O UniFiles será fechado e reaberto. As filas atuais serão limpas; os arquivos originais permanecerão intactos. Atualizar agora?",
                "UniFiles", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            stage = UpdateInstaller.CreateStage();
            var active = cancellation;
            var meter = new Progress<(int Done, int Total)>(p => { if (working && ReferenceEquals(cancellation, active)) SetOperationProgress(p.Done, p.Total); });
            await UpdateClient.Stage(release, stage, Token, meter);
            Token.ThrowIfCancellationRequested();
            UpdateInstaller.StartHelper(stage);
            handedOff = true;
        }
        catch (OperationCanceledException) { MessageBox.Show(this, "Consulta ou download interrompido. O UniFiles permanece disponível.", "UniFiles"); }
        catch (Exception ex) { MessageBox.Show(this, ex is InvalidOperationException ? ex.Message : "Não foi possível obter uma atualização confiável. O UniFiles permanece disponível.", "UniFiles", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally
        {
            if (!handedOff && stage != null) { try { UpdateInstaller.DeleteStage(stage); } catch { } }
            SetBusy(false);
        }
        if (handedOff) Close();
    }

    internal static string? NewPdf(Control owner, string name)
    {
        using var dlg = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", DefaultExt = "pdf", FileName = name, OverwritePrompt = false };
        return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.FileName : null;
    }

    private void PickFiles()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "Arquivos compatíveis (*.pdf;*.jpg;*.jpeg;*.png)|*.pdf;*.jpg;*.jpeg;*.png",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            AddFiles(dialog.FileNames);
    }

    internal string[] QueuePaths => files.Items.Cast<ListViewItem>().Select(row => row.Name).ToArray();

    internal void AddFiles(string[] paths)
    {
        var known = QueuePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        int added = 0;
        bool docxUnavailable = false;
        foreach (var path in paths)
        {
            string local;
            try { local = PdfReduction.LocalPath(path, false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
            if (!File.Exists(local)) continue;
            if (InputConversion.Extension(local) == ".docx")
            {
                docxUnavailable = true;
                continue;
            }
            if (!InputConversion.Supports(local) || !known.Add(local)) continue;
            cleared = null;
            files.Items.Add(files.Row(local));
            added++;
        }
        if (added > 0)
        {
            files.SelectRow(files.Items.Count - 1);
            QueueChanged();
        }
        if (added < paths.Length)
            status.Text = $"{added} arquivo(s) adicionado(s). Alguns itens foram ignorados.";
        if (docxUnavailable)
            MessageBox.Show(this, WordPdf.Unavailable, "Conversão DOCX indisponível", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void MoveSelected(int offset)
    {
        int index = files.Selection;
        var item = files.Items[index];
        files.Items.RemoveAt(index);
        files.Items.Insert(index + offset, item);
        files.SelectRow(index + offset);
        QueueChanged();
    }

    private void RemoveSelected()
    {
        int index = files.Selection;
        files.Items.RemoveAt(index);
        files.SelectRow(Math.Min(index, files.Items.Count - 1));
        QueueChanged();
    }

    private void QueueChanged()
    {
        lastOutput = null;
        status.Text = files.Items.Count switch
        {
            0 => "Adicione pelo menos um arquivo.",
            1 => "1 arquivo na fila.",
            var count => $"{count} arquivos na fila."
        };
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        int i = files.Selection;
        files.Enabled = add.Enabled = !working;
        up.Enabled = !working && i > 0;
        down.Enabled = !working && i >= 0 && i + 1 < files.Items.Count;
        remove.Enabled = !working && i >= 0;
        clear.Enabled = !working && files.Items.Count > 0;
        undo.Enabled = !working && cleared != null;
        merge.Text = batch.Checked ? "Salvar PDFs na pasta…" : files.Items.Count > 1 ? "Unir e salvar como PDF" : "Salvar como PDF";
        merge.Enabled = !working && files.Items.Count > 0;
        open.Enabled = !working && lastOutput != null;
    }

    private async Task SaveAsync()
    {
        var paths = QueuePaths;
        if (batch.Checked)
        {
            using var folder = new FolderBrowserDialog { Description = "Escolha onde salvar os PDFs" };
            if (folder.ShowDialog(this) != DialogResult.OK) return;
            await Operate(async () =>
            {
                var saved = new List<string>();
                lastOutput = null;
                foreach (var path in paths)
                {
                    status.Text = $"Convertendo {saved.Count + 1} de {paths.Length} · {Path.GetFileName(path)}";
                    try { saved.Add(await PdfTasks.SaveBatchItem(path, folder.SelectedPath, Token)); }
                    catch (OperationCanceledException)
                    {
                        status.Text = $"Lote cancelado · {saved.Count} PDF(s) salvo(s).";
                        ShowReport(status.Text, saved);
                        return;
                    }
                    catch (Exception ex)
                    {
                        files.SelectRow(files.Items.IndexOfKey(path));
                        status.Text = $"{saved.Count} arquivo(s) salvo(s). Confira {Path.GetFileName(path)}.";
                        ShowReport($"Confira {path}\n{ex.Message}\nRemova da fila os itens já salvos antes de tentar novamente.", saved);
                        return;
                    }
                }
                lastOutput = saved[^1];
                status.Text = $"{saved.Count} PDF(s) salvo(s) em {folder.SelectedPath}";
            }, "Falha na conversão em lote.");
            return;
        }
        using var dialog = new SaveFileDialog
        {
            Filter = "Documento PDF (*.pdf)|*.pdf", DefaultExt = "pdf", AddExtension = true,
            FileName = paths.Length == 1 ? $"{Path.GetFileNameWithoutExtension(paths[0])}.pdf" : "Arquivos unidos.pdf",
            Title = merge.Text, OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var output = dialog.FileName;
        SetBusy(true);
        lastOutput = null;
        status.Text = "Preparando o PDF…";
        UpdateButtons();
        try
        {
            var pages = await PdfMerge.SaveAsync(paths, output, Token);
            lastOutput = output;
            status.Text = $"Salvo · {pages} página(s) · {Path.GetFileName(output)}";
        }
        catch (OperationCanceledException) { status.Text = "Operação cancelada. A fila continua disponível."; }
        catch (Exception ex)
        {
            if (ex is PdfInputException inputError)
            {
                files.SelectRow(files.Items.IndexOfKey(inputError.InputPath));
                status.Text = $"Arquivo selecionado: {Path.GetFileName(inputError.InputPath)}. Remova-o para continuar.";
            }
            else
            {
                status.Text = "Falha ao salvar. Sua lista está disponível para uma nova tentativa.";
            }
            MessageBox.Show(this, ex.Message, "Falha ao criar PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowReport(string message, List<string> saved)
    {
        using var report = new Form { Text = "Resultado do lote", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(600,320), AutoScaleMode = AutoScaleMode.Dpi, Font = Font };
        var content = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Resumo do lote", Text = message.Replace("\n",Environment.NewLine) + Environment.NewLine + Environment.NewLine +
                $"Arquivos salvos ({saved.Count})" + Environment.NewLine + string.Join(Environment.NewLine,saved) };
        var close = MakeButton("Fechar");
        close.Dock = DockStyle.Bottom; close.DialogResult = DialogResult.OK;
        report.Controls.Add(content); report.Controls.Add(close); report.CancelButton = close;
        report.ShowDialog(this);
    }

}


