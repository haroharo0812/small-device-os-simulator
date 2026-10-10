using System.Drawing.Drawing2D;
using RtosSim.Core;

namespace RtosSim.App.Views;

/// <summary>
/// CPU が「いつ・何を」実行したかを横軸=時間、縦=レーン(割り込み・ティック・切替・タスク・アイドル)で描く。
/// ホイールで拡大縮小、ドラッグで移動、マウスを載せると詳細を表示。
/// </summary>
sealed class TimelineView : Control
{
    const int LabelW = 168;
    int LaneH => _order.Count == 0 ? 24 : Math.Clamp((Height - AxisH - 8) / _order.Count, 22, 40);
    const int AxisH = 26;

    SimResult? _r;
    List<LaneInfo> _order = new();
    readonly Dictionary<int, int> _row = new();
    long _start;
    long _span = 20_000_000;
    Point? _drag;
    long _dragStart;
    readonly ToolTip _tip = new() { InitialDelay = 150, ReshowDelay = 50, AutoPopDelay = 20000 };
    string _lastTip = "";

    public event Action? ViewChanged;

    public TimelineView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Panel;
        Font = Theme.Ui;
    }

    public long ViewStart => _start;
    public long ViewSpan => _span;

    public void SetResult(SimResult r)
    {
        _r = r;
        // 並び: 割り込み(緊急な順)→ ティック → 切替 → タスク(優先度の高い順)→ アイドル → 起動/停止
        _order = r.Lanes.Where(l => l.Kind == LaneKind.Isr).OrderBy(l => l.Priority)
            .Concat(r.Lanes.Where(l => l.Kind is LaneKind.Tick or LaneKind.Switch))
            .Concat(r.Lanes.Where(l => l.Kind == LaneKind.Task).OrderByDescending(l => l.Priority).ThenBy(l => l.Index))
            .Concat(r.Lanes.Where(l => l.Kind is LaneKind.Idle or LaneKind.System))
            .ToList();
        _row.Clear();
        for (var i = 0; i < _order.Count; i++) _row[_order[i].Index] = i;
        SetView(0, Math.Min(20_000_000, Math.Max(1000, r.TotalNs)));
    }

    public void SetView(long start, long span)
    {
        if (_r is null) return;
        span = Math.Clamp(span, 2_000, Math.Max(2_000, _r.TotalNs));
        start = Math.Clamp(start, 0, Math.Max(0, _r.TotalNs - span));
        _start = start;
        _span = span;
        Invalidate();
        ViewChanged?.Invoke();
    }

    public void ShowAll() { if (_r is not null) SetView(0, _r.TotalNs); }

    public void Zoom(double factor, long? anchor = null)
    {
        var a = anchor ?? _start + _span / 2;
        var newSpan = (long)(_span * factor);
        var ratio = (double)(a - _start) / _span;
        SetView(a - (long)(newSpan * ratio), newSpan);
    }

    /// <summary>今の表示より後ろで、最初の「目立つできごと」へ移る。</summary>
    public string? JumpToNext()
    {
        if (_r is null) return null;
        var after = _start + _span / 2 + 1;
        var m = _r.Marks.FirstOrDefault(x => x.TimeNs > after && IsNotable(x.Kind));
        if (m.Text is null) return null;
        SetView(m.TimeNs - _span / 2, _span);
        return $"{Theme.FormatTime(m.TimeNs)}  {m.Text}";
    }

    static bool IsNotable(MarkKind k) => k is MarkKind.DeadlineMiss or MarkKind.Deadlock or MarkKind.StackOverflow or MarkKind.StackDetected
        or MarkKind.HardFault or MarkKind.WatchdogReset or MarkKind.Fault or MarkKind.BlockMutex or MarkKind.PrioBoost or MarkKind.ApiViolation;

    double X(long ns) => LabelW + (double)(ns - _start) / _span * (Width - LabelW - 8);
    long T(int x) => _start + (long)((double)(x - LabelW) / Math.Max(1, Width - LabelW - 8) * _span);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_r is null)
        {
            TextRenderer.DrawText(g, "「実行」を押すとタイムラインが表示されます。", Theme.Ui, new Point(16, 16), Theme.Muted);
            return;
        }
        var plotW = Width - LabelW - 8;
        // レーンの背景と名前
        for (var i = 0; i < _order.Count; i++)
        {
            var y = AxisH + i * LaneH;
            if (i % 2 == 1) using (var b = new SolidBrush(Color.FromArgb(247, 249, 252))) g.FillRectangle(b, 0, y, Width, LaneH);
            var lane = _order[i];
            var label = lane.Kind switch
            {
                LaneKind.Isr => $"⚡ {lane.Name} (NVIC {lane.Priority})",
                LaneKind.Task => $"{lane.Name}  [優先度 {lane.Priority}]",
                _ => lane.Name,
            };
            var col = lane.Kind == LaneKind.Task ? Theme.TaskColor(lane.Index) : lane.Kind == LaneKind.Isr ? Theme.Isr : Theme.Muted;
            TextRenderer.DrawText(g, label, Theme.Small, new Rectangle(4, y, LabelW - 8, LaneH), col,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        using (var pen = new Pen(Theme.GridLine)) g.DrawLine(pen, LabelW - 2, 0, LabelW - 2, Height);
        DrawAxis(g, plotW);

        // 区間(開始時刻で並んでいるので二分探索で表示範囲の先頭を探す)
        var segs = _r.Segs;
        var lo = 0; var hi = segs.Count;
        while (lo < hi) { var mid = (lo + hi) / 2; if (segs[mid].EndNs < _start) lo = mid + 1; else hi = mid; }
        var lastX = new Dictionary<int, int>();
        var end = _start + _span;
        var g2 = g;
        using var boosted = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(200, 255, 255, 255), Color.Transparent);
        for (var i = lo; i < segs.Count && segs[i].StartNs <= end; i++)
        {
            var s = segs[i];
            if (!_row.TryGetValue(s.Lane, out var row)) continue;
            var x1 = (int)Math.Floor(X(Math.Max(s.StartNs, _start)));
            var x2 = (int)Math.Ceiling(X(Math.Min(s.EndNs, end)));
            if (x2 <= x1) x2 = x1 + 1;
            if (lastX.TryGetValue(s.Lane, out var lx) && x2 <= lx) continue;
            lastX[s.Lane] = x2;
            var y = AxisH + row * LaneH + 4;
            var h = LaneH - 8;
            if (s.Kind == SegKind.Idle) { y += h / 3; h = h / 3; }
            using var b = new SolidBrush(Theme.SegColor(s.Kind, s.Lane));
            g2.FillRectangle(b, x1, y, x2 - x1, h);
            var lane = _order[row];
            if (s.Kind == SegKind.Task && s.Prio > lane.Priority && x2 - x1 >= 2)
            {
                g2.FillRectangle(boosted, x1, y, x2 - x1, h);
                using var p = new Pen(Theme.Warn, 2);
                g2.DrawRectangle(p, x1, y, x2 - x1, h);
            }
        }
        DrawMarks(g);
    }

    void DrawAxis(Graphics g, int plotW)
    {
        var step = NiceStep(_span / 8.0);
        var first = (long)Math.Ceiling(_start / step) * (long)step;
        using var pen = new Pen(Theme.GridLine);
        for (var t = (double)first; t <= _start + _span; t += step)
        {
            var x = (int)X((long)t);
            g.DrawLine(pen, x, AxisH - 4, x, AxisH + _order.Count * LaneH);
            TextRenderer.DrawText(g, Theme.FormatTime(t), Theme.Small, new Point(x + 2, 4), Theme.Muted);
        }
    }

    static double NiceStep(double raw)
    {
        var p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1, raw))));
        var n = raw / p;
        return (n < 1.5 ? 1 : n < 3.5 ? 2 : n < 7.5 ? 5 : 10) * p;
    }

    void DrawMarks(Graphics g)
    {
        if (_r is null) return;
        var end = _start + _span;
        var bottom = AxisH + _order.Count * LaneH;
        var lastDrawn = new Dictionary<(int, MarkKind), int>();
        foreach (var m in _r.Marks)
        {
            if (m.TimeNs < _start || m.TimeNs > end) continue;
            var x = (int)X(m.TimeNs);
            if (lastDrawn.TryGetValue((m.Lane, m.Kind), out var lx) && Math.Abs(x - lx) < 3) continue;
            lastDrawn[(m.Lane, m.Kind)] = x;
            var row = _row.TryGetValue(m.Lane, out var r) ? r : _order.Count - 1;
            var y = AxisH + row * LaneH;
            switch (m.Kind)
            {
                case MarkKind.Release:
                    using (var p = new Pen(Color.FromArgb(150, 90, 100, 115))) g.DrawLine(p, x, y + 1, x, y + 6);
                    break;
                case MarkKind.DeadlineMiss:
                    using (var p = new Pen(Theme.Bad, 2))
                    {
                        g.DrawLine(p, x - 4, y + 2, x + 4, y + 10);
                        g.DrawLine(p, x + 4, y + 2, x - 4, y + 10);
                    }
                    break;
                case MarkKind.Lock:
                    using (var b = new SolidBrush(Theme.Good)) g.FillPolygon(b, new[] { new Point(x, y + LaneH - 2), new Point(x - 4, y + LaneH - 8), new Point(x + 4, y + LaneH - 8) });
                    break;
                case MarkKind.Unlock:
                    using (var p = new Pen(Theme.Good, 2)) g.DrawLine(p, x, y + LaneH - 8, x, y + LaneH - 1);
                    break;
                case MarkKind.BlockMutex:
                case MarkKind.Timeout:
                case MarkKind.QueueFull:
                case MarkKind.IsrLost:
                    using (var b = new SolidBrush(Theme.Warn)) g.FillEllipse(b, x - 3, y + LaneH / 2 - 3, 7, 7);
                    break;
                case MarkKind.PrioBoost:
                case MarkKind.PrioRestore:
                    using (var p = new Pen(Theme.Warn, 2))
                    {
                        var up = m.Kind == MarkKind.PrioBoost;
                        g.DrawLine(p, x, y + 4, x, y + LaneH - 4);
                        g.DrawLine(p, x - 3, up ? y + 8 : y + LaneH - 8, x, up ? y + 4 : y + LaneH - 4);
                        g.DrawLine(p, x + 3, up ? y + 8 : y + LaneH - 8, x, up ? y + 4 : y + LaneH - 4);
                    }
                    break;
                case MarkKind.Deadlock:
                case MarkKind.StackOverflow:
                case MarkKind.StackDetected:
                case MarkKind.HardFault:
                case MarkKind.WatchdogReset:
                case MarkKind.Fault:
                case MarkKind.ApiViolation:
                    var color = m.Kind == MarkKind.Fault ? Color.FromArgb(200, 0, 160) : m.Kind == MarkKind.ApiViolation ? Theme.Warn : Theme.Bad;
                    using (var p = new Pen(color, 2) { DashStyle = DashStyle.Dash }) g.DrawLine(p, x, AxisH, x, bottom);
                    var text = m.Text.Length > 46 ? m.Text[..46] + "…" : m.Text;
                    var size = TextRenderer.MeasureText(text, Theme.Small);
                    var tx = Math.Min(x + 3, Width - size.Width - 4);
                    using (var b = new SolidBrush(Color.FromArgb(235, 255, 255, 255))) g.FillRectangle(b, tx, y + 2, size.Width, size.Height);
                    TextRenderer.DrawText(g, text, Theme.Small, new Point(tx, y + 2), color, TextFormatFlags.NoPrefix);
                    break;
            }
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_r is null || e.X < LabelW) return;
        Zoom(e.Delta > 0 ? 0.7 : 1 / 0.7, T(e.X));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button == MouseButtons.Left) { _drag = e.Location; _dragStart = _start; Cursor = Cursors.SizeWE; }
    }

    protected override void OnMouseUp(MouseEventArgs e) { _drag = null; Cursor = Cursors.Default; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_r is null) return;
        if (_drag is { } d)
        {
            var dt = (long)((double)(d.X - e.X) / Math.Max(1, Width - LabelW - 8) * _span);
            SetView(_dragStart + dt, _span);
            return;
        }
        var tip = HitText(e.Location);
        if (tip != _lastTip)
        {
            _lastTip = tip;
            if (tip.Length == 0) _tip.Hide(this); else _tip.Show(tip, this, e.X + 14, e.Y + 16);
        }
    }

    protected override void OnMouseLeave(EventArgs e) { _tip.Hide(this); _lastTip = ""; }

    string HitText(Point p)
    {
        if (_r is null || p.X < LabelW || p.Y < AxisH) return "";
        var row = (p.Y - AxisH) / LaneH;
        if (row < 0 || row >= _order.Count) return "";
        var lane = _order[row];
        var t = T(p.X);
        var tol = (long)(_span / Math.Max(1, Width - LabelW) * 4);
        var lines = new List<string>();
        var segs = _r.Segs;
        var lo = 0; var hi = segs.Count;
        while (lo < hi) { var mid = (lo + hi) / 2; if (segs[mid].EndNs < t - tol) lo = mid + 1; else hi = mid; }
        for (var k = lo; k < segs.Count && segs[k].StartNs <= t + tol; k++)
        {
            var s = segs[k];
            if (s.Lane != lane.Index) continue;
            var what = s.Kind switch
            {
                SegKind.Task => s.Prio > lane.Priority ? $"実行中(優先度 {lane.Priority}→{s.Prio} に引き上げ中)" : "実行中",
                SegKind.Isr => "割り込み処理",
                SegKind.Tick => "ティック処理(時刻を進め、待ちの切れたタスクを起こす)",
                SegKind.Switch => "コンテキスト切替(レジスタの退避と復元)",
                SegKind.Idle => "アイドル(眠っている)",
                SegKind.Boot => "起動中(タスクも割り込みも動かない)",
                _ => "停止(フック関数/HardFault の無限ループ)",
            };
            lines.Add($"{lane.Name}: {what}\n{Theme.FormatTime(s.StartNs)} 〜 {Theme.FormatTime(s.EndNs)}(長さ {Theme.FormatTime(s.EndNs - s.StartNs)})");
            if (lines.Count >= 2) break;
        }
        foreach (var m in _r.Marks)
        {
            if (m.Text.Length == 0 || Math.Abs(m.TimeNs - t) > tol) continue;
            if (m.Lane != lane.Index && !IsNotable(m.Kind)) continue;
            lines.Add($"● {Theme.FormatTime(m.TimeNs)} {m.Text}");
            if (lines.Count >= 5) break;
        }
        return string.Join("\n", lines);
    }
}
