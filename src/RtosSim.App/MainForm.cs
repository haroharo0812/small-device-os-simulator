using System.Diagnostics;
using RtosSim.App.Views;
using RtosSim.Core;

namespace RtosSim.App;

sealed partial class MainForm : Form
{
    Scenario _sc;
    SimResult? _res;

    readonly ComboBox _scenarioBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 380, Font = Theme.Ui };
    readonly ComboBox _deviceBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300, Font = Theme.Ui };
    readonly Button _runButton = new() { Text = "▶ 実行", Width = 96, Height = 30, Font = Theme.UiBold, BackColor = Theme.Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
    readonly Label _status = new() { AutoSize = true, Font = Theme.Ui, ForeColor = Theme.Muted, Margin = new Padding(12, 9, 3, 3) };
    internal readonly TabControl Tabs = new() { Dock = DockStyle.Fill, Font = Theme.Ui, Padding = new Point(12, 5) };
    bool _loading;

    public MainForm()
    {
        Text = "小型デバイス OS 開発シミュレーター(ドローン・ラジコンカー・センサー端末)— 仮案";
        Font = Theme.Ui;
        BackColor = Theme.Back;
        ClientSize = new Size(1500, 920);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1100, 700);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        _sc = ScenarioCatalog.Get(ScenarioCatalog.All[0].Id);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 6, 8, 2), BackColor = Color.White, WrapContents = false };
        top.Controls.Add(Theme.Caption("シナリオ"));
        top.Controls.Add(_scenarioBox);
        top.Controls.Add(Theme.Caption("  マイコン"));
        top.Controls.Add(_deviceBox);
        top.Controls.Add(_runButton);
        top.Controls.Add(_status);
        foreach (var s in ScenarioCatalog.All) _scenarioBox.Items.Add(s.Title);
        foreach (var d in DeviceCatalog.All) _deviceBox.Items.Add(d.ToString());
        _scenarioBox.SelectedIndexChanged += (_, _) => { if (!_loading) LoadScenario(ScenarioCatalog.All[_scenarioBox.SelectedIndex].Id); };
        _deviceBox.SelectedIndexChanged += (_, _) => { if (!_loading) { _sc.DeviceId = DeviceCatalog.All[_deviceBox.SelectedIndex].Id; RunNow(); } };
        _runButton.Click += (_, _) => RunNow();

        Tabs.TabPages.Add(BuildOverviewTab());
        Tabs.TabPages.Add(BuildTimelineTab());
        Tabs.TabPages.Add(BuildSettingsTab());
        Tabs.TabPages.Add(BuildAnalysisTab());
        Tabs.TabPages.Add(BuildControlTab());
        Tabs.TabPages.Add(BuildMemoryTab());
        Tabs.TabPages.Add(BuildSwitchTab());
        Tabs.TabPages.Add(BuildBootTab());
        Tabs.TabPages.Add(BuildCodeTab());
        Tabs.TabPages.Add(BuildKnowledgeTab());

        Controls.Add(Tabs);
        Controls.Add(top);

        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F5) { RunNow(); e.Handled = true; }
            if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D9) { Tabs.SelectedIndex = Math.Min(Tabs.TabCount - 1, e.KeyCode - Keys.D1); e.Handled = true; }
            if (e.Control && e.KeyCode == Keys.D0) { Tabs.SelectedIndex = Tabs.TabCount - 1; e.Handled = true; }
        };

        LoadScenario(_sc.Id);
    }

    public void LoadScenario(string id)
    {
        _loading = true;
        _sc = ScenarioCatalog.Get(id);
        _scenarioBox.SelectedIndex = ScenarioCatalog.All.ToList().FindIndex(s => s.Id == id);
        _deviceBox.SelectedIndex = DeviceCatalog.All.ToList().FindIndex(d => d.Id == _sc.DeviceId);
        _overviewList.SelectedIndex = _scenarioBox.SelectedIndex;
        _loading = false;
        FillSettings();
        RunNow();
    }

    public void RunNow()
    {
        var err = ReadSettings();
        if (err is not null)
        {
            MessageBox.Show(this, err, "設定の誤り", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Cursor = Cursors.WaitCursor;
        try
        {
            var sw = Stopwatch.StartNew();
            _res = Kernel.Run(_sc);
            sw.Stop();
            var d = _res.Device;
            _status.Text = $"{d.Name} {d.Mhz:0}MHz ・ CPU 使用率 {_res.CpuLoad:P1} ・ 締切超過 {_res.TotalMisses} 回 ・ 再起動 {_res.Resets} 回(計算 {sw.ElapsedMilliseconds}ms)";
            _status.ForeColor = _res.TotalMisses > 0 || _res.Resets > 0 ? Theme.Bad : Theme.Good;
            UpdateOverview();
            UpdateTimeline();
            UpdateAnalysis();
            UpdateControl();
            UpdateMemory();
            UpdateBoot();
            UpdateCode();
        }
        finally { Cursor = Cursors.Default; }
    }

    internal Scenario CurrentScenario => _sc;
    internal SimResult? CurrentResult => _res;

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
