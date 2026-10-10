using RtosSim.App.Views;
using RtosSim.Core;

namespace RtosSim.App;

sealed partial class MainForm
{
    readonly DataGridView _anaGrid = Theme.Grid();
    readonly TextBox _anaNotes = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = Theme.Ui, BorderStyle = BorderStyle.None, BackColor = Theme.Panel, ScrollBars = ScrollBars.Vertical };
    readonly PlotView _plantPlot = new() { Dock = DockStyle.Fill };
    readonly PlotView _cmdPlot = new() { Dock = DockStyle.Fill };
    readonly HistogramView _latHist = new() { Dock = DockStyle.Fill };
    readonly Label _controlInfo = new() { Dock = DockStyle.Top, Height = 54, Font = Theme.Ui, Padding = new Padding(10, 6, 10, 0), BackColor = Theme.Panel };

    TabPage BuildAnalysisTab()
    {
        var page = new TabPage("④ 机上の解析") { BackColor = Theme.Back };
        AddColumns(_anaGrid, ("タスク", 120), ("優先度", 64), ("C 最悪実行µs", 110), ("T 周期µs", 90), ("D 締切µs", 90), ("使用率", 72), ("B 待たされµs", 110),
            ("R 解析の最悪応答µs", 150), ("実測の最大応答µs", 140), ("判定", 90), ("メモ", 520));
        var split = Theme.Split(420, Orientation.Horizontal);
        split.Panel1.Controls.Add(_anaGrid);
        split.Panel2.Controls.Add(Wrap(_anaNotes));
        page.Controls.Add(split);
        page.Controls.Add(new Label
        {
            Dock = DockStyle.Top, Height = 52, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Panel, Padding = new Padding(10, 6, 10, 0),
            Text = "実行せずに式で「最悪いつ終わるか」を求める(応答時間解析 R = C + B + Σ⌈R/Tj⌉·Cj)。割り込みとティックは最優先の干渉として足し、C には切替 2 回分と API の手間を含める。" +
                   "解析は最悪の重なりを仮定するので、ふつうは実測(シミュレーション)以上になる。実測の方が大きい場合は、モデルに入っていない要因(取りこぼし・連鎖・再起動)を疑う。",
        });
        return page;
    }

    void UpdateAnalysis()
    {
        if (_res is null) return;
        var rep = Analyzer.Analyze(_sc);
        _anaGrid.Rows.Clear();
        foreach (var r in rep.Rows)
        {
            var measured = _res.Tasks.FirstOrDefault(t => t.Name == r.Name);
            var i = _anaGrid.Rows.Add(r.Name, r.Priority, r.CUs.ToString("0.0"), r.TUs > 0 ? r.TUs.ToString("0") : "-", r.DUs > 0 ? r.DUs.ToString("0") : "-",
                r.TUs > 0 ? r.Utilization.ToString("P1") : "-", r.BlockingUnbounded ? $"{r.BlockingUs:0.0} + 上限なし" : r.BlockingUs.ToString("0.0"),
                r.ResponseUs?.ToString("0.0") ?? "-", measured?.MaxResponseUs.ToString("0.0") ?? "-", r.Verdict, r.Note);
            var row = _anaGrid.Rows[i];
            row.Cells[9].Style.ForeColor = r.Verdict.StartsWith("○") ? Theme.Good : r.Verdict.StartsWith("×") ? Theme.Bad : Theme.Muted;
            row.Cells[9].Style.Font = Theme.UiBold;
            if (r.ResponseUs is { } ra && measured is not null && measured.MaxResponseUs > ra * 1.02) row.Cells[8].Style.ForeColor = Theme.Warn;
        }
        _anaGrid.ClearSelection();
        _anaNotes.Text = string.Join(Environment.NewLine + Environment.NewLine, rep.Notes) + Environment.NewLine + Environment.NewLine +
            "読み方: B は「自分より低い優先度のタスクが持つミューテックスで待たされる時間」。継承なしで、間の優先度のタスクがいると B に上限がない(優先度逆転)。" +
            "優先度上限(即時天井)なら低いタスクに待たされるのは 1 区間だけ、継承なら使うミューテックスごとに 1 区間ずつ。協調型は低い優先度のタスクが 1 回走り切るのを待つので B が大きい。";
    }

    TabPage BuildControlTab()
    {
        var page = new TabPage("⑤ 制御への影響") { BackColor = Theme.Back };
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Theme.GridLine, Padding = new Padding(0) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        table.Controls.Add(_plantPlot, 0, 0);
        table.SetColumnSpan(_plantPlot, 2);
        table.Controls.Add(_cmdPlot, 0, 1);
        table.Controls.Add(_latHist, 1, 1);
        page.Controls.Add(table);
        page.Controls.Add(_controlInfo);
        return page;
    }

    void UpdateControl()
    {
        if (_res is null) return;
        _plantPlot.Series.Clear(); _plantPlot.Markers.Clear(); _plantPlot.HLines.Clear();
        _cmdPlot.Series.Clear(); _cmdPlot.Markers.Clear();
        var p = _res.Plant;
        if (p is null)
        {
            _controlInfo.Text = "このシナリオには制御対象(ドローン/ラジコンカー)がありません。①〜⑥ や ⑨〜⑪ を選ぶと、OS の動きが姿勢や走行にどう響くかを見られます。";
            _latHist.Values = Array.Empty<double>();
            _plantPlot.Title = "(制御対象なし)";
            _cmdPlot.Title = "";
            _plantPlot.Invalidate(); _cmdPlot.Invalidate(); _latHist.Invalidate();
            return;
        }
        var drone = p is DroneRollPlant;
        double Conv(double v) => drone ? DroneRollPlant.ToDisplay(v) : v;
        var h = p.History;
        _plantPlot.Title = drone ? "ロール角(度)— 灰の破線が目標、青が実際" : "横位置(m)— 灰の破線が目標の車線、青が実際";
        _plantPlot.XLabel = "時間 ms";
        _plantPlot.Series.Add(new Series("目標", Color.FromArgb(150, 150, 150), h.Select(x => new PointF((float)x.TimeMs, (float)Conv(x.Reference))).ToList(), 1.6f, true));
        _plantPlot.Series.Add(new Series("実際", Theme.Accent, h.Select(x => new PointF((float)x.TimeMs, (float)Conv(x.Value))).ToList(), 2f));
        _plantPlot.HLines.Add((Conv(p.FailLimit), drone ? "失敗の線(墜落とみなす)" : "失敗の線(コースアウト)", Theme.Bad));
        _plantPlot.HLines.Add((-Conv(p.FailLimit), "", Theme.Bad));
        _plantPlot.YMin = drone ? -40 : -0.4;
        _plantPlot.YMax = drone ? 40 : 0.9;
        foreach (var m in _res.Marks.Where(m => m.Kind is MarkKind.WatchdogReset or MarkKind.Fault or MarkKind.StackDetected or MarkKind.HardFault))
            _plantPlot.Markers.Add(new VMarker(m.TimeNs / 1e6, m.Kind == MarkKind.Fault ? "故障" : m.Kind == MarkKind.WatchdogReset ? "再起動" : "停止", m.Kind == MarkKind.Fault ? Color.FromArgb(200, 0, 160) : Theme.Bad));
        _plantPlot.Markers.Add(new VMarker(drone ? 1200 : 1500, drone ? "突風" : "段差", Theme.Muted));

        _cmdPlot.Title = drone ? "モーターの指令(角加速度)" : "舵角(rad)";
        _cmdPlot.XLabel = "時間 ms";
        _cmdPlot.Series.Add(new Series(drone ? "指令" : "舵角", Theme.Good, h.Select(x => new PointF((float)x.TimeMs, (float)x.Command)).ToList(), 1.3f));
        foreach (var m in _plantPlot.Markers) _cmdPlot.Markers.Add(m);

        var lat = p.LatenciesUs;
        _latHist.Title = "入力→出力の遅れ(センサー値を得てからモーター/サーボへ出すまで)";
        _latHist.XLabel = "遅れ";
        _latHist.Values = lat;
        _latHist.Limit = drone ? 13_000 : 67_000;
        _latHist.LimitText = drone ? "設計上の遅れ余裕 約13ms" : "設計上の遅れ余裕 約67ms";

        var maxErr = drone ? $"{DroneRollPlant.ToDisplay(p.MaxAbsError):0.0}°" : $"{p.MaxAbsError:0.000}m";
        _controlInfo.Text = $"{p.Name}: 目標を変えた直後を除く最大のずれ {maxErr} ・ 制御の更新 {p.Updates} 回 ・ 遅れ 最大 {(lat.Count > 0 ? lat.Max() : 0):0} µs / 平均 {(lat.Count > 0 ? lat.Average() : 0):0} µs" +
            (p.FailedAtMs is { } f ? $" ・ {f:0}ms で失敗(限界を超えた)" : "") +
            $"\n制御タスクが仕事を始めた(割り込み起点ならデータが届いた)時刻にセンサーを読み、仕事を終えた時刻に出力する。OS の待ち・横取り・再起動で遅れが伸びると、目標への追従が乱れる。(制御対象は 1 軸の簡単なモデル)";
        _controlInfo.ForeColor = p.FailedAtMs is not null ? Theme.Bad : Theme.Text;
        _plantPlot.Invalidate(); _cmdPlot.Invalidate(); _latHist.Invalidate();
    }
}
