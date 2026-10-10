namespace RtosSim.Core;

public sealed record MemSection(string Region, string Name, uint Start, int Bytes, string Note, bool Assumed);

public sealed record BootStep(string Name, string Detail, double Cycles, double Mhz, bool Assumed)
{
    public double Us => Mhz > 0 ? Cycles / Mhz : 0;
}

public sealed class BuildPlan
{
    public DeviceProfile Device { get; init; } = DeviceCatalog.All[0];
    public List<MemSection> Flash { get; } = new();
    public List<MemSection> Ram { get; } = new();
    public List<BootStep> Boot { get; } = new();
    public int FlashUsed => Flash.Sum(s => s.Bytes);
    public int RamUsed => Ram.Sum(s => s.Bytes);
    public int HeapBytes { get; set; }
    public List<string> Warnings { get; } = new();
    public string LinkerScript { get; set; } = "";
    public double BootUs => Boot.Sum(b => b.Us);
}

/// <summary>
/// 起動の流れとメモリ配置の試算。起動順は ST の CMSIS スタートアップ(startup_stm32f405xx.s)の現行版
/// (SP 設定 → SystemInit → .data 複写 → .bss ゼロ埋め → __libc_init_array → main)に合わせた。
/// 各部の大きさ・サイクル数は「仮定」で、実際はビルドしてマップファイルで確かめる。
/// </summary>
public static class BootPlanner
{
    /// <summary>リセット直後(クロック設定前)に動いている内蔵発振のクロック MHz(仮定を含む)。</summary>
    public static double ResetClockMhz(DeviceProfile d) => d.Id switch
    {
        "stm32h743" => 64,   // HSI 64MHz
        "stm32f722" => 16,   // HSI 16MHz
        "stm32f405" => 16,   // HSI 16MHz
        "rp2040" => 6.5,     // リングオシレーター(ばらつき大、仮定)
        "rp2350" => 11,      // リングオシレーター(仮定)
        _ => d.Mhz,
    };

