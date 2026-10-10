using RtosSim.Core;

namespace RtosSim.App;

sealed partial class MainForm
{
    readonly ListBox _codeFiles = new() { Dock = DockStyle.Fill, Font = Theme.Ui, IntegralHeight = false, BorderStyle = BorderStyle.None };
    readonly TextBox _codeText = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = Theme.MonoSmall, ScrollBars = ScrollBars.Both, WordWrap = false, BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(250, 250, 252) };
    List<GeneratedFile> _files = new();

    TabPage BuildCodeTab()
    {
        var page = new TabPage("⑨ コード生成") { BackColor = Theme.Back };
        var split = Theme.Split(260, Orientation.Vertical, true);
        var left = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(6) };
        var save = new Button { Text = "フォルダーへ保存…", Dock = DockStyle.Bottom, Height = 34, Font = Theme.UiBold, FlatStyle = FlatStyle.System };
        save.Click += (_, _) => SaveCode();
        left.Controls.Add(_codeFiles);
        left.Controls.Add(save);
        left.Controls.Add(new Label { Dock = DockStyle.Top, Height = 58, Font = Theme.Small, ForeColor = Theme.Muted, Text = "今の設定とタスク構成から、実機開発の叩き台を書き出す。処理の中身は「ここに書く」印だけ(未ビルド)。" });
        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(_codeText);
        page.Controls.Add(split);
        _codeFiles.SelectedIndexChanged += (_, _) =>
        {
            if (_codeFiles.SelectedIndex >= 0) _codeText.Text = _files[_codeFiles.SelectedIndex].Content.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        };
        return page;
    }

    void UpdateCode()
    {
        var keep = Math.Max(0, _codeFiles.SelectedIndex);
        _files = CodeGenerator.Generate(_sc);
        _codeFiles.Items.Clear();
        foreach (var f in _files) _codeFiles.Items.Add($"{f.FileName} — {f.Title}");
        _codeFiles.SelectedIndex = Math.Min(keep, _files.Count - 1);
    }

    void SaveCode()
    {
        using var dlg = new FolderBrowserDialog { Description = "生成したファイルを保存するフォルダー", UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var dir = Path.Combine(dlg.SelectedPath, CodeGenerator.Ident(_sc.Id, "scenario"));
        Directory.CreateDirectory(dir);
        foreach (var f in _files) File.WriteAllText(Path.Combine(dir, f.FileName), f.Content.Replace("\r\n", "\n"), new System.Text.UTF8Encoding(false));
        MessageBox.Show(this, $"{_files.Count} 個のファイルを保存しました。\n{dir}", "保存", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    TabPage BuildKnowledgeTab()
    {
        var page = new TabPage("⑩ 調査メモ") { BackColor = Theme.Back };
        var text = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Panel, Font = Theme.Ui };
        void Add(string s, Font f, Color c)
        {
            text.SelectionStart = text.TextLength;
            text.SelectionFont = f;
            text.SelectionColor = c;
            text.AppendText(s + "\n");
        }
        Add($"調査メモ(一次情報で確認: {Knowledge.AsOf})", Theme.Title, Theme.Text);
        foreach (var ch in Knowledge.Chapters)
        {
            Add("", Theme.Small, Theme.Text);
            Add(ch.Title, Theme.UiBold, Theme.Accent);
            foreach (var p in ch.Paragraphs) Add(p, Theme.Ui, Theme.Text);
        }

        var oses = Theme.Grid();
        AddColumns(oses, ("名前", 150), ("最新版", 150), ("日付", 90), ("方式", 300), ("使われ方", 220), ("メモ", 520));
        foreach (var o in Knowledge.Oses.Concat(Knowledge.Autopilots)) oses.Rows.Add(o.Name, o.Version, o.Date, o.Style, o.UsedBy, o.Note);
        oses.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenUrl(Knowledge.Oses.Concat(Knowledge.Autopilots).ElementAt(e.RowIndex).Url); };

        var sources = Theme.Grid();
        AddColumns(sources, ("項目", 170), ("確かめた事実", 640), ("出典(ダブルクリックで開く)", 560));
        foreach (var s in Knowledge.Sources) sources.Rows.Add(s.Topic, s.Fact, s.Url);
        sources.Columns[2].DefaultCellStyle.ForeColor = Theme.Accent;
        sources.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenUrl(Knowledge.Sources[e.RowIndex].Url); };

        var devs = Theme.Grid();
        AddColumns(devs, ("マイコン", 100), ("コア", 120), ("MHz", 60), ("Flash KB", 80), ("RAM KB", 70), ("FPU", 70), ("MPU 領域", 80), ("用途", 330), ("メモ", 520));
        foreach (var d in DeviceCatalog.All) devs.Rows.Add(d.Name, d.Core, d.Mhz, d.FlashKb > 0 ? d.FlashKb : "外付け", d.RamKb, d.Fpu, d.MpuRegions, d.Typical, d.Note);
        devs.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenUrl(DeviceCatalog.All[e.RowIndex].SourceUrl); };

        var inner = new TabControl { Dock = DockStyle.Fill, Font = Theme.Ui };
        var p1 = new TabPage("解説") { BackColor = Theme.Panel, Padding = new Padding(10) };
        p1.Controls.Add(text);
        var p2 = new TabPage("OS と飛行制御ソフトの最新版") { BackColor = Theme.Panel };
        p2.Controls.Add(oses);
        var p3 = new TabPage($"出典 {Knowledge.Sources.Count} 件") { BackColor = Theme.Panel };
        p3.Controls.Add(sources);
        var p4 = new TabPage("マイコンの表") { BackColor = Theme.Panel };
        p4.Controls.Add(devs);
        inner.TabPages.AddRange(new[] { p1, p2, p3, p4 });
        page.Controls.Add(inner);
        return page;
    }
}
