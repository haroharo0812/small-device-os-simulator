using RtosSim.Core;

namespace RtosSim.App.Views;

/// <summary>レジスタと 2 つのタスクのスタック(メモリ 1 語ずつ)を並べて描く。変わった所は橙。</summary>
sealed class CpuView : Control
{
    public SwitchStep? Step { get; set; }

    public CpuView()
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
        var s = Step.State;
        var ch = Step.Changed;

        // ---- レジスタ
        var x = 8; var y = 8;
        TextRenderer.DrawText(g, "CPU のレジスタ", Theme.UiBold, new Point(x, y), Theme.Text);
        y += 24;
        void Reg(string name, string value, string key)
        {
            var hot = ch.Contains(key);
            if (hot) using (var b = new SolidBrush(Color.FromArgb(255, 237, 213))) g.FillRectangle(b, x, y, 230, 18);
            TextRenderer.DrawText(g, name, Theme.MonoSmall, new Point(x + 2, y + 1), Theme.Muted);
            TextRenderer.DrawText(g, value, Theme.MonoSmall, new Point(x + 70, y + 1), hot ? Theme.Warn : Theme.Text);
            y += 19;
        }
        for (var i = 0; i <= 12; i++) Reg(i == 12 ? "R12" : $"R{i}", $"0x{s.R[i]:X8}", $"R{i}");
        Reg("SP", $"0x{s.Sp:X8} ({(s.Handler ? "MSP" : "PSP")})", "SP");
        Reg("PSP", $"0x{s.Psp:X8}", "PSP");
        Reg("MSP", $"0x{s.Msp:X8}", "MSP");
        Reg("LR", $"0x{s.Lr:X8}" + (s.Lr >= 0xFFFFFFE0 ? " EXC_RET" : ""), "LR");
        Reg("PC", $"0x{s.Pc:X8}", "PC");
        Reg("xPSR", $"0x{s.Xpsr:X8}", "XPSR");
        y += 6;
        Reg("モード", s.Handler ? $"ハンドラー (例外 {s.Ipsr})" : "スレッド", "MODE");
        Reg("BASEPRI", $"0x{s.Basepri:X2}", "BASEPRI");
        Reg("PendSV", s.PendSvPending ? "保留中" : "-", "PENDSV");
        Reg("実行中", $"タスク {s.Current}", "CUR");
        Reg("LSPACT", s.Lspact ? "1 (FPU 退避待ち)" : "0", "LSPACT");
        Reg("サイクル計", $"{s.Cycles}", "");

        // ---- スタック 2 本
        var colW = Math.Max(250, (Width - 260) / 2 - 10);
        DrawStack(g, 250, "タスク A のスタック", ContextSwitchDemo.StackTopA, s.Memory.Values.Where(w => w.Address < ContextSwitchDemo.StackTopA).ToList(),
            s.Psp, !s.Handler && s.Current == "A" || s.Handler, s.TcbATop, ch, colW);
        DrawStack(g, 250 + colW + 12, "タスク B のスタック", ContextSwitchDemo.StackTopB, s.Memory.Values.Where(w => w.Address >= ContextSwitchDemo.StackTopA).ToList(),
            s.Psp, s.Current == "B", s.TcbBTop, ch, colW);
    }

    void DrawStack(Graphics g, int x, string title, uint top, List<MemWord> words, uint psp, bool pspHere, uint tcbTop, HashSet<string> ch, int w)
    {
        TextRenderer.DrawText(g, title, Theme.UiBold, new Point(x, 8), Theme.Text);
        TextRenderer.DrawText(g, "↑ 番地が大きい(スタックの底側)", Theme.Small, new Point(x, 28), Theme.Muted);
        var list = words.OrderByDescending(m => m.Address).ToList();
        var avail = Height - 80;
        var rowH = list.Count == 0 ? 18 : Math.Clamp(avail / list.Count, 10, 18);
        var y = 48;
        var font = rowH < 14 ? new Font(Theme.MonoSmall.FontFamily, 7f) : Theme.MonoSmall;
        foreach (var m in list)
        {
            var hot = ch.Contains($"M{m.Address:X8}");
            var bg = hot ? Color.FromArgb(255, 237, 213) : m.Label.Contains("CPU") ? Color.FromArgb(254, 242, 242) : m.Label.Contains("場所だけ") ? Color.FromArgb(245, 245, 245) : Color.FromArgb(239, 246, 255);
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, x, y, w, rowH - 1);
            TextRenderer.DrawText(g, $"{m.Address:X8}", font, new Point(x + 2, y), Theme.Muted);
            TextRenderer.DrawText(g, $"{m.Value:X8}", font, new Point(x + 70, y), hot ? Theme.Warn : Theme.Text);
            TextRenderer.DrawText(g, m.Label, rowH < 14 ? new Font(Theme.Small.FontFamily, 7f) : Theme.Small, new Point(x + 140, y - 1), Theme.Muted);
            if (pspHere && m.Address == psp)
                TextRenderer.DrawText(g, "◀ PSP", Theme.UiBold, new Point(x + w - 52, y - 2), Theme.Accent);
            if (tcbTop != 0 && m.Address == tcbTop)
                TextRenderer.DrawText(g, "◀ TCB に保存", Theme.UiBold, new Point(x + w - 110, y - 2), Theme.Good);
            y += rowH;
        }
        if (list.Count == 0) TextRenderer.DrawText(g, "(まだ何も積んでいない)", Theme.Small, new Point(x, y), Theme.Muted);
        TextRenderer.DrawText(g, "↓ 番地が小さい(スタックはこちらへ伸びる)", Theme.Small, new Point(x, y + 4), Theme.Muted);
        if (font != Theme.MonoSmall) font.Dispose();
    }
}

