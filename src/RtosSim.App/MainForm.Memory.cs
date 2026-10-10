using RtosSim.App.Views;
using RtosSim.Core;

namespace RtosSim.App;

sealed partial class MainForm
{
    readonly StackBarsView _stackBars = new() { Dock = DockStyle.Fill };
    readonly ComboBox _heapScheme = Combo(new[] { "heap_1(確保だけ)", "heap_2(最適適合・結合なし)", "heap_4(最初適合・結合あり)", "heap_5(複数領域)", "メモリプール(固定長)" });
    readonly ComboBox _heapWork = Combo(new[] { "起動時だけ確保", "可変長メッセージ", "寿命の混在(細切れ)", "同じ大きさの繰り返し" });
    readonly TrackBar _heapStep = new() { Dock = DockStyle.Fill, TickStyle = TickStyle.None, Minimum = 0 };
    readonly HeapBarView _heapBar = new() { Dock = DockStyle.Fill };
    readonly PlotView _heapPlot = new() { Dock = DockStyle.Fill };
    readonly Label _heapDesc = new() { Dock = DockStyle.Top, Height = 44, Font = Theme.Small, ForeColor = Theme.Text, BackColor = Theme.Panel, Padding = new Padding(8, 4, 8, 0) };
    readonly System.Windows.Forms.Timer _heapTimer = new() { Interval = 60 };
    List<HeapStep> _heapSteps = new();
    internal HeapSim? HeapForRegions;

    readonly ListBox _swSteps = new() { Dock = DockStyle.Fill, Font = Theme.Ui, IntegralHeight = false, BorderStyle = BorderStyle.None };
    readonly CheckBox _swFpu = Check("FPU を使うタスク同士(拡張フレーム)");
    readonly CpuView _cpu = new() { Dock = DockStyle.Fill };
    readonly RichTextBox _swCode = new() { Dock = DockStyle.Fill, ReadOnly = true, Font = Theme.MonoSmall, BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(250, 250, 252), WordWrap = false };
    readonly Label _swExplain = new() { Dock = DockStyle.Top, Height = 92, Font = Theme.Ui, Padding = new Padding(10, 6, 10, 4), BackColor = Theme.Panel };
    List<SwitchStep> _switchSteps = new();

