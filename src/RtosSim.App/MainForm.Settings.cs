using System.Globalization;
using RtosSim.Core;

namespace RtosSim.App;

sealed partial class MainForm
{
    readonly ComboBox _policy = Combo(Enum.GetValues<SchedPolicy>().Select(Theme.PolicyJa));
    readonly NumericUpDown _tick = Num(0, 20000, 0);
    readonly CheckBox _tickless = Check("アイドル中はティックを止める");
    readonly CheckBox _slice = Check("同じ優先度はティックごとに交代");
    readonly ComboBox _mutex = Combo(Enum.GetValues<MutexProtocol>().Select(Theme.MutexJa));
    readonly ComboBox _stack = Combo(new[] { 0, 1, 2 }.Select(Theme.StackJa));
    readonly NumericUpDown _wdt = Num(0, 10000, 0);
    readonly CheckBox _checkin = Check("チェックイン方式(止まったタスクも見張る)");
    readonly NumericUpDown _maxSys = Num(0, 15, 0);
    readonly NumericUpDown _cs = Num(0, 100000, 0);
    readonly NumericUpDown _tickCyc = Num(0, 100000, 0);
    readonly NumericUpDown _api = Num(0, 100000, 0);
    readonly NumericUpDown _isrCyc = Num(0, 10000, 0);
    readonly NumericUpDown _simMs = Num(1, 60000, 0);
    readonly NumericUpDown _seed = Num(0, 99999, 0);
    readonly NumericUpDown _battery = Num(0, 100000, 0);
    readonly NumericUpDown _reboot = Num(0, 10000, 0);
    readonly DataGridView _taskGrid = Theme.Grid(readOnly: false);
    readonly DataGridView _isrGrid = Theme.Grid(readOnly: false);
    readonly DataGridView _objGrid = Theme.Grid(readOnly: false);
    readonly DataGridView _faultGrid = Theme.Grid(readOnly: false);

    static readonly string[] SyncJa = { "ミューテックス", "2値セマフォ", "計数セマフォ", "キュー" };
    static readonly string[] FaultJa = { "無限ループ", "スタック増", "割り込み嵐", "計算が重くなる" };