    public static BuildPlan Plan(Scenario sc, bool withBootloader)
    {
        var d = DeviceCatalog.Get(sc.DeviceId);
        var plan = new BuildPlan { Device = d };
        var os = sc.Os;
        var taskCount = sc.Tasks.Count + 1 + 1; // アイドル + タイマーサービス
        var usesPrintf = sc.Tasks.Any(t => t.Name.Contains("log", StringComparison.OrdinalIgnoreCase) || t.Name.Contains("telemetry", StringComparison.OrdinalIgnoreCase));
        var usesFpu = sc.Tasks.Any(t => t.UsesFpu);

        // ---- Flash
        uint fa = d.FlashBase;
        var blOffset = withBootloader ? 64 * 1024 : 0;
        if (withBootloader)
        {
            plan.Flash.Add(new MemSection("Flash", "ブートローダー(MCUboot)", fa, 48 * 1024, "署名検証・スロット切替。後ろに予備を空ける", true));
            plan.Flash.Add(new MemSection("Flash", "(ブートローダー予備)", fa + 48 * 1024, 16 * 1024, "", true));
            fa += (uint)blOffset;
            plan.Flash.Add(new MemSection("Flash", "イメージヘッダー", fa, 0x200, "MCUboot の目印 0x96f3b83d・版数など", false));
            fa += 0x200;
        }
        var irqs = d.Id.StartsWith("stm32h7") ? 150 : d.Id.StartsWith("stm32") ? 98 : 48;
        var vec = Align((16 + irqs) * 4, 0x200);
        var sections = new List<(string Name, int Bytes, string Note, bool Assumed)>
        {
            (".isr_vector", vec, $"先頭が初期 SP、次が Reset_Handler。例外 16 + 割り込み 約{irqs} 本 × 4 バイト", false),
            (".text カーネル", 9 * 1024 + (os.Mutex != MutexProtocol.None ? 1024 : 0) + (os.TicklessIdle ? 1024 : 0), "スケジューラ・キュー・タイマー(機能の有無で増減)", true),
            (".text ドライバー/HAL", 24 * 1024, "クロック・GPIO・SPI・UART・DMA など", true),
            (".text アプリ", sc.Tasks.Count * 3 * 1024, "タスク 1 個あたり 3KB と仮定", true),
            (".text ライブラリ", (usesPrintf ? 10 * 1024 : 2 * 1024) + (usesFpu ? 4 * 1024 : 0), usesPrintf ? "printf 系の整形が大きい" : "最小限の libc", true),
            (".rodata", 6 * 1024, "定数表・文字列", true),
            (".data の初期値", 1024, "起動時に RAM の .data へ複写する元", true),
        };
        foreach (var (name, bytes, note, assumed) in sections)
        {
            plan.Flash.Add(new MemSection("Flash", name, fa, bytes, note, assumed));
            fa += (uint)bytes;
        }

        // ---- RAM
        var ra = d.RamBase;
        var heap = 0;
        foreach (var t in sc.Tasks) heap += 100 + t.StackBytes; // TCB を 100B と仮定
        heap += 100 + 512;  // アイドル
        heap += 100 + 1024; // タイマーサービス
        foreach (var o in sc.Objects) heap += 80 + (o.Kind == SyncKind.Queue ? o.Capacity * 16 : 0);
        heap = Align((int)(heap * 1.25), 1024);
        plan.HeapBytes = heap;
        var ram = new List<(string, int, string, bool)>
        {
            (".data", 1024, "初期値つき変数(Flash から複写)", true),
            (".bss", 6 * 1024, "初期値なし変数(ゼロ埋め)。カーネルの管理表・バッファー", true),
            ("ヒープ(configTOTAL_HEAP_SIZE)", heap, $"TCB とスタック {taskCount} 個分・キューなど + 25% の余裕", false),
            ("メインスタック(MSP)", 2048, "main と割り込みハンドラーが使う。タスクのスタックは各自ヒープ内", true),
        };
        foreach (var (name, bytes, note, assumed) in ram)
        {
            plan.Ram.Add(new MemSection("RAM", name, ra, bytes, note, assumed));
            ra += (uint)bytes;
        }

        var flashKb = d.FlashKb > 0 ? d.FlashKb : 2048;
        if (plan.FlashUsed > flashKb * 1024) plan.Warnings.Add($"Flash 使用見込み {plan.FlashUsed / 1024}KB が容量 {flashKb}KB を超えます。");
        if (plan.RamUsed > d.RamKb * 1024) plan.Warnings.Add($"RAM 使用見込み {plan.RamUsed / 1024}KB が容量 {d.RamKb}KB を超えます。");
        if (d.FlashKb == 0) plan.Warnings.Add("このマイコンは Flash を外付けする(XIP)。容量は載せる Flash で決まる(ここでは 2MB と仮定)。電源投入後はまず内蔵 ROM のブートコードが動き、Flash の先頭にある第 2 段のブートコードで XIP を設定してからアプリへ移る(この図は Cortex-M 一般の流れで描いている)。");
        if (d.Id == "stm32f405") plan.Warnings.Add("F405 の 192KB のうち 64KB は CCM(0x10000000)で DMA から使えない。DMA を使うバッファーは SRAM1/2 に置く。");
        if (d.Id == "stm32h743") plan.Warnings.Add("H743 は DTCM(0x20000000)・AXI SRAM(0x24000000)・SRAM1〜4 に分かれる。ここでは AXI SRAM に置いた。DMA は DTCM に届かない。");

        plan.LinkerScript = Linker(d, plan, blOffset, flashKb);

        // ---- 起動の流れ
        var rc = ResetClockMhz(d);
        var imageBytes = plan.Flash.Where(s => !s.Name.Contains("ブートローダー")).Sum(s => s.Bytes);
        plan.Boot.Add(new BootStep("電源投入 → リセット解除", "電源電圧と内蔵発振が安定するまで待つ(パワーオンリセット)。", 1000 * rc, rc, true));
        if (withBootloader)
        {
            plan.Boot.Add(new BootStep("ブートローダー: ハッシュ計算", $"アプリ {imageBytes / 1024}KB 全体の SHA-256 を計算(ソフト実装 25 サイクル/バイトと仮定、ブートローダーは高速クロックに設定済みとする)。", imageBytes * 25.0, d.Mhz, true));
            plan.Boot.Add(new BootStep("ブートローダー: 署名検証", "ECDSA P-256 の署名を公開鍵で検証(ソフト実装 400 万サイクルと仮定)。失敗なら起動しない/前の版に戻す。", 4_000_000, d.Mhz, true));
            plan.Boot.Add(new BootStep("アプリへ移る", "VTOR をアプリのベクター表へ向け、MSP を読み込んで Reset_Handler へ飛ぶ。", 200, d.Mhz, true));
        }
        plan.Boot.Add(new BootStep("ベクター表を読む", "0 番地の初期 SP を MSP へ、4 番地の Reset_Handler へ(CPU が自動で行う)。", 4, rc, false));
        plan.Boot.Add(new BootStep("SystemInit", "FPU の有効化(CPACR)・ベクター表の位置など最小限。ST の現行スタートアップでは .data 複写より前に呼ぶ。", 300, rc, true));
        plan.Boot.Add(new BootStep(".data を複写", $"Flash の初期値 1KB を RAM へ 1 語ずつ(1 語 4 サイクル+Flash の待ちと仮定)。まだ遅い内蔵クロック {rc}MHz のまま。", 256 * 6, rc, true));
        plan.Boot.Add(new BootStep(".bss をゼロ埋め", "6KB を 0 で埋める(1 語 3 サイクルと仮定)。", 1536 * 3, rc, true));
        plan.Boot.Add(new BootStep("__libc_init_array → main", "C++ の静的コンストラクターなど。", 500, rc, true));
        plan.Boot.Add(new BootStep("クロック設定(PLL)", $"外部発振を起動し PLL をロックさせ、Flash の待ちサイクルを設定してから {d.Mhz:0}MHz へ切替(待ち時間 0.5ms と仮定)。", 0.5 * 1000 * rc, rc, true));
        plan.Boot.Add(new BootStep("周辺の初期化", "GPIO・SPI・UART・DMA・タイマーを設定。", 20000, d.Mhz, true));
        if (sc.Plant == PlantKind.DroneRoll)
            plan.Boot.Add(new BootStep("IMU の起動待ちと確認", "センサーの電源投入後の安定待ち(数十 ms 程度と仮定して 50ms)と WHO_AM_I の読み出し。", 50 * 1000 * d.Mhz, d.Mhz, true));
        if (sc.Plant == PlantKind.CarLateral)
            plan.Boot.Add(new BootStep("サーボを中立へ", "PWM 50Hz・1500µs を出して舵を真っすぐにする(安全のため最初に)。", 1000, d.Mhz, true));
        var stackWords = (sc.Tasks.Sum(t => t.StackBytes) + 512 + 1024) / 4;
        plan.Boot.Add(new BootStep($"タスク {taskCount} 個とキュー等を作成", $"xTaskCreate ごとにヒープから TCB とスタックを確保し、スタック検査用に 0xA5 で塗りつぶす(合計 {stackWords} 語)。初期の文脈(xPSR=0x01000000・PC=タスク関数・LR=戻り先なし)を積んでおく。", taskCount * 2000 + stackWords * 2, d.Mhz, true));
        plan.Boot.Add(new BootStep("スケジューラ開始", $"SysTick を {(os.TickRateHz > 0 ? os.TickRateHz + "Hz" : "使わない設定")} に、PendSV と SysTick を最低優先度に設定し、SVC で最初のタスク(最高優先度)の文脈を戻して開始。", 2000, d.Mhz, true));
        return plan;
    }

