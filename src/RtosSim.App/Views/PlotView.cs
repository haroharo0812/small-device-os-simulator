namespace RtosSim.App.Views;

sealed record Series(string Name, Color Color, IReadOnlyList<PointF> Points, float Width = 1.6f, bool Dashed = false);

sealed record VMarker(double X, string Text, Color Color);

/// <summary>折れ線グラフ(複数系列・縦の目印線)。</summary>
sealed class PlotView : Control
{
    public string Title { get; set; } = "";
    public string XLabel { get; set; } = "";
    public string YLabel { get; set; } = "";
    public List<Series> Series { get; } = new();
    public List<VMarker> Markers { get; } = new();
    public double? YMin { get; set; }
    public double? YMax { get; set; }
    public List<(double Y, string Text, Color Color)> HLines { get; } = new();

    public PlotView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Panel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var area = new Rectangle(64, 52, Width - 84, Height - 84);
        TextRenderer.DrawText(g, Title, Theme.UiBold, new Point(8, 6), Theme.Text);
        if (area.Width < 20 || area.Height < 20) return;
        var pts = Series.SelectMany(s => s.Points).ToList();
        if (pts.Count == 0)
        {
            TextRenderer.DrawText(g, "(データなし)", Theme.Ui, new Point(area.X + 8, area.Y + 8), Theme.Muted);
            return;
        }
        double x0 = pts.Min(p => p.X), x1 = pts.Max(p => p.X);
        double y0 = YMin ?? pts.Min(p => p.Y), y1 = YMax ?? pts.Max(p => p.Y);
        foreach (var h in HLines) { y0 = Math.Min(y0, h.Y); y1 = Math.Max(y1, h.Y); }
        if (YMin is null || YMax is null)
        {
            var pad = (y1 - y0) * 0.08 + 1e-9;
            if (YMin is null) y0 -= pad;
            if (YMax is null) y1 += pad;
        }
        if (x1 - x0 < 1e-12) x1 = x0 + 1;
        float X(double v) => (float)(area.X + (v - x0) / (x1 - x0) * area.Width);
        float Y(double v) => (float)(area.Bottom - (Math.Clamp(v, y0, y1) - y0) / (y1 - y0) * area.Height);

        using var grid = new Pen(Theme.GridLine);
        var ys = NiceStep((y1 - y0) / 5);
        for (var v = Math.Ceiling(y0 / ys) * ys; v <= y1 + 1e-9; v += ys)
        {
            var y = Y(v);
            g.DrawLine(grid, area.X, y, area.Right, y);
            TextRenderer.DrawText(g, Fmt(v), Theme.Small, new Rectangle(0, (int)y - 8, area.X - 4, 16), Theme.Muted, TextFormatFlags.Right);
        }
        var xs = NiceStep((x1 - x0) / 6);
        for (var v = Math.Ceiling(x0 / xs) * xs; v <= x1 + 1e-9; v += xs)
        {
            var x = X(v);
            g.DrawLine(grid, x, area.Y, x, area.Bottom);
            TextRenderer.DrawText(g, Fmt(v), Theme.Small, new Point((int)x - 14, area.Bottom + 4), Theme.Muted);
        }
        TextRenderer.DrawText(g, XLabel, Theme.Small, new Point(area.Right - 120, area.Bottom + 18), Theme.Muted);
        TextRenderer.DrawText(g, YLabel, Theme.Small, new Point(4, 14), Theme.Muted);
        foreach (var h in HLines)
        {
            using var p = new Pen(h.Color, 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
            g.DrawLine(p, area.X, Y(h.Y), area.Right, Y(h.Y));
            TextRenderer.DrawText(g, h.Text, Theme.Small, new Point(area.X + 4, (int)Y(h.Y) + 2), h.Color);
        }
        foreach (var m in Markers)
        {
            if (m.X < x0 || m.X > x1) continue;
            using var p = new Pen(m.Color, 1.5f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            var x = X(m.X);
            g.DrawLine(p, x, area.Y, x, area.Bottom);
            TextRenderer.DrawText(g, m.Text, Theme.Small, new Point((int)x + 3, area.Y + 18), m.Color);
        }
        g.SetClip(area);
        foreach (var s in Series)
        {
            if (s.Points.Count < 2) continue;
            using var pen = new Pen(s.Color, s.Width);
            if (s.Dashed) pen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
            var arr = s.Points.Select(p => new PointF(X(p.X), Y(p.Y))).ToArray();
            g.DrawLines(pen, arr);
        }
        g.ResetClip();
        // 凡例(題名の下)
        var lx = area.X;
        foreach (var s in Series)
        {
            using var b = new SolidBrush(s.Color);
            g.FillRectangle(b, lx, 34, 16, 4);
            TextRenderer.DrawText(g, s.Name, Theme.Small, new Point(lx + 20, 27), Theme.Text);
            lx += 30 + TextRenderer.MeasureText(s.Name, Theme.Small).Width;
        }
    }

    static double NiceStep(double raw)
    {
        if (raw <= 0) return 1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var n = raw / p;
        return (n < 1.5 ? 1 : n < 3.5 ? 2 : n < 7.5 ? 5 : 10) * p;
    }

    static string Fmt(double v) => Math.Abs(v) < 1e-9 ? "0" : Math.Abs(v) >= 1000 ? v.ToString("0") : Math.Abs(v) >= 10 ? v.ToString("0.#") : v.ToString("0.###");
}

/// <summary>度数分布(棒グラフ)。</summary>
sealed class HistogramView : Control
{
    public string Title { get; set; } = "";
    public string XLabel { get; set; } = "";
    public IReadOnlyList<double> Values { get; set; } = Array.Empty<double>();
    public double? Limit { get; set; }
    public string LimitText { get; set; } = "";
    public Color BarColor { get; set; } = Theme.Accent;

