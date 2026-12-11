namespace UniFiles;

internal sealed class ReduceTab : TabPage
{
    private readonly ListView files = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        AccessibleName = "Arquivos e resultados da redução", ShowItemToolTips = true
    };
    private readonly Button remove = MainWindow.MakeButton("Remover selecionado");
    private readonly Button save = MainWindow.MakeButton("Reduzir e salvar…");
    private readonly Button open = MainWindow.MakeButton("Abrir resultado");
    private readonly Button diagnosis = MainWindow.MakeButton("Diagnóstico");
    private readonly Label summary = new() { AutoSize = true };
    private readonly Label details = new() { AutoSize = true };
    private readonly Label activity = new() { AutoSize = true };

    internal ReduceTab(MainWindow host) : base("Reduzir tamanho")
    {
        var add = MainWindow.MakeButton("＋ Adicionar PDFs…");
        var clear = MainWindow.MakeButton("Limpar fila");
        save.Font = new Font(host.Font, FontStyle.Bold);
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Limite de tamanho", Width = 230 };
        mode.Items.AddRange(["SED (até 10 MB)", "Limite personalizado"]);
        mode.SelectedIndex = 0;
        var limit = new NumericUpDown
        {
            AccessibleName = "Tamanho máximo em MB", Minimum = .000001m, Maximum = ReductionOptions.MaxInput / 1_000_000m,
            Value = 10m, DecimalPlaces = 6, Increment = .1m, Width = 108, Enabled = false
        };
        var customLimit = MainWindow.Bar(limit, new Label { Text = "MB", AutoSize = true, Anchor = AnchorStyles.Left });
        customLimit.Padding = Padding.Empty;
        customLimit.Visible = false;
        mode.SelectedIndexChanged += (_, _) => limit.Enabled = customLimit.Visible = mode.SelectedIndex == 1;

        foreach (var (label, width) in new[] { ("Arquivo", 185), ("Original", 105), ("Final", 105), ("Redução", 75), ("Status", 250) })
            files.Columns.Add(label, width);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(12) };
        var disclosure = new Label { AutoSize = true, Text =
            "Ao compactar, você autoriza o modo automático, que prioriza preservar texto e qualidade. Se necessário, cria uma cópia visual " +
            "sem texto selecionável, OCR, links ou campos editáveis. O original é preservado. Confira a cópia antes de enviar." };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < layout.RowCount; i++)
            layout.RowStyles.Add(i == 3 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(MainWindow.Bar(add, remove, clear), 0, 0);
        layout.Controls.Add(MainWindow.Bar(mode, customLimit), 0, 1);
        layout.Controls.Add(disclosure, 0, 2);
        layout.Controls.Add(files, 0, 3);
        layout.Controls.Add(MainWindow.Bar(save, open, diagnosis), 0, 4);
        layout.Controls.Add(summary, 0, 5);
        layout.Controls.Add(activity, 0, 6);
        layout.Controls.Add(details, 0, 7);
        Controls.Add(layout);
        layout.SizeChanged += (_, _) => disclosure.MaximumSize = details.MaximumSize = activity.MaximumSize = summary.MaximumSize =
            new Size(Math.Max(1, layout.ClientSize.Width - 24), 0);
        summary.Text = "Adicione um ou mais PDFs.";
        files.SelectedIndexChanged += (_, _) => UpdateButtons();
        add.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "Documento PDF (*.pdf)|*.pdf", Multiselect = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) AddFiles(dialog.FileNames);
        };
        files.AllowDrop = true;
        files.DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
        };
        files.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
        };
        remove.Click += (_, _) =>
        {
            if (Selection is { } row) files.Items.Remove(row);
            QueueChanged();
        };
        clear.Click += (_, _) => { files.Items.Clear(); QueueChanged(); };
        ReductionOptions Options() => new(mode.SelectedIndex == 0 ? ReductionOptions.SedTarget :
            (long)(limit.Value * 1_000_000), ImageQuality.Balanced, Sed: mode.SelectedIndex == 0, AllowVisualCopy: true);
        save.Click += async (_, _) =>
        {
            var rows = files.Items.Cast<ListViewItem>().ToArray();
            if (rows.Length == 0) return;
            var options = Options();
            string? output;
            if (rows.Length == 1)
                output = MainWindow.NewPdf(this, Path.GetFileNameWithoutExtension(rows[0].Name) + " - reduzido.pdf");
            else
            {
                using var folder = new FolderBrowserDialog { Description = "Escolha uma pasta local para os PDFs reduzidos" };
                output = folder.ShowDialog(this) == DialogResult.OK ? folder.SelectedPath : null;
            }
            if (output == null) return;
            foreach (var row in rows) ResetRow(row);
            summary.Text = $"0 de {rows.Length} processados.";
            activity.Text = "Preparando compactação…";
            UpdateButtons();
            await host.Operate(async () =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int completed = 0, activeIndex = -1, renderAttempt = 0, lastEdge = 0;
                void ShowProgress(int index, ReductionProgress progress)
                {
                    if (index < completed || rows[index].Tag is Reduction) return;
                    if (activeIndex != index) { activeIndex = index; renderAttempt = 0; lastEdge = 0; }
                    if (progress.Phase == ReductionPhase.Rendering && lastEdge != progress.Edge)
                    {
                        lastEdge = progress.Edge;
                        renderAttempt++;
                    }
                    string stage = progress.Phase switch
                    {
                        ReductionPhase.Inspecting => "Analisando PDF",
                        ReductionPhase.Structural => "Compactando sem reconstruir páginas",
                        ReductionPhase.Sampling => "Estimando melhor perfil",
                        ReductionPhase.Rendering => $"Compactando páginas (tentativa {renderAttempt})",
                        ReductionPhase.Validating => "Validando resultado",
                        ReductionPhase.Saving => "Salvando arquivo",
                        ReductionPhase.Consent => "Aguardando confirmação",
                        _ => "Processando"
                    };
                    string count = progress.Total > 0 ? $" · {progress.Done}/{progress.Total}" : "";
                    rows[index].SubItems[4].Text = stage + count;
                    if (progress.Done == 0) rows[index].EnsureVisible();
                    activity.Text = $"Arquivo {index + 1}/{rows.Length} · {stage}{count} · {clock.Elapsed.ToString(@"hh\:mm\:ss")}";
                    host.SetOperationProgress(progress.Done, progress.Total);
                }
                void Done(int index, Reduction result)
                {
                    SetResult(rows[index], result, options.Sed);
                    rows[index].EnsureVisible();
                    completed = index + 1;
                    summary.Text = $"{completed} de {rows.Length} processados · {rows[index].Text}: {Describe(result, options.Sed)}";
                    activity.Text = $"Tempo decorrido: {clock.Elapsed.ToString(@"hh\:mm\:ss")}";
                    host.SetOperationProgress(completed, rows.Length);
                }
                if (rows.Length == 1)
                {
                    var result = await PdfReduction.RunAsync(rows[0].Name, output, options, host.Token,
                        () => ConfirmUnsignedCopy(host, rows[0].Text),
                        new Progress<ReductionProgress>(value => ShowProgress(0, value)));
                    Done(0, result);
                }
                else
                    await PdfReduction.RunBatchAsync(rows.Select(row => row.Name).ToArray(), output, options,
                        Done, host.Token, index => ConfirmUnsignedCopy(host, rows[index].Text), ShowProgress);
                var results = rows.Select(row => row.Tag).OfType<Reduction>().ToArray();
                int saved = results.Count(r => r.Saved);
                int within = results.Count(r => r.Status is ReductionStatus.AlreadyWithinTarget or ReductionStatus.AlreadyWithinMaximum);
                int cancelled = results.Count(r => r.Status == ReductionStatus.Cancelled);
                summary.Text = $"Concluído · {saved} salvo(s) · {within} já no limite · " +
                    $"{results.Length - saved - within - cancelled} sem cópia · {cancelled} cancelado(s)";
                activity.Text = $"Tempo total: {clock.Elapsed.ToString(@"hh\:mm\:ss")}";
                if (Selection == null) rows[0].Selected = true;
                UpdateButtons();
            }, "Redução de PDFs");
        };
        open.Click += async (_, _) =>
        {
            if (Selection?.Tag is not Reduction { Output: { } path }) return;
            await LocalPdfPreview.ShowAsync(this, path);
        };
        diagnosis.Click += (_, _) =>
        {
            if (Selection?.Tag is Reduction result) ShowDiagnosis(result);
        };
        UpdateButtons();
    }

    private ListViewItem? Selection => files.SelectedItems.Count == 1 ? files.SelectedItems[0] : null;

    internal void AddFiles(string[] paths)
    {
        var known = files.Items.Cast<ListViewItem>().Select(row => row.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (files.Items.Count >= ReductionOptions.MaxBatch) break;
            if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) || !known.Add(path)) continue;
            long size;
            string local;
            try { local = PdfReduction.LocalPath(path, false); size = new FileInfo(local).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
            files.Items.Add(new ListViewItem([Path.GetFileName(local), FormatSize(size), "—", "—", "Aguardando"])
            { Name = local, ToolTipText = local });
        }
        QueueChanged();
    }

    private void QueueChanged()
    {
        summary.Text = $"{files.Items.Count} de {ReductionOptions.MaxBatch} arquivos na fila.";
        activity.Text = "";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        remove.Enabled = Selection != null;
        save.Enabled = files.Items.Count != 0;
        open.Enabled = Selection?.Tag is Reduction { Saved: true };
        diagnosis.Enabled = Selection?.Tag is Reduction;
        details.Text = Selection?.Tag is Reduction ? Selection.SubItems[4].Text : "";
    }

    private static void ResetRow(ListViewItem row)
    {
        row.Tag = null;
        for (int i = 2; i <= 3; i++) row.SubItems[i].Text = "—";
        row.SubItems[4].Text = "Aguardando";
        row.ToolTipText = row.Name;
    }

    private static void SetResult(ListViewItem row, Reduction result, bool sed)
    {
        row.Tag = result;
        if (result.Original > 0) row.SubItems[1].Text = FormatSize(result.Original);
        bool usable = result.Saved || result.Status is ReductionStatus.AlreadyWithinTarget or ReductionStatus.AlreadyWithinMaximum;
        row.SubItems[2].Text = usable ? FormatSize(result.Final) : "—";
        row.SubItems[3].Text = usable && result.Percent is double percent ? $"{percent:N1}%" : "—";
        row.SubItems[4].Text = Describe(result, sed);
        row.ToolTipText = row.SubItems[4].Text;
    }

    private static string FormatSize(long? bytes) => bytes switch
    {
        null => "—",
        >= 1_000_000 => $"{bytes.Value / 1_000_000m:0.##} MB",
        _ => $"{bytes.Value / 1_000m:0.###} KB"
    };

    private static string Describe(Reduction result, bool sed)
    {
        string status = result.Status switch
        {
            ReductionStatus.Saved => sed ? "Cópia salva · até 10 MB" : "Cópia salva",
            ReductionStatus.SavedWithinMaximum => "Cópia salva · até 10 MB",
            ReductionStatus.AlreadyWithinTarget => sed ? "Original já dentro do limite SED" : "Original já dentro do limite",
            ReductionStatus.AlreadyWithinMaximum => "Original já dentro do limite SED",
            ReductionStatus.TargetUnavailable when sed => "Acima do máximo SED · " +
                (result.SmallestVerified.HasValue ? $"menor tentativa segura {FormatSize(result.SmallestVerified)}" : "sem cópia válida"),
            ReductionStatus.TargetUnavailable => result.SmallestVerified.HasValue
                ? $"Limite não atingido. Menor tentativa segura {FormatSize(result.SmallestVerified)}"
                : "Limite não atingido com segurança",
            ReductionStatus.NoGain => "Sem redução segura",
            ReductionStatus.Signed when result.Attempts.Any(a => a.Cause == ReductionCause.ConsentDeclined) =>
                "Cópia não autorizada. Original preservado.",
            ReductionStatus.Signed when result.Attempts.Any(a => a.Cause == ReductionCause.VisualEssentialContent ||
                a.Cause == ReductionCause.VisualFieldUnsupported || a.Cause == ReductionCause.VisualFieldMissing) =>
                "Cópia visual indisponível. Consulte o diagnóstico.",
            ReductionStatus.Signed => "Assinatura criptográfica detectada. Original preservado.",
            ReductionStatus.Xfa => "Formulário XFA. Original preservado.",
            ReductionStatus.ActiveContent => "Ação ativa ou conteúdo externo detectado. Original preservado.",
            ReductionStatus.Protected => "PDF protegido. Original preservado.",
            ReductionStatus.Invalid => "PDF inválido, ilegível ou caminho sem acesso local",
            ReductionStatus.Unverified => "Preservação não comprovada. Original preservado.",
            ReductionStatus.Limit => "Limite de recursos atingido ou processo indisponível",
            ReductionStatus.Destination => "Destino indisponível ou nome já existente",
            ReductionStatus.OriginalChanged => "O original mudou durante a redução. Cópia descartada.",
            ReductionStatus.Cancelled => "Cancelado",
            _ => ""
        };
        if (result.VisualCopy) status += " · Cópia visual";
        if (result.VisualCopy && result.Kind == PdfKind.Signed)
        {
            status += " sem assinatura";
            if (result.Attempts.Any(a => a.Cause == ReductionCause.VisualAttachmentsOmitted)) status += " · Anexos não incluídos";
            if (result.Attempts.Any(a => a.Cause == ReductionCause.VisualAnnotationsAtRisk)) status += " · Confira anotações";
        }
        return result.Kind switch
        {
            PdfKind.AcroForm => $"{status} · Formulário",
            PdfKind.EmptySignature => $"{status} · Campo de assinatura vazio",
            _ => status
        };
    }

    private static bool ConfirmUnsignedCopy(Form owner, string name) =>
        MessageBox.Show(owner, $"{name}\n\nA assinatura criptográfica não será preservada. " +
            "O nome do arquivo identificará a cópia como não assinada; nenhuma marca será adicionada às páginas. " +
            "O original assinado será preservado.\n\nA cópia transforma as páginas em imagens e perde texto selecionável, " +
            "OCR, links e campos editáveis. Anexos não serão incluídos; comentários e anotações podem não aparecer. " +
            "Confira todas as páginas e não use a cópia se esses elementos forem necessários. " +
            "Confirme com o destinatário se ele aceita a cópia.\n\n" +
            "Autoriza gerar esta cópia não assinada?", "Cópia sem assinatura digital",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void ShowDiagnosis(Reduction result)
    {
        var report = ReductionDiagnosis.LocalReport(result);
        using var dialog = new Form
        {
            Text = "Diagnóstico local da compactação", Width = 760, Height = 455,
            StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.Dpi
        };
        var text = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Text = report, AccessibleName = "Tentativas de compactação e motivo de cada resultado"
        };
        var export = MainWindow.MakeButton("Salvar diagnóstico sem identificação…");
        export.Click += (_, _) =>
        {
            using var picker = new SaveFileDialog
            {
                Filter = "Texto (*.txt)|*.txt", DefaultExt = "txt",
                FileName = "UniFiles-diagnostico.txt", OverwritePrompt = false
            };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            try
            {
                string path = PdfReduction.LocalPath(picker.FileName, true);
                if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)) throw new IOException();
                using var output = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
                output.Write(report);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(dialog, "Escolha um arquivo .txt novo em uma pasta local.", "UniFiles");
            }
        };
        var actions = MainWindow.Bar(export);
        actions.Dock = DockStyle.Bottom;
        dialog.Controls.Add(text);
        dialog.Controls.Add(actions);
        dialog.ShowDialog(this);
    }
}