    static int Align(int v, int a) => (v + a - 1) / a * a;

    static string Linker(DeviceProfile d, BuildPlan p, int blOffset, int flashKb)
    {
        var flashOrigin = d.FlashBase + (uint)blOffset + (uint)(blOffset > 0 ? 0x200 : 0);
        return $@"/* {d.Name} 用の最小リンカースクリプト(試算から生成した叩き台) */
MEMORY
{{
  FLASH (rx)  : ORIGIN = 0x{flashOrigin:X8}, LENGTH = 0x{flashKb * 1024 - (int)(flashOrigin - d.FlashBase):X}
  RAM   (rwx) : ORIGIN = 0x{d.RamBase:X8}, LENGTH = {d.RamKb}K
}}

_estack = ORIGIN(RAM) + LENGTH(RAM);   /* 初期 SP(ベクター表の先頭に入る) */
_Min_Stack_Size = 0x800;              /* MSP: main と割り込み用 */

SECTIONS
{{
  .isr_vector : {{ KEEP(*(.isr_vector)) }} > FLASH
  .text       : {{ *(.text*) *(.rodata*) }} > FLASH
  _sidata = LOADADDR(.data);          /* .data の初期値が Flash 上にある位置 */
  .data       : {{ _sdata = .; *(.data*) _edata = .; }} > RAM AT> FLASH
  .bss        : {{ _sbss = .; *(.bss*) *(COMMON) _ebss = .; }} > RAM
  /* configTOTAL_HEAP_SIZE = {p.HeapBytes} (ucHeap[] は .bss に入る) */
}}";
    }
}
