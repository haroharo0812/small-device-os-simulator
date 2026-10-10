using RtosSim.App.Views;
using RtosSim.Core;

namespace RtosSim.App;

sealed partial class MainForm
{
    readonly ListBox _overviewList = new() { Dock = DockStyle.Fill, Font = Theme.Ui, IntegralHeight = false, BorderStyle = BorderStyle.None, ItemHeight = 26, DrawMode = DrawMode.OwnerDrawFixed };
    readonly RichTextBox _desc = new() { Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Panel, Font = Theme.Ui };
    readonly DataGridView _taskStats = Theme.Grid();
    readonly DataGridView _isrStats = Theme.Grid();
    readonly TextBox _log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = Theme.MonoSmall, BackColor = Theme.Panel, BorderStyle = BorderStyle.None };
    readonly Label _metrics = new() { Dock = DockStyle.Fill, Font = Theme.UiBold, ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0) };

    readonly TimelineView _timeline = new() { Dock = DockStyle.Fill };
    readonly Label _timelineInfo = new() { AutoSize = true, Font = Theme.Ui, ForeColor = Theme.Text, Margin = new Padding(12, 8, 3, 3) };

    TabPage BuildOverviewTab()
    {
        var page = new TabPage("① 概要と結果") { BackColor = Theme.Back };
        _overviewList.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var s = ScenarioCatalog.All[e.Index];
            var sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Color.FromArgb(219, 234, 254) : Theme.Panel)) e.Graphics.FillRectangle(b, e.Bounds);
            var newCat = e.Index == 0 || ScenarioCatalog.All[e.Index - 1].Category != s.Category;
            TextRenderer.DrawText(e.Graphics, s.Title, Theme.Ui, new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (newCat) using (var p = new Pen(Theme.GridLine)) e.Graphics.DrawLine(p, e.Bounds.X, e.Bounds.Y, e.Bounds.Right, e.Bounds.Y);
        };
        foreach (var s in ScenarioCatalog.All) _overviewList.Items.Add(s.Title);
        _overviewList.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _overviewList.SelectedIndex < 0) return;
            LoadScenario(ScenarioCatalog.All[_overviewList.SelectedIndex].Id);
        };

        var split = Theme.Split(330, Orientation.Vertical, true);
        var left = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(4) };
        left.Controls.Add(_overviewList);
        left.Controls.Add(new Label { Dock = DockStyle.Top, Height = 28, Text = "シナリオ(クリックで読み込んで実行)", Font = Theme.UiBold, Padding = new Padding(6, 6, 0, 0) });
        split.Panel1.Controls.Add(left);

        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Theme.Back, Padding = new Padding(4) };
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 14));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 18));
        table.Controls.Add(Wrap(_desc), 0, 0);
        table.Controls.Add(_metrics, 0, 1);
        table.Controls.Add(_taskStats, 0, 2);
        table.Controls.Add(_isrStats, 0, 3);
        table.Controls.Add(Wrap(_log), 0, 4);
        split.Panel2.Controls.Add(table);
        page.Controls.Add(split);

        AddColumns(_taskStats, ("タスク", 120), ("優先度", 70), ("周期µs", 80), ("仕事回数", 76), ("締切超過", 76), ("周期超過", 76), ("最大応答µs", 96), ("平均応答µs", 96),
            ("開始ゆらぎµs", 100), ("ミューテックス最大待ちµs", 170), ("横取られ", 72), ("スタック B", 96), ("CPU", 64));
        AddColumns(_isrStats, ("割り込み", 160), ("NVIC", 60), ("回数", 80), ("取りこぼし", 90), ("最大遅れµs", 100), ("CPU", 70));
        return page;
    }

    static Control Wrap(Control c)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(8, 6, 6, 6), Margin = new Padding(0, 2, 0, 2) };
        p.Controls.Add(c);
        return p;
    }

    static void AddColumns(DataGridView g, params (string Header, int Width)[] cols)
    {
        foreach (var (h, w) in cols)
            g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, Width = w, SortMode = DataGridViewColumnSortMode.NotSortable });
    }

    void UpdateOverview()
    {
        if (_res is null) return;
        var d = _res.Device;
        _desc.Clear();
        void Add(string text, Font font, Color color)
        {
            _desc.SelectionStart = _desc.TextLength;
            _desc.SelectionFont = font;
            _desc.SelectionColor = color;
            _desc.AppendText(text + "\n");
        }
        Add(_sc.Title, Theme.Title, Theme.Text);
        Add($"マイコン: {d.Name}({d.Core} {d.Mhz:0}MHz・Flash {(d.FlashKb > 0 ? d.FlashKb + "KB" : "外付け")}・RAM {d.RamKb}KB・FPU {d.Fpu})— {d.Typical}", Theme.Small, Theme.Muted);
        Add($"OS 設定: {Theme.PolicyJa(_sc.Os.Policy)} / ティック {(_sc.Os.TickRateHz > 0 ? _sc.Os.TickRateHz + "Hz" : "なし")}{(_sc.Os.TicklessIdle ? "(アイドル中は停止)" : "")} / ミューテックス {Theme.MutexJa(_sc.Os.Mutex)} / スタック検査 {Theme.StackJa(_sc.Os.StackCheck)} / ウォッチドッグ {(_sc.Os.WatchdogMs > 0 ? _sc.Os.WatchdogMs + "ms" : "なし")}", Theme.Small, Theme.Muted);
        Add("", Theme.Small, Theme.Text);
        Add(_sc.Summary, Theme.Ui, Theme.Text);
        if (_sc.Faults.Count > 0) Add("故障の注入: " + string.Join(" / ", _sc.Faults.Select(f => f.ToString())), Theme.Ui, Color.FromArgb(200, 0, 160));
        Add("", Theme.Small, Theme.Text);
        Add("見どころ", Theme.UiBold, Theme.Accent);
        Add(_sc.Lesson, Theme.Ui, Theme.Text);
        Add("試してみる", Theme.UiBold, Theme.Good);
        Add(_sc.TryThis, Theme.Ui, Theme.Text);
        _desc.SelectionStart = 0;
        _desc.ScrollToCaret();

        var plantText = _res.Plant is { } p
            ? $" ・ {p.Name}: 外乱時の最大ずれ {(p is DroneRollPlant ? DroneRollPlant.ToDisplay(p.MaxAbsError).ToString("0.0") + "°" : p.MaxAbsError.ToString("0.000") + "m")}{(p.FailedAtMs is { } f ? $"(失敗 {f:0}ms)" : "")}"
            : "";
        var power = _sc.BatteryMah > 0 ? $" ・ 平均電流 {_res.AvgCurrentMa * 1000:0.0}µA → 電池 {_sc.BatteryMah}mAh で約 {_res.BatteryHours / 24:0} 日(CPU のみ・試算)" : "";
        _metrics.Text = $"CPU {_res.CpuLoad:P1}(カーネル {_res.KernelShare:P2})・締切超過 {_res.TotalMisses} ・再起動 {_res.Resets} ・起床 {_res.Wakeups:N0} 回{plantText}{power}";
        _metrics.ForeColor = _res.TotalMisses > 0 || _res.Resets > 0 || _res.Plant?.FailedAtMs is not null ? Theme.Bad : Theme.Text;

        _taskStats.Rows.Clear();
        foreach (var t in _res.Tasks)
        {
            var i = _taskStats.Rows.Add(t.Name, t.MaxEffPriority > t.Priority ? $"{t.Priority}→{t.MaxEffPriority}" : $"{t.Priority}",
                t.PeriodUs > 0 ? t.PeriodUs.ToString("0") : "イベント", t.Jobs, t.Misses, t.Overruns,
                t.MaxResponseUs.ToString("0.0"), t.AvgResponseUs.ToString("0.0"), t.StartJitterUs.ToString("0.0"), t.MaxMutexWaitUs.ToString("0.0"),
                t.Preemptions, $"{t.StackPeak} / {t.StackBytes}", ((double)t.RunNs / Math.Max(1, _res.TotalNs)).ToString("P1"));
            var row = _taskStats.Rows[i];
            row.Cells[0].Style.ForeColor = Theme.TaskColor(_res.Tasks.IndexOf(t));
            if (t.Misses > 0) row.Cells[4].Style.ForeColor = Theme.Bad;
            if (t.StackPeak > t.StackBytes) row.Cells[11].Style.ForeColor = Theme.Bad;
            if (t.MaxEffPriority > t.Priority) row.Cells[1].Style.ForeColor = Theme.Warn;
        }
        _isrStats.Rows.Clear();
        foreach (var s in _res.Isrs)
        {
            var i = _isrStats.Rows.Add(s.Name, s.NvicPriority, s.Count, s.Lost, s.MaxLatencyUs.ToString("0.00"), ((double)s.RunNs / Math.Max(1, _res.TotalNs)).ToString("P1"));
            if (s.Lost > 0) _isrStats.Rows[i].Cells[3].Style.ForeColor = Theme.Bad;
        }
        _isrStats.Rows.Add("(ティック処理)", 15, _res.TicksRun, "", "", ((double)_res.TickNs / Math.Max(1, _res.TotalNs)).ToString("P2"));
        _isrStats.Rows.Add("(コンテキスト切替)", "PendSV", _res.ContextSwitches, "", "", ((double)_res.SwitchNs / Math.Max(1, _res.TotalNs)).ToString("P2"));

        _taskStats.ClearSelection();
        _isrStats.ClearSelection();
        var lines = new List<string>();
        lines.AddRange(_res.Warnings.Select(w => "【注意】" + w));
        lines.AddRange(_res.Log);
        if (_res.Log.Count == 0 && _res.Warnings.Count == 0) lines.Add("(記録なし)");
        _log.Text = string.Join(Environment.NewLine, lines);
    }

    TabPage BuildTimelineTab()
    {
        var page = new TabPage("② タイムライン") { BackColor = Theme.Back };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6, 4, 6, 0), WrapContents = false, BackColor = Theme.Panel };
        Button B(string text, Action a)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 28, Font = Theme.Ui, FlatStyle = FlatStyle.System };
            b.Click += (_, _) => a();
            bar.Controls.Add(b);
            return b;
        }
        B("全体", () => _timeline.ShowAll());
        B("先頭 20ms", () => _timeline.SetView(0, 20_000_000));
        B("拡大 +", () => _timeline.Zoom(0.5));
        B("縮小 −", () => _timeline.Zoom(2));
        B("◀", () => _timeline.SetView(_timeline.ViewStart - _timeline.ViewSpan / 2, _timeline.ViewSpan));
        B("▶", () => _timeline.SetView(_timeline.ViewStart + _timeline.ViewSpan / 2, _timeline.ViewSpan));
        B("次のできごとへ ⏭", () => _timelineInfo.Text = _timeline.JumpToNext() ?? "これより後に目立つできごとはありません");
        bar.Controls.Add(_timelineInfo);
        var legend = new Label
        {
            Dock = DockStyle.Bottom, Height = 46, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Panel, Padding = new Padding(8, 4, 8, 0),
            Text = "赤=割り込み処理 / 灰=ティック / 紫=コンテキスト切替 / 色付き=タスク(橙の斜線=優先度継承で引き上げ中) / 細い灰=アイドル。" +
                   "目印: 上の細線=周期の開始、✕=締切超過、▼=ミューテックス確保、|=解放、●=待ち・取りこぼし、↑↓=優先度の上げ下げ、縦の破線=故障・再起動など。" +
                   "マウスホイールで拡大縮小、ドラッグで移動、マウスを載せると詳細。",
        };
        page.Controls.Add(_timeline);
        page.Controls.Add(legend);
        page.Controls.Add(bar);
        _timeline.ViewChanged += () =>
        {
            if (!_timelineInfo.Text.Contains("ms  ")) _timelineInfo.Text = $"表示: {Theme.FormatTime(_timeline.ViewStart)} 〜 {Theme.FormatTime(_timeline.ViewStart + _timeline.ViewSpan)}";
        };
        return page;
    }

    void UpdateTimeline()
    {
        if (_res is null) return;
        _timeline.SetResult(_res);
        _timelineInfo.Text = "";
        // 目立つできごとがあれば最初のものの近くを開く
        var first = _res.Marks.FirstOrDefault(m => m.Kind is MarkKind.DeadlineMiss or MarkKind.Deadlock or MarkKind.StackDetected or MarkKind.HardFault or MarkKind.WatchdogReset or MarkKind.StackOverflow);
        var fault = _sc.Faults.Count > 0 ? (long)(_sc.Faults[0].AtMs * 1_000_000) : -1;
        if (_sc.Id == "drone-inversion" && first.Text is not null) _timeline.SetView(first.TimeNs - 26_000_000, 32_000_000);
        else if (fault >= 0) _timeline.SetView(fault - 3_000_000, 20_000_000);
        else if (_sc.Os.SimMs > 5000) _timeline.SetView(0, 1_200_000_000);
        else _timeline.SetView(0, Math.Min(_res.TotalNs, 20_000_000));
    }
}
