namespace RtosSim.Core;

public sealed record OsEntry(string Name, string Version, string Date, string Style, string UsedBy, string Note, string Url);

public sealed record SourceEntry(string Topic, string Fact, string Url);

public sealed record Chapter(string Title, string[] Paragraphs);

/// <summary>2026-10-11 に一次情報(公式文書・ソース・リリース API)で確かめた事実と、このシミュレーターの前提。</summary>
public static class Knowledge
{
    public const string AsOf = "2026-10-11";

    public static readonly IReadOnlyList<OsEntry> Oses = new[]
    {
        new OsEntry("FreeRTOS Kernel", "V11.3.1", "2026-08-21", "固定優先度・横取りあり/協調を選べる・ティック方式",
            "汎用(ESP-IDF・各社 SDK)", "ミューテックスの優先度継承は簡略版(全部返すまで戻さない)。ヒープは heap_1〜5 から選ぶ。スタックの単位は語。",
            "https://github.com/FreeRTOS/FreeRTOS-Kernel/releases"),
        new OsEntry("Zephyr", "v4.4.2(LTS は 3.7.2)", "2026-08-07", "優先度 0 以上=横取りあり、負=協調。EDF(CONFIG_SCHED_DEADLINE)・Meta-IRQ",
            "小型センサー・BLE 機器・産業機器", "ミューテックスは解放のたびに優先度を計算し直す。Kconfig(prj.conf)で機能、devicetree でハードを記述。MCUboot が標準のブートローダー。",
            "https://docs.zephyrproject.org/latest/releases/index.html"),
        new OsEntry("Apache NuttX", "13.1.0", "2026-10-04", "POSIX 準拠。SCHED_FIFO(既定)/SCHED_RR/スポラディック",
            "PX4 の飛行制御ボード", "優先度継承は CONFIG_PRIORITY_INHERITANCE。通知用セマフォは継承なし(SEM_PRIO_NONE)にする。",
            "https://nuttx.apache.org/download/"),
        new OsEntry("ChibiOS/RT", "21.11.5(RT 7.0.6)", "2025-09-13", "固定優先度・横取りあり。静的確保が中心",
            "ArduPilot の STM32 ボード(ArduPilot 版のフォーク)", "ArduPilot の HAL は監視 183・タイマー/SPI 181・メイン 180・受信 177・I2C 176・UART 60・IO 58 などの優先度でスレッドを分ける。",
            "https://www.chibios.org/dokuwiki/doku.php"),
        new OsEntry("Eclipse ThreadX", "v6.5.2.202603_rel", "2026-10-02", "固定優先度・横取りしきい値(preemption threshold)",
            "家電・産業機器", "旧 Azure RTOS。", "https://github.com/eclipse-threadx/threadx/releases"),
        new OsEntry("RIOT", "2026.07", "2026-08-21", "ティックレス・固定優先度", "IoT(省電力無線)", "", "https://github.com/RIOT-OS/RIOT/releases"),
        new OsEntry("Embassy(Rust)", "embassy-executor 0.10.0", "2026-03-20", "async/await による協調型の実行器", "Rust の組込み", "単一の版数はなくクレートの集まり。", "https://crates.io/crates/embassy-executor"),
        new OsEntry("Linux + PREEMPT_RT", "6.12 で本流に統合", "2024-11-17", "汎用 OS をリアルタイム寄りに", "コンパニオンコンピューター(画像処理・自律走行)", "マイコンではなくアプリケーションプロセッサー向け。", "https://kernelnewbies.org/Linux_6.12"),
    };

    public static readonly IReadOnlyList<OsEntry> Autopilots = new[]
    {
        new OsEntry("PX4 Autopilot", "v1.17.0", "2026-05-13", "NuttX の上で work queue + uORB(出版/購読)", "ドローン・VTOL・ローバー",
            "rate 制御は wq:rate_ctrl で角速度メッセージの到着ごとに起動。IMU_GYRO_RATEMAX 既定 400Hz(センサー自体は例えば 8kHz で読む)。", "https://github.com/PX4/PX4-Autopilot/releases"),
        new OsEntry("ArduPilot Copter / Rover", "4.7.1", "2026-09-02", "ChibiOS の上で表駆動のスケジューラ", "マルチコプター / ローバー・ボート",
            "SCHED_LOOP_RATE 既定 Copter 400Hz・その他(Rover 等)50Hz。メインループは新しい IMU データを待って回る(メトロノーム)。", "https://ardupilot.org/dev/docs/learning-ardupilot-threading.html"),
        new OsEntry("Betaflight", "2026.6.2", "2026-09-16", "RTOS なし。main の無限ループで独自スケジューラ", "レース用ドローン",
            "ジャイロ・フィルター・PID は TASK_PRIORITY_REALTIME でスケジューラの外で毎回実行。F405 は 8k/4k が一般的(公式ガイド)。", "https://github.com/betaflight/betaflight/releases"),
        new OsEntry("INAV", "9.1.0", "2026-07-09", "RTOS なし。独自スケジューラ", "固定翼・ナビゲーション重視", "", "https://github.com/iNavFlight/inav/releases"),
    };