    static ComboBox Combo(IEnumerable<string> items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250, Font = Theme.Ui };
        foreach (var i in items) c.Items.Add(i);
        return c;
    }

    static NumericUpDown Num(decimal min, decimal max, int decimals) =>
        new() { Minimum = min, Maximum = max, DecimalPlaces = decimals, Width = 110, Font = Theme.Ui, ThousandsSeparator = true };

    static CheckBox Check(string text) => new() { Text = text, AutoSize = true, Font = Theme.Ui, Margin = new Padding(3, 6, 3, 3) };

    TabPage BuildSettingsTab()
    {
        var page = new TabPage("③ 設定とタスク") { BackColor = Theme.Back };
        var os = new TableLayoutPanel { Dock = DockStyle.Top, Height = 214, ColumnCount = 6, BackColor = Theme.Panel, Padding = new Padding(8, 6, 8, 4) };
        for (var i = 0; i < 3; i++)
        {
            os.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            os.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        }
        var cells = new (string, Control)[]
        {
            ("スケジューリング方式", _policy), ("ティック Hz(0=なし)", _tick), ("", _tickless),
            ("ミューテックス", _mutex), ("", _slice), ("スタック検査", _stack),
            ("ウォッチドッグ ms(0=無効)", _wdt), ("", _checkin), ("MaxSyscall NVIC 優先度", _maxSys),
            ("切替のサイクル", _cs), ("ティック処理のサイクル", _tickCyc), ("API 1 回のサイクル", _api),
            ("割込み出入りのサイクル", _isrCyc), ("実行する時間 ms", _simMs), ("乱数の種", _seed),
            ("電池 mAh(省電力の試算)", _battery), ("再起動にかかる ms", _reboot),
        };
        for (var i = 0; i < cells.Length; i++)
        {
            var (label, ctl) = cells[i];
            os.Controls.Add(new Label { Text = label, AutoSize = true, Font = Theme.Ui, Margin = new Padding(3, 7, 3, 3) }, (i % 3) * 2, i / 3);
            os.Controls.Add(ctl, (i % 3) * 2 + 1, i / 3);
        }

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(6, 4, 6, 0), BackColor = Theme.Panel, WrapContents = false };
        var apply = new Button { Text = "この内容で実行(F5)", AutoSize = true, Height = 30, Font = Theme.UiBold, BackColor = Theme.Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        apply.Click += (_, _) => RunNow();
        var reset = new Button { Text = "シナリオの初期値に戻す", AutoSize = true, Height = 30, Font = Theme.Ui, FlatStyle = FlatStyle.System };
        reset.Click += (_, _) => LoadScenario(_sc.Id);
        buttons.Controls.Add(apply);
        buttons.Controls.Add(reset);
        buttons.Controls.Add(new Label
        {
            AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Margin = new Padding(12, 2, 3, 3),
            Text = "台本の書き方: compute 40(千サイクル) / compute 40~10%(ばらつき) / lock m・unlock m / take s [待ち上限µs]・give s / send q・recv q / delay 300(µs) / stack 900(B) / kick / yield / hang。「;」で区切る。\n" +
                   "優先度は大きいほど優先(FreeRTOS と同じ向き)。割り込みの NVIC は小さいほど緊急(Cortex-M の向き)。周期 0 のタスクは先頭の take/recv で起こされるイベント駆動。",
        });

        var inner = new TabControl { Dock = DockStyle.Fill, Font = Theme.Ui };
        inner.TabPages.Add(GridPage("タスク", _taskGrid));
        inner.TabPages.Add(GridPage("割り込み", _isrGrid));
        inner.TabPages.Add(GridPage("同期オブジェクト", _objGrid));
        inner.TabPages.Add(GridPage("故障の注入", _faultGrid));

        AddColumns(_taskGrid, ("名前", 110), ("優先度", 60), ("周期µs(0=イベント)", 130), ("締切µs(0=周期)", 120), ("開始ずれµs", 90), ("スタックB", 80));
        _taskGrid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "制御役", Width = 60 });
        _taskGrid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "FPU", Width = 50 });
        _taskGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "台本(本体)", Width = 520, DefaultCellStyle = { Font = Theme.MonoSmall } });
        _taskGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "説明", Width = 360 });

        AddColumns(_isrGrid, ("名前", 140), ("周期µs", 90), ("ゆらぎ±µs", 90), ("開始ずれµs", 90), ("本体 千サイクル", 120), ("NVIC 優先度", 100), ("通知(give:名前 / send:名前)", 220), ("説明", 420));
        AddColumns(_objGrid, ("名前", 160));
        var kind = new DataGridViewComboBoxColumn { HeaderText = "種類", Width = 150, FlatStyle = FlatStyle.Flat };
        kind.Items.AddRange(SyncJa);
        _objGrid.Columns.Add(kind);
        AddColumns(_objGrid, ("容量(キュー長/最大値)", 170), ("初期値", 80));

        var fk = new DataGridViewComboBoxColumn { HeaderText = "種類", Width = 150, FlatStyle = FlatStyle.Flat };
        fk.Items.AddRange(FaultJa);
        _faultGrid.Columns.Add(fk);
        AddColumns(_faultGrid, ("対象(タスク/割り込み名)", 200), ("開始 ms", 90), ("長さ ms", 90), ("値(B / µs 周期 / 倍率)", 180));

        page.Controls.Add(inner);
        page.Controls.Add(buttons);
        page.Controls.Add(os);
        return page;
    }

    static TabPage GridPage(string title, DataGridView g)
    {
        var p = new TabPage(title) { BackColor = Theme.Panel };
        p.Controls.Add(g);
        return p;
    }

    void FillSettings()
    {
        var o = _sc.Os;
        _policy.SelectedIndex = (int)o.Policy;
        _tick.Value = o.TickRateHz;
        _tickless.Checked = o.TicklessIdle;
        _slice.Checked = o.TimeSlicing;
        _mutex.SelectedIndex = (int)o.Mutex;
        _stack.SelectedIndex = Math.Clamp(o.StackCheck, 0, 2);
        _wdt.Value = (decimal)o.WatchdogMs;
        _checkin.Checked = o.WatchdogCheckin;
        _maxSys.Value = o.MaxSyscallPriority;
        _cs.Value = (decimal)o.ContextSwitchCycles;
        _tickCyc.Value = (decimal)o.TickIsrCycles;
        _api.Value = (decimal)o.KernelApiCycles;
        _isrCyc.Value = (decimal)o.IsrEntryExitCycles;
        _simMs.Value = (decimal)o.SimMs;
        _seed.Value = o.Seed;
        _battery.Value = (decimal)_sc.BatteryMah;
        _reboot.Value = (decimal)o.RebootMs;

        _taskGrid.Rows.Clear();
        foreach (var t in _sc.Tasks)
            _taskGrid.Rows.Add(t.Name, t.Priority, N(t.PeriodUs), N(t.DeadlineUs), N(t.OffsetUs), t.StackBytes, t.Role == ControlRole.Controller, t.UsesFpu, t.Body, t.Note);
        _isrGrid.Rows.Clear();
        foreach (var i in _sc.Isrs)
            _isrGrid.Rows.Add(i.Name, N(i.PeriodUs), N(i.JitterUs), N(i.OffsetUs), N(i.Kcycles), i.NvicPriority, i.Action, i.Note);
        _objGrid.Rows.Clear();
        foreach (var ob in _sc.Objects)
            _objGrid.Rows.Add(ob.Name, SyncJa[(int)ob.Kind], ob.Capacity, ob.Initial);
        _faultGrid.Rows.Clear();
        foreach (var f in _sc.Faults)
            _faultGrid.Rows.Add(FaultJa[(int)f.Kind], f.Target, N(f.AtMs), N(f.DurationMs), N(f.Value));
    }

    static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>画面の入力を読み取ってシナリオに反映する。誤りがあれば説明を返す。</summary>
    internal string? ReadSettings()
    {
        try
        {
            var o = _sc.Os;
            o.Policy = (SchedPolicy)_policy.SelectedIndex;
            o.TickRateHz = (int)_tick.Value;
            o.TicklessIdle = _tickless.Checked;
            o.TimeSlicing = _slice.Checked;
            o.Mutex = (MutexProtocol)_mutex.SelectedIndex;
            o.StackCheck = _stack.SelectedIndex;
            o.WatchdogMs = (double)_wdt.Value;
            o.WatchdogCheckin = _checkin.Checked;
            o.MaxSyscallPriority = (int)_maxSys.Value;
            o.ContextSwitchCycles = (double)_cs.Value;
            o.TickIsrCycles = (double)_tickCyc.Value;
            o.KernelApiCycles = (double)_api.Value;
            o.IsrEntryExitCycles = (double)_isrCyc.Value;
            o.SimMs = (double)_simMs.Value;
            o.Seed = (int)_seed.Value;
            o.RebootMs = (double)_reboot.Value;
            _sc.BatteryMah = (double)_battery.Value;

            var tasks = new List<TaskSpec>();
            foreach (DataGridViewRow r in _taskGrid.Rows)
            {
                if (r.IsNewRow || string.IsNullOrWhiteSpace(S(r, 0))) continue;
                var t = new TaskSpec
                {
                    Name = S(r, 0).Trim(), Priority = (int)D(r, 1), PeriodUs = D(r, 2), DeadlineUs = D(r, 3), OffsetUs = D(r, 4),
                    StackBytes = (int)D(r, 5), Role = r.Cells[6].Value is true ? ControlRole.Controller : ControlRole.None,
                    UsesFpu = r.Cells[7].Value is true, Body = S(r, 8), Note = S(r, 9),
                };
                OpParser.Parse(t.Body); // 書式の確認
                tasks.Add(t);
            }
            if (tasks.Count == 0) return "タスクが 1 つもありません。";
            var isrs = new List<IsrSpec>();
            foreach (DataGridViewRow r in _isrGrid.Rows)
            {
                if (r.IsNewRow || string.IsNullOrWhiteSpace(S(r, 0))) continue;
                var p = D(r, 1);
                if (p <= 0) return $"割り込み {S(r, 0)} の周期は 0 より大きくしてください。";
                isrs.Add(new IsrSpec { Name = S(r, 0).Trim(), PeriodUs = p, JitterUs = D(r, 2), OffsetUs = D(r, 3), Kcycles = D(r, 4), NvicPriority = (int)D(r, 5), Action = S(r, 6).Trim(), Note = S(r, 7) });
            }
            var objs = new List<SyncSpec>();
            foreach (DataGridViewRow r in _objGrid.Rows)
            {
                if (r.IsNewRow || string.IsNullOrWhiteSpace(S(r, 0))) continue;
                objs.Add(new SyncSpec { Name = S(r, 0).Trim(), Kind = (SyncKind)Math.Max(0, Array.IndexOf(SyncJa, S(r, 1))), Capacity = Math.Max(1, (int)D(r, 2)), Initial = (int)D(r, 3) });
            }
            var faults = new List<FaultSpec>();
            foreach (DataGridViewRow r in _faultGrid.Rows)
            {
                if (r.IsNewRow || string.IsNullOrWhiteSpace(S(r, 1))) continue;
                faults.Add(new FaultSpec { Kind = (FaultKind)Math.Max(0, Array.IndexOf(FaultJa, S(r, 0))), Target = S(r, 1).Trim(), AtMs = D(r, 2), DurationMs = D(r, 3), Value = D(r, 4) });
            }
            _sc.Tasks = tasks;
            _sc.Isrs = isrs;
            _sc.Objects = objs;
            _sc.Faults = faults;
            return null;
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
    }

    static string S(DataGridViewRow r, int i) => Convert.ToString(r.Cells[i].Value, CultureInfo.InvariantCulture) ?? "";

    static double D(DataGridViewRow r, int i)
    {
        var s = S(r, i).Trim();
        if (s.Length == 0) return 0;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new FormatException($"「{r.DataGridView!.Columns[i].HeaderText}」の「{s}」は数値ではありません。");
    }
}
