using RtosSim.Core;

namespace RtosSim.App;

/// <summary>色と字体。コード・数値は「\」が円記号にならない Cascadia Mono(無ければ Consolas)。</summary>
static class Theme
{
    public static readonly Font Ui = new("Yu Gothic UI", 9.5f);
    public static readonly Font UiBold = new("Yu Gothic UI", 9.5f, FontStyle.Bold);
    public static readonly Font Title = new("Yu Gothic UI", 13f, FontStyle.Bold);
    public static readonly Font Small = new("Yu Gothic UI", 8.5f);
    public static readonly Font Mono = MakeMono(9.5f);
    public static readonly Font MonoSmall = MakeMono(8.5f);

    static Font MakeMono(float size)
    {
        using var test = new Font("Cascadia Mono", size);
        return test.Name == "Cascadia Mono" ? new Font("Cascadia Mono", size) : new Font("Consolas", size);
    }

    public static readonly Color Back = Color.FromArgb(250, 251, 253);
    public static readonly Color Panel = Color.White;
    public static readonly Color GridLine = Color.FromArgb(226, 230, 236);
    public static readonly Color Text = Color.FromArgb(33, 37, 41);
    public static readonly Color Muted = Color.FromArgb(108, 117, 125);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color Good = Color.FromArgb(22, 163, 74);
    public static readonly Color Bad = Color.FromArgb(220, 38, 38);
    public static readonly Color Warn = Color.FromArgb(234, 138, 0);

    public static readonly Color Isr = Color.FromArgb(239, 68, 68);
    public static readonly Color Tick = Color.FromArgb(120, 130, 145);
    public static readonly Color Switch = Color.FromArgb(147, 51, 234);
    public static readonly Color Idle = Color.FromArgb(214, 220, 228);
    public static readonly Color Boot = Color.FromArgb(59, 130, 246);
    public static readonly Color Halt = Color.FromArgb(30, 30, 30);

    static readonly Color[] TaskColors =
    {
        Color.FromArgb(37, 99, 235), Color.FromArgb(16, 185, 129), Color.FromArgb(245, 158, 11),
        Color.FromArgb(14, 165, 233), Color.FromArgb(132, 204, 22), Color.FromArgb(236, 72, 153),
        Color.FromArgb(20, 184, 166), Color.FromArgb(168, 85, 247), Color.FromArgb(234, 88, 12),
        Color.FromArgb(100, 116, 139),
    };

    public static Color TaskColor(int index) => TaskColors[index % TaskColors.Length];

    public static Color SegColor(SegKind kind, int lane) => kind switch
    {
        SegKind.Task => TaskColor(lane),
        SegKind.Isr => Isr,
        SegKind.Tick => Tick,
        SegKind.Switch => Switch,
        SegKind.Idle => Idle,
        SegKind.Boot => Boot,
        _ => Halt,
    };

    public static string MutexJa(MutexProtocol p) => p switch
    {
        MutexProtocol.None => "なし(優先度継承しない)",
        MutexProtocol.InheritanceSimple => "継承(FreeRTOS 流・簡略版)",
        MutexProtocol.Inheritance => "継承(完全版・Zephyr 流)",
        _ => "優先度上限(即時天井)",
    };

    public static string PolicyJa(SchedPolicy p) => p switch
    {
        SchedPolicy.FixedPriority => "固定優先度(横取りあり)",
        SchedPolicy.Cooperative => "協調型(横取りなし)",
        _ => "EDF(締切が近い順)",
    };

    public static string StackJa(int m) => m switch
    {
        0 => "0: 検査しない",
        1 => "1: 切替時に SP を見る",
        _ => "2: 末尾の 0xA5 模様を見る",
    };

    public static string FormatTime(double ns)
    {
        var a = Math.Abs(ns);
        if (a >= 1_000_000) return $"{ns / 1_000_000:0.###}ms";
        if (a >= 1000) return $"{ns / 1000:0.#}µs";
        return $"{ns:0}ns";
    }

    public static Label Caption(string text, Font? font = null, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = font ?? Ui, ForeColor = color ?? Text, Margin = new Padding(3, 6, 3, 3),
    };

    /// <summary>分割パネル。最初に十分な大きさになった時点で仕切り位置を合わせる(作成直後は幅 0 のため)。</summary>
    public static SplitContainer Split(int distance, Orientation o = Orientation.Vertical, bool fixedFirst = false)
    {
        var s = new SplitContainer { Dock = DockStyle.Fill, Orientation = o, BackColor = GridLine };
        if (fixedFirst) s.FixedPanel = FixedPanel.Panel1;
        var done = false;
        s.SizeChanged += (_, _) =>
        {
            if (done) return;
            var size = o == Orientation.Vertical ? s.Width : s.Height;
            if (size <= distance + 60) return;
            s.SplitterDistance = distance;
            done = true;
        };
        return s;
    }

    public static DataGridView Grid(bool readOnly = true)
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = readOnly,
            AllowUserToAddRows = !readOnly,
            AllowUserToDeleteRows = !readOnly,
            RowHeadersVisible = !readOnly,
            RowHeadersWidth = 28,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            BackgroundColor = Panel,
            BorderStyle = BorderStyle.None,
            Font = Ui,
            SelectionMode = readOnly ? DataGridViewSelectionMode.FullRowSelect : DataGridViewSelectionMode.CellSelect,
            EnableHeadersVisualStyles = false,
            GridColor = GridLine,
        };
        g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 244, 248);
        g.ColumnHeadersDefaultCellStyle.Font = UiBold;
        g.ColumnHeadersHeight = 30;
        g.RowTemplate.Height = 24;
        return g;
    }
}