    public static readonly IReadOnlyList<SourceEntry> Sources = new[]
    {
        new SourceEntry("FreeRTOS ヒープ", "heap_1 解放不可・heap_2 最適適合で結合なし・heap_4 最初適合で結合・heap_5 は複数領域(最初の確保前に vPortDefineHeapRegions)", "https://github.com/FreeRTOS/FreeRTOS-Kernel/tree/V11.3.1/portable/MemMang"),
        new SourceEntry("FreeRTOS 優先度継承", "簡略版: 持っている全ミューテックスを返すまで最高の継承優先度のまま(tasks.c の uxMutexesHeld == 0 の判定)", "https://raw.githubusercontent.com/FreeRTOS/FreeRTOS-Kernel/V11.3.1/tasks.c"),
        new SourceEntry("FreeRTOS スタック検査", "方式1=切替時の SP、方式2=末尾 16 バイトの塗りつぶし(0xA5)を確認、方式3=割り込み用スタック(一部の移植のみ)", "https://raw.githubusercontent.com/FreeRTOS/FreeRTOS-Kernel/V11.3.1/include/stack_macros.h"),
        new SourceEntry("FreeRTOS 割り込み", "FromISR で終わる API だけを、configMAX_SYSCALL_INTERRUPT_PRIORITY 以下の緊急度の割り込みから呼べる", "https://github.com/FreeRTOS/FreeRTOS-Website-Content"),
        new SourceEntry("FreeRTOS タイムスライス", "configUSE_TIME_SLICING の既定は 1(同じ優先度をティックごとに交代)", "https://raw.githubusercontent.com/FreeRTOS/FreeRTOS-Kernel/V11.3.1/include/FreeRTOS.h"),
        new SourceEntry("Zephyr スレッド", "協調スレッドは負の優先度、横取りありは 0 以上。既定 16 段 / 15 段", "https://docs.zephyrproject.org/latest/kernel/services/threads/index.html"),
        new SourceEntry("Zephyr スケジューリング", "CONFIG_SCHED_DEADLINE で同優先度の中を締切順。CONFIG_TIMESLICE_SIZE 既定 20ms", "https://docs.zephyrproject.org/latest/kernel/services/scheduling/index.html"),
        new SourceEntry("Zephyr ミューテックス", "解放のたびに残りの待ちから優先度を計算し直す(連鎖も追う)", "https://docs.zephyrproject.org/latest/kernel/services/synchronization/mutexes.html"),
        new SourceEntry("NuttX", "SCHED_FIFO 既定・SCHED_RR・スポラディック。CONFIG_PRIORITY_INHERITANCE", "https://nuttx.apache.org/docs/latest/reference/user/02_task_scheduling.html"),
        new SourceEntry("PX4 構成", "uORB の出版/購読と work queue(wq:rate_ctrl ほか)", "https://docs.px4.io/main/en/concept/architecture.html"),
        new SourceEntry("PX4 ループ周期", "IMU_GYRO_RATEMAX 既定 400Hz = レート制御と出力のループ周期", "https://raw.githubusercontent.com/PX4/PX4-Autopilot/v1.17.0/src/modules/sensors/vehicle_angular_velocity/imu_gyro_parameters.c"),
        new SourceEntry("ArduPilot ループ周期", "SCHED_LOOP_RATE 既定 Copter 400Hz・その他 50Hz", "https://raw.githubusercontent.com/ArduPilot/ardupilot/Copter-4.7.1/libraries/AP_Scheduler/AP_Scheduler.cpp"),
        new SourceEntry("ArduPilot スレッド優先度", "ChibiOS HAL のスレッド優先度の一覧", "https://raw.githubusercontent.com/ArduPilot/ardupilot/Copter-4.7.1/libraries/AP_HAL_ChibiOS/Scheduler.h"),
        new SourceEntry("Betaflight", "main の while(true){ scheduler(); }、ジャイロ/PID は REALTIME", "https://raw.githubusercontent.com/betaflight/betaflight/2026.6.2/src/main/scheduler/scheduler.h"),
        new SourceEntry("Mars Pathfinder", "低優先度の気象タスクが持つ select() 内のミューテックスで高優先度の bc_dist が待たされ、bc_sched が締切超過を検出してリセット。優先度継承を有効にして解決", "https://www.cs.unc.edu/~anderson/teach/comp790/papers/mars_pathfinder_long_version.html"),
        new SourceEntry("RM の上限", "U ≤ n(2^(1/n)−1)、n→∞ で ln2≈0.693(Liu & Layland 1973, JACM 20(1))", "https://student.cs.uwaterloo.ca/~cs452/F23/lectures/lec17.html"),
        new SourceEntry("応答時間解析", "R = C + Σ⌈R/Tj⌉Cj を収束まで(Joseph & Pandya 1986)、ブロッキング B を足す拡張", "https://www.cse.chalmers.se/edu/year/2015/course/EDA421/Documents/Slides/Slides_6.pdf"),
        new SourceEntry("Cortex-M 例外フレーム", "R0,R1,R2,R3,R12,LR,PC,xPSR の 8 語。FPU 使用時は S0〜S15・FPSCR・予約が加わる", "https://documentation-service.arm.com/static/5f2ac4ab60a93e65927bbdbf"),
        new SourceEntry("Cortex-M EXC_RETURN", "0xFFFFFFFD=スレッド・PSP、0xFFFFFFED=同 FPU 枠あり など 6 種", "https://documentation-service.arm.com/static/5f2ac4ab60a93e65927bbdbf"),
        new SourceEntry("Cortex-M4 割り込み遅延", "入口最大 12 サイクル・復帰 12・テイルチェイン 6(待ちなしメモリ)", "https://documentation-service.arm.com/static/5f19da2a20b7cf4bc524d99a"),
        new SourceEntry("遅延退避(Lazy stacking)", "FPU 枠は場所だけ確保し、ハンドラーが FPU を使った時に書く(LSPACT)。S16〜S31 は OS が保存", "https://documentation-service.arm.com/static/5f0352c0cafe527e86f5bc66"),
        new SourceEntry("STM32 スタートアップ", "SP 設定 → SystemInit → .data 複写 → .bss ゼロ → __libc_init_array → main", "https://raw.githubusercontent.com/STMicroelectronics/cmsis_device_f4/master/Source/Templates/gcc/startup_stm32f405xx.s"),
        new SourceEntry("STM32 の優先度ビット", "F4/F7/H7 は __NVIC_PRIO_BITS 4(16 段)", "https://raw.githubusercontent.com/STMicroelectronics/cmsis_device_h7/master/Include/stm32h743xx.h"),
        new SourceEntry("nRF52840 電流", "CPU 52µA/MHz(64MHz で約 3.3mA)、System ON アイドル 1.5µA、System OFF 0.4µA(3V)", "https://docs.nordicsemi.com/r/bundle/ps_nrf52840/page/keyfeatures_html5.html"),
        new SourceEntry("RP2040 / RP2350", "RP2040: M0+×2 133MHz・SRAM 264KB・優先度 2 ビット。RP2350: M33×2(または RISC-V)150MHz・520KB", "https://www.raspberrypi.com/documentation/microcontrollers/microcontroller-chips.html"),
        new SourceEntry("IWDG", "LSI(約 32kHz)で動く独立ウォッチドッグ。一度始めると止められない。約 125µs〜32.7s", "https://raw.githubusercontent.com/STMicroelectronics/stm32f4xx-hal-driver/master/Src/stm32f4xx_hal_iwdg.c"),
        new SourceEntry("MCUboot", "v2.4.0(2026-04-23)。主/副スロット・入替え方式・試し起動→確定/差し戻し・SHA-256 と署名検証", "https://docs.mcuboot.com/design.html"),
        new SourceEntry("SBUS", "100000bps・8E2・25 バイト・先頭 0x0F", "https://raw.githubusercontent.com/PX4/PX4-Autopilot/main/src/lib/rc/sbus.cpp"),
        new SourceEntry("CRSF", "TBS 仕様は 416666bps、Betaflight/ExpressLRS の実装は 420000bps(食い違いがある)", "https://raw.githubusercontent.com/tbs-fpv/tbs-crsf-spec/main/crsf.md"),
        new SourceEntry("DShot", "DShot150/300/600(kbit/s)、16 ビット=スロットル 11+テレメトリ要求 1+チェックサム 4", "https://betaflight.com/docs/wiki/guides/current/Dshot"),
        new SourceEntry("サーボ PWM", "1000〜2000µs(中立 1500)、SERVO_RATE 既定 50Hz", "https://ardupilot.org/copter/docs/parameters.html"),
    };

