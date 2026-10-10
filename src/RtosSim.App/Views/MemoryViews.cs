using RtosSim.Core;

namespace RtosSim.App.Views;

/// <summary>ヒープの中身を 1 本の帯で描く(使用中=色、空き=白、管理領域=濃い縁)。</summary>
sealed class HeapBarView : Control
{
    public HeapStep? Step { get; set; }
    public int Total { get; set; } = 16384;
    public IReadOnlyList<int> RegionStarts { get; set; } = new[] { 0 };

    public HeapBarView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Panel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (Step is null) return;
        var rows = 4;
        var area = new Rectangle(10, 30, Width - 20, Height - 70);
        var rowH = area.Height / rows;
        var perRow = (double)Total / rows;
        TextRenderer.DrawText(g, $"手順 {Step.Index}: {Step.Action}", Theme.UiBold, new Point(10, 6), Step.Ok ? Theme.Text : Theme.Bad);
        void Fill(int offset, int size, Brush b, bool outline)
        {
            var o = offset;
            var remain = size;
            while (remain > 0)
            {
                var row = (int)(o / perRow);
                if (row >= rows) break;
                var rowStart = row * perRow;
                var take = (int)Math.Min(remain, rowStart + perRow - o);
                var x1 = area.X + (float)((o - rowStart) / perRow * area.Width);
                var w = Math.Max(1f, (float)(take / perRow * area.Width));
                var y = area.Y + row * rowH + 2;
                g.FillRectangle(b, x1, y, w, rowH - 6);
                if (outline) using (var p = new Pen(Color.FromArgb(80, 0, 0, 0))) g.DrawRectangle(p, x1, y, w, rowH - 6);
                o += take;
                remain -= take;
            }
        }
        using (var bg = new SolidBrush(Color.FromArgb(244, 246, 249))) Fill(0, Total, bg, false);
        foreach (var b in Step.Blocks)
        {
            if (b.Free)
            {
                using var fb = new SolidBrush(Color.White);
                Fill(b.Offset, b.Size, fb, true);
            }
            else
            {
                using var ub = new SolidBrush(Theme.TaskColor(b.Id));
                Fill(b.Offset, b.Size, ub, true);
            }
        }
        foreach (var rs in RegionStarts.Skip(1))
        {
            var row = (int)(rs / perRow);
            var x = area.X + (float)((rs - row * perRow) / perRow * area.Width);
            using var p = new Pen(Theme.Bad, 3);
            g.DrawLine(p, x, area.Y + row * rowH, x, area.Y + row * rowH + rowH - 4);
            TextRenderer.DrawText(g, "← 領域の境目(別の RAM)", Theme.Small, new Point((int)x + 4, area.Y + row * rowH + rowH - 20), Theme.Bad);
        }
        var frag = Step.FreeBytes == 0 ? 0 : 1 - (double)Step.LargestFree / Step.FreeBytes;
        TextRenderer.DrawText(g,
            $"空き合計 {Step.FreeBytes:N0} B ・ 1 回で取れる最大 {Step.LargestFree:N0} B ・ 細切れ度 {frag:P0} ・ 使用中 {Step.UsedBlocks} 個 / 空き {Step.FreeBlocks} 個",
            Theme.Ui, new Point(10, area.Bottom + 8), Theme.Text);
    }
}

/// <summary>タスクごとのスタック使用(最大)と確保量の棒。</summary>
sealed class StackBarsView : Control
{
    public SimResult? Result { get; set; }

    public StackBarsView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Panel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        TextRenderer.DrawText(g, "スタックの最大使用量(切替で積む文脈 68B / FPU 使用時 204B を含む)", Theme.UiBold, new Point(8, 6), Theme.Text);
        if (Result is null) return;
        var y = 34;
        var max = Result.Tasks.Select(t => Math.Max(t.StackBytes, t.StackPeak)).DefaultIfEmpty(1).Max();
        var barX = 150;
        var barW = Width - barX - 150;
        for (var i = 0; i < Result.Tasks.Count; i++)
        {
            var t = Result.Tasks[i];
            TextRenderer.DrawText(g, t.Name, Theme.Ui, new Rectangle(8, y, barX - 12, 22), Theme.TaskColor(i), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            var wSize = (int)((double)t.StackBytes / max * barW);
            var wPeak = (int)((double)t.StackPeak / max * barW);
            using (var b = new SolidBrush(Color.FromArgb(238, 241, 245))) g.FillRectangle(b, barX, y + 3, wSize, 16);
            var over = t.StackPeak > t.StackBytes;
            var ratio = t.StackBytes == 0 ? 0 : (double)t.StackPeak / t.StackBytes;
            var col = over ? Theme.Bad : ratio > 0.8 ? Theme.Warn : Theme.Good;
            using (var b = new SolidBrush(col)) g.FillRectangle(b, barX, y + 6, wPeak, 10);
            using (var p = new Pen(Theme.Text)) g.DrawLine(p, barX + wSize, y, barX + wSize, y + 22);
            TextRenderer.DrawText(g, $"{t.StackPeak} / {t.StackBytes} B" + (over ? "  あふれ!" : ""), Theme.Small, new Point(barX + Math.Max(wSize, wPeak) + 6, y + 3), over ? Theme.Bad : Theme.Text);
            y += 26;
        }
        TextRenderer.DrawText(g, "緑=余裕あり / 橙=8 割超 / 赤=確保を超えた。縦線が確保量。FreeRTOS では uxTaskGetStackHighWaterMark で実機の残量(水位)を測れる。",
            Theme.Small, new Point(8, y + 6), Theme.Muted);
    }
}