    public HistogramView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Panel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        TextRenderer.DrawText(g, Title, Theme.UiBold, new Point(8, 6), Theme.Text);
        var area = new Rectangle(56, 32, Width - 76, Height - 64);
        if (Values.Count == 0 || area.Width < 20 || area.Height < 20)
        {
            TextRenderer.DrawText(g, "(データなし)", Theme.Ui, new Point(16, 36), Theme.Muted);
            return;
        }
        var max = Math.Max(Values.Max(), Limit ?? 0) * 1.05 + 1e-9;
        const int bins = 40;
        var counts = new int[bins];
        foreach (var v in Values) counts[Math.Clamp((int)(v / max * bins), 0, bins - 1)]++;
        var top = Math.Max(1, counts.Max());
        var bw = (float)area.Width / bins;
        using var b = new SolidBrush(BarColor);
        for (var i = 0; i < bins; i++)
        {
            if (counts[i] == 0) continue;
            var h = Math.Max(1f, (float)Math.Log10(1 + counts[i]) / (float)Math.Log10(1 + top) * area.Height);
            g.FillRectangle(b, area.X + i * bw + 1, area.Bottom - h, bw - 2, h);
        }
        using var axis = new Pen(Theme.GridLine);
        g.DrawLine(axis, area.X, area.Bottom, area.Right, area.Bottom);
        for (var i = 0; i <= 4; i++)
        {
            var v = max * i / 4;
            var x = area.X + area.Width * i / 4;
            TextRenderer.DrawText(g, v >= 1000 ? $"{v / 1000:0.#}ms" : $"{v:0}µs", Theme.Small, new Point(x - 10, area.Bottom + 4), Theme.Muted);
        }
        TextRenderer.DrawText(g, XLabel + "(縦軸は回数の対数)", Theme.Small, new Point(area.Right - 260, area.Bottom + 20), Theme.Muted);
        if (Limit is { } lim)
        {
            var x = area.X + (float)(lim / max * area.Width);
            using var p = new Pen(Theme.Bad, 1.5f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            g.DrawLine(p, x, area.Y, x, area.Bottom);
            var tw = TextRenderer.MeasureText(LimitText, Theme.Small).Width;
            var tx = x + 3 + tw > Width - 4 ? (int)x - tw - 3 : (int)x + 3;
            TextRenderer.DrawText(g, LimitText, Theme.Small, new Point(tx, area.Y), Theme.Bad);
        }
    }
}