/// <summary>起動の流れ(横棒)とメモリ配置(2 本の帯)。</summary>
sealed class BootView : Control
{
    public BuildPlan? Plan { get; set; }

    public BootView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Panel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (Plan is null) return;
        var total = Plan.BootUs;
        TextRenderer.DrawText(g, $"起動の流れ(合計 約 {total / 1000:0.0} ms・横棒は時間の割合。* は仮定の値)", Theme.UiBold, new Point(8, 6), Theme.Text);
        var y = 30;
        var barX = 270;
        var barW = Math.Max(100, Width - barX - 140);
        var max = Plan.Boot.Max(b => b.Us);
        foreach (var b in Plan.Boot)
        {
            TextRenderer.DrawText(g, (b.Assumed ? "* " : "  ") + b.Name, Theme.Small, new Rectangle(8, y, barX - 12, 18), Theme.Text, TextFormatFlags.EndEllipsis);
            var w = Math.Max(2, (int)(b.Us / max * barW));
            using (var br = new SolidBrush(b.Name.Contains("ブートローダー") ? Theme.Switch : b.Mhz < Plan.Device.Mhz ? Theme.Warn : Theme.Boot)) g.FillRectangle(br, barX, y + 3, w, 12);
            TextRenderer.DrawText(g, b.Us >= 1000 ? $"{b.Us / 1000:0.00} ms" : $"{b.Us:0.0} µs", Theme.Small, new Point(barX + w + 6, y), Theme.Muted);
            TextRenderer.DrawText(g, $"@{b.Mhz:0.#}MHz", Theme.Small, new Point(Width - 70, y), Theme.Muted);
            y += 20;
        }
        TextRenderer.DrawText(g, "橙=リセット直後の内蔵発振(遅い)で動く区間、紫=ブートローダー、青=設定後のクロック", Theme.Small, new Point(8, y + 2), Theme.Muted);
        y += 30;

        // メモリ配置
        DrawMap(g, 8, y, (Width - 24) / 2, Height - y - 8, "Flash", Plan.Flash, Plan.Device.FlashKb > 0 ? Plan.Device.FlashKb * 1024 : 2048 * 1024);
        DrawMap(g, 16 + (Width - 24) / 2, y, (Width - 24) / 2, Height - y - 8, "RAM", Plan.Ram, Plan.Device.RamKb * 1024);
    }

    static void DrawMap(Graphics g, int x, int y, int w, int h, string title, List<MemSection> secs, int capacity)
    {
        var used = secs.Sum(s => s.Bytes);
        TextRenderer.DrawText(g, $"{title}: {used / 1024.0:0.#} KB / {capacity / 1024} KB 使用見込み({(double)used / capacity:P1})", Theme.UiBold, new Point(x, y), Theme.Text);
        var top = y + 24;
        var rowH = Math.Clamp((h - 30) / Math.Max(1, secs.Count), 18, 30);
        var colors = new[] { Theme.Accent, Theme.Good, Theme.Warn, Theme.Switch, Theme.Isr, Color.FromArgb(14, 165, 233), Color.FromArgb(100, 116, 139), Color.FromArgb(236, 72, 153), Color.FromArgb(132, 204, 22), Color.FromArgb(20, 184, 166) };
        for (var i = 0; i < secs.Count; i++)
        {
            var s = secs[i];
            var ry = top + i * rowH;
            using (var b = new SolidBrush(colors[i % colors.Length])) g.FillRectangle(b, x, ry + 2, 10, rowH - 4);
            TextRenderer.DrawText(g, $"0x{s.Start:X8}", Theme.MonoSmall, new Point(x + 14, ry + 2), Theme.Muted);
            TextRenderer.DrawText(g, (s.Assumed ? "* " : "") + s.Name, Theme.Small, new Rectangle(x + 100, ry + 1, w - 190, rowH), Theme.Text, TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, s.Bytes >= 1024 ? $"{s.Bytes / 1024.0:0.#} KB" : $"{s.Bytes} B", Theme.Small, new Point(x + w - 80, ry + 1), Theme.Text);
        }
    }
}