    public static readonly IReadOnlyList<Chapter> Chapters = new[]
    {
        new Chapter("このシミュレーターの位置づけ(仮案)", new[]
        {
            "ドローン・ラジコンカー・小型センサー端末のような「小さな機械の OS」を開発するときに、設計の段階で確かめたいこと——締切に間に合うか、割り込みと優先度の決め方、ミューテックスでの待ち、メモリの配置、故障したときの守り——を、実機なしで試すための仮案(試作)です。",
            "OS の規則(優先度・ティック・割り込みの入れ子・優先度継承・スタック検査・ウォッチドッグなど)は公開資料で確かめた仕組みに合わせました。一方、各処理にかかるサイクル数、カーネルの切替コスト、消費電流などは「動きを見るための仮の値」で、実測ではありません。数値の絶対値ではなく、設定を変えたときの増え方・減り方・壊れ方を比べる道具として使ってください。",
            "理論上どこまで言えるか: 机上の解析(応答時間解析)はモデルが正しければ厳密な上限を与えます。シミュレーションはその一例の実行で、最悪の場合を必ず踏むとは限りません。両方を並べて、解析が安全側か、実行でしか見えない現象(取りこぼし・連鎖)が無いかを見ます。",
        }),
        new Chapter("小型デバイスの OS は何をしているか", new[]
        {
            "① タスクの切替(スケジューリング): 準備のできたタスクのうち、決めた規則で 1 つを CPU に載せる。小型 RTOS の基本は固定優先度・横取りあり。",
            "② 時間の管理: タイマー割り込み(ティック)で時刻を進め、待ち時間が切れたタスクを起こす。ティックの刻みより細かい周期は表せない。電池機器ではアイドル中にティックを止める(ティックレス)。",
            "③ 割り込みとの橋渡し: 割り込みハンドラーは短くして、重い処理はセマフォやキューでタスクに渡す(上半分/下半分)。Cortex-M では例外の入口で CPU が 8 語を自動で積み、OS は PendSV で残りを積んで切り替える。",
            "④ 資源の共有: ミューテックスで排他し、優先度逆転を優先度継承や優先度上限で抑える。",
            "⑤ メモリ: スタックはタスクごと、ヒープは起動時にだけ確保するのが定石。断片化と使い過ぎを避ける。",
            "⑥ 守り: スタックあふれ検出・ウォッチドッグ・MPU による領域保護・ブートローダーでの署名検証と差し戻し。",
        }),
        new Chapter("ドローン・ラジコンの実際の構成", new[]
        {
            "PX4 は NuttX の上で、モジュールが uORB でメッセージをやり取りし、レート制御は wq:rate_ctrl という作業キューで角速度メッセージが届くたびに動く。ループ周期 IMU_GYRO_RATEMAX は既定 400Hz で、センサー自体はもっと速く読んでフィルターする。",
            "ArduPilot は ChibiOS の上で、メインループが新しい IMU データを待って回り(メトロノーム)、表に登録したタスクを頻度と時間の予算に合わせて呼ぶ。SCHED_LOOP_RATE の既定は Copter 400Hz、Rover など 50Hz。",
            "Betaflight は RTOS を使わず、main の無限ループの中の独自スケジューラで、ジャイロ・フィルター・PID をスケジューラの外で毎回実行する。8kHz 級の速い制御を最小の遅れで回すための割り切り。",
            "このシミュレーターのドローン例は PX4 寄りの構成(IMU 割り込み 400Hz → rate_ctrl)、ラジコンカーはサーボの 50Hz に合わせた。",
        }),
        new Chapter("開発の進め方(理論上可能な手順)", new[]
        {
            "1. 制御の要求を数値にする: 何 Hz で回すか、入力から出力までの遅れの許容(このシミュレーターの制御例ではドローン約 13ms・車約 67ms の余裕で設計)。",
            "2. マイコンを選ぶ: クロック・FPU の有無・RAM・割り込み優先度のビット数・DMA の届く RAM。",
            "3. OS を選ぶ: 既存の RTOS(FreeRTOS / Zephyr / NuttX / ChibiOS)か、Betaflight のような専用ループか。自作 OS は学習・研究向けで、実用では既存のものに乗るのが現実的。",
            "4. タスクと割り込みを設計する: 速いループは割り込み起点、重い処理は低い優先度、共有資源はミューテックス、ISR は短く。",
            "5. 机上で解析する(解析タブ)→ シミュレーションで確かめる(タイムライン・制御タブ)→ 叩き台のコードを出す(生成タブ)。",
            "6. 実機で測る: 実行時間の統計(FreeRTOS の configGENERATE_RUN_TIME_STATS、Zephyr の thread analyzer)、トレース、スタックの水位。測った値をこのシミュレーターの compute に入れ直して再解析する。",
        }),
    };
}