    readonly CheckBox _bootloader = Check("ブートローダー(MCUboot 型の署名検証)を入れる");
    readonly BootView _boot = new() { Dock = DockStyle.Fill };
    readonly TextBox _linker = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = Theme.MonoSmall, ScrollBars = ScrollBars.Both, WordWrap = false, BorderStyle = BorderStyle.None, BackColor = Theme.Panel };
    readonly Label _bootWarn = new() { Dock = DockStyle.Top, Height = 48, Font = Theme.Small, ForeColor = Theme.Warn, BackColor = Theme.Panel, Padding = new Padding(8, 4, 8, 0) };

    TabPage BuildMemoryTab()
    {
        var page = new TabPage("⑥ メモリ") { BackColor = Theme.Back };
        var split = Theme.Split(300, Orientation.Horizontal);
        split.Panel1.Controls.Add(_stackBars);

        var heapPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.GridLine };
        heapPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        heapPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        heapPanel.Controls.Add(_heapBar, 0, 0);
        heapPanel.Controls.Add(_heapPlot, 1, 0);

        var bar = new TableLayoutPanel { Dock = DockStyle.Top, Height = 40, ColumnCount = 6, BackColor = Theme.Panel, Padding = new Padding(6, 4, 6, 0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var play = new Button { Text = "▶ 再生", AutoSize = true, Font = Theme.Ui, FlatStyle = FlatStyle.System };
        play.Click += (_, _) =>
        {
            if (_heapTimer.Enabled) { _heapTimer.Stop(); play.Text = "▶ 再生"; return; }
            if (_heapStep.Value >= _heapStep.Maximum) _heapStep.Value = 0;
            _heapTimer.Start(); play.Text = "■ 止める";
        };
        _heapTimer.Tick += (_, _) =>
        {
            if (_heapStep.Value >= _heapStep.Maximum) { _heapTimer.Stop(); play.Text = "▶ 再生"; return; }
            _heapStep.Value++;
        };
        bar.Controls.Add(Theme.Caption("ヒープの方式"), 0, 0);
        bar.Controls.Add(_heapScheme, 1, 0);
        bar.Controls.Add(Theme.Caption("使い方"), 2, 0);
        bar.Controls.Add(_heapWork, 3, 0);
        bar.Controls.Add(play, 4, 0);
        bar.Controls.Add(_heapStep, 5, 0);
        _heapScheme.Width = 220; _heapWork.Width = 190;
        _heapScheme.SelectedIndex = 1;
        _heapWork.SelectedIndex = 2;
        _heapScheme.SelectedIndexChanged += (_, _) => RunHeap();
        _heapWork.SelectedIndexChanged += (_, _) => RunHeap();
        _heapStep.ValueChanged += (_, _) => ShowHeapStep();

        split.Panel2.Controls.Add(heapPanel);
        split.Panel2.Controls.Add(_heapDesc);
        split.Panel2.Controls.Add(bar);
        page.Controls.Add(split);
        RunHeap();
        return page;
    }

    void RunHeap()
    {
        var scheme = (HeapScheme)_heapScheme.SelectedIndex;
        var work = (HeapWorkload)_heapWork.SelectedIndex;
        _heapSteps = HeapLab.Run(scheme, work);
        HeapForRegions = new HeapSim(scheme, 16384);
        _heapBar.Total = 16384;
        _heapBar.RegionStarts = HeapForRegions.RegionStarts;
        _heapStep.Maximum = Math.Max(0, _heapSteps.Count - 1);
        _heapStep.Value = _heapStep.Maximum;
        var fails = _heapSteps.Count(s => !s.Ok);
        _heapDesc.Text = HeapSim.Describe(scheme) + "\n" + HeapLab.Describe(work) + $"  → 失敗 {fails} 回(ヒープ 16KB・管理領域 8B・8 バイト境界で試算)";
        _heapPlot.Series.Clear();
        _heapPlot.Title = "空きの合計と、1 回で取れる最大";
        _heapPlot.XLabel = "手順";
        _heapPlot.YMin = 0;
        _heapPlot.YMax = 16384;
        _heapPlot.Series.Add(new Series("空きの合計", Theme.Good, _heapSteps.Select(s => new PointF(s.Index, s.FreeBytes)).ToList()));
        _heapPlot.Series.Add(new Series("最大の塊", Theme.Accent, _heapSteps.Select(s => new PointF(s.Index, s.LargestFree)).ToList()));
        _heapPlot.Markers.Clear();
        foreach (var s in _heapSteps.Where(s => !s.Ok && s.Action.StartsWith("確保")).Take(12)) _heapPlot.Markers.Add(new VMarker(s.Index, "×", Theme.Bad));
        _heapPlot.Invalidate();
        ShowHeapStep();
    }

    void ShowHeapStep()
    {
        if (_heapSteps.Count == 0) return;
        _heapBar.Step = _heapSteps[Math.Clamp(_heapStep.Value, 0, _heapSteps.Count - 1)];
        _heapBar.Invalidate();
    }

    void UpdateMemory()
    {
        _stackBars.Result = _res;
        _stackBars.Invalidate();
    }

    TabPage BuildSwitchTab()
    {
        var page = new TabPage("⑦ 切替の中身") { BackColor = Theme.Back };
        var split = Theme.Split(300, Orientation.Vertical, true);
        var left = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(6) };
        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, WrapContents = false };
        var prev = new Button { Text = "◀ 前", AutoSize = true, FlatStyle = FlatStyle.System };
        var next = new Button { Text = "次 ▶", AutoSize = true, FlatStyle = FlatStyle.System };
        prev.Click += (_, _) => { if (_swSteps.SelectedIndex > 0) _swSteps.SelectedIndex--; };
        next.Click += (_, _) => { if (_swSteps.SelectedIndex < _swSteps.Items.Count - 1) _swSteps.SelectedIndex++; };
        btns.Controls.Add(prev); btns.Controls.Add(next);
        left.Controls.Add(_swSteps);
        left.Controls.Add(_swCode);
        _swCode.Dock = DockStyle.Bottom;
        _swCode.Height = 380;
        left.Controls.Add(btns);
        left.Controls.Add(_swFpu);
        _swFpu.Dock = DockStyle.Top;
        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(_cpu);
        split.Panel2.Controls.Add(_swExplain);
        page.Controls.Add(split);
        _swFpu.CheckedChanged += (_, _) => BuildSwitch();
        _swSteps.SelectedIndexChanged += (_, _) => ShowSwitchStep();
        BuildSwitch();
        return page;
    }

    void BuildSwitch()
    {
        _switchSteps = ContextSwitchDemo.Build(_swFpu.Checked, _sc?.Os.MaxSyscallPriority ?? 5);
        _swSteps.Items.Clear();
        foreach (var s in _switchSteps) _swSteps.Items.Add(s.Title);
        _swCode.Text = string.Join("\n", ContextSwitchDemo.PendSvSource(_swFpu.Checked));
        _swSteps.SelectedIndex = 0;
    }

    void ShowSwitchStep()
    {
        if (_swSteps.SelectedIndex < 0) return;
        var s = _switchSteps[_swSteps.SelectedIndex];
        _cpu.Step = s;
        _cpu.Invalidate();
        _swExplain.Text = $"{s.Title}(この手順 約 {s.Cycles} サイクル・累計 {s.State.Cycles} サイクル)\n{s.Explain}";
        // 該当する命令行を強調
        _swCode.SelectAll();
        _swCode.SelectionBackColor = _swCode.BackColor;
        _swCode.SelectionColor = Theme.Text;
        var lines = _swCode.Lines;
        foreach (var code in s.Code)
        {
            var key = code.Split('@')[0].Trim();
            for (var i = 0; i < lines.Length; i++)
            {
                if (key.Length < 3 || !lines[i].Contains(key.Split(',')[0].Trim(), StringComparison.Ordinal)) continue;
                var start = _swCode.GetFirstCharIndexFromLine(i);
                _swCode.Select(start, lines[i].Length);
                _swCode.SelectionBackColor = Color.FromArgb(255, 237, 213);
                _swCode.SelectionColor = Theme.Text;
                break;
            }
        }
        _swCode.Select(0, 0);
    }

    TabPage BuildBootTab()
    {
        var page = new TabPage("⑧ 起動とメモリ配置") { BackColor = Theme.Back };
        var split = Theme.Split(980, Orientation.Vertical);
        split.Panel1.Controls.Add(_boot);
        var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(6) };
        right.Controls.Add(_linker);
        right.Controls.Add(new Label { Dock = DockStyle.Top, Height = 24, Text = "リンカースクリプトの叩き台(試算から生成)", Font = Theme.UiBold });
        split.Panel2.Controls.Add(right);
        _bootloader.Dock = DockStyle.Top;
        _bootloader.BackColor = Theme.Panel;
        _bootloader.CheckedChanged += (_, _) => UpdateBoot();
        page.Controls.Add(split);
        page.Controls.Add(_bootWarn);
        page.Controls.Add(_bootloader);
        return page;
    }

    void UpdateBoot()
    {
        var plan = BootPlanner.Plan(_sc, _bootloader.Checked);
        _boot.Plan = plan;
        _boot.Invalidate();
        _linker.Text = plan.LinkerScript.Replace("\n", Environment.NewLine);
        _bootWarn.Text = (plan.Warnings.Count > 0 ? string.Join("  ", plan.Warnings) + "\n" : "") +
            "起動順は ST の CMSIS スタートアップ(SP 設定 → SystemInit → .data 複写 → .bss ゼロ → __libc_init_array → main)に合わせた。大きさ・サイクル数の * は仮定。実機ではマップファイルとロジアナで測る。";
    }
}
