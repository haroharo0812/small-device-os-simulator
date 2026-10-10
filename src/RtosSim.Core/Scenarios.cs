namespace RtosSim.Core;

/// <summary>
/// 用意したシナリオ。周期・ループ回数などの「構成」は公開資料(PX4 の IMU_GYRO_RATEMAX 既定 400Hz、
/// ArduPilot の SCHED_LOOP_RATE 既定 Copter 400Hz / Rover 50Hz など)に合わせ、
/// 各処理のサイクル数は「動きを見るための仮の値」(実測ではない)。
/// </summary>
public static class ScenarioCatalog
{
    public static IReadOnlyList<Scenario> All { get; } = Build();

    public static Scenario Get(string id) => All.First(s => s.Id == id).Clone();

    static List<Scenario> Build() => new()
    {
        DroneBasic(),
        DroneInversion(),
        DroneSlowMcu(),
        DroneCooperative(),
        CarBasic(),
        CarIsrStorm(),
        SensorTick(),
        SensorTickless(),
        StackOverflow(),
        WatchdogHang(),
        Deadlock(),
        RmVsEdf(),
        TickRounding(),
        TimeSlice(),
    };

    // ------------------------------------------------------------------ ドローン

    static List<IsrSpec> DroneIsrs() => new()
    {
        new IsrSpec { Name = "IMU データ準備", PeriodUs = 2500, JitterUs = 5, Kcycles = 1.5, NvicPriority = 5, Action = "give:imu_sem",
            Note = "ジャイロの FIFO が溜まったら割り込み。400Hz は PX4 の IMU_GYRO_RATEMAX 既定値に合わせた。" },
        new IsrSpec { Name = "受信機 UART", PeriodUs = 6667, JitterUs = 50, Kcycles = 0.8, NvicPriority = 6, Action = "send:rc_q",
            Note = "送信機(CRSF など)から 1 フレーム届くたび。150Hz を想定。" },
    };

    static List<TaskSpec> DroneTasks(bool spiShared = false) => new()
    {
        new TaskSpec { Name = "rate_ctrl", Priority = 6, DeadlineUs = 2500, StackBytes = 1024, UsesFpu = true, Role = ControlRole.Controller,
            Body = spiShared ? "take imu_sem; lock spi1; compute 8; unlock spi1; compute 32~10%" : "take imu_sem; compute 40~10%",
            Note = "角速度の制御(フィルター+PID)。IMU 割り込みに起こされるイベント駆動。PX4 の wq:rate_ctrl に相当。" },
        new TaskSpec { Name = "attitude", Priority = 5, PeriodUs = 4000, StackBytes = 1024, UsesFpu = true,
            Body = "compute 60~10%", Note = "姿勢の制御 250Hz。" },
        new TaskSpec { Name = "rc_input", Priority = 4, DeadlineUs = 6667, StackBytes = 768,
            Body = "recv rc_q; compute 15", Note = "送信機の操作を読み、目標値に変換。" },
        new TaskSpec { Name = "ekf", Priority = 4, PeriodUs = 10000, StackBytes = 2048, UsesFpu = true,
            Body = "compute 900~20%", Note = "位置・姿勢の推定(拡張カルマンフィルター)100Hz。重い。" },
        new TaskSpec { Name = "telemetry", Priority = 2, PeriodUs = 20000, StackBytes = 1536,
            Body = "compute 150~30%", Note = "地上局へ MAVLink を送る 50Hz。" },
        new TaskSpec { Name = "logger", Priority = 1, PeriodUs = 10000, StackBytes = 1024,
            Body = spiShared ? "compute 20; lock spi1; compute 720~10%; unlock spi1" : "compute 20; stack 600; compute 330~20%",
            Note = spiShared ? "飛行ログを SPI フラッシュへ書く。IMU と同じ SPI バスを使うので確保が要る。" : "飛行ログを書く 100Hz。" },
        new TaskSpec { Name = "health", Priority = 1, PeriodUs = 50000, StackBytes = 512,
            Body = "compute 5; kick", Note = "電池・異常を見回り、ウォッチドッグを蹴る。" },
    };

    static List<SyncSpec> DroneObjects(bool spi = false)
    {
        var l = new List<SyncSpec>
        {
            new() { Name = "imu_sem", Kind = SyncKind.BinarySemaphore },
            new() { Name = "rc_q", Kind = SyncKind.Queue, Capacity = 4 },
        };
        if (spi) l.Add(new SyncSpec { Name = "spi1", Kind = SyncKind.Mutex });
        return l;
    }

    static Scenario DroneBasic() => new()
    {
        Id = "drone-basic", Category = "ドローン", Title = "① ドローン飛行制御(基本)",
        DeviceId = "stm32h743", Plant = PlantKind.DroneRoll,
        Os = new OsConfig { TickRateHz = 1000, WatchdogMs = 200 },
        Isrs = DroneIsrs(), Tasks = DroneTasks(), Objects = DroneObjects(),
        Summary = "STM32H743(480MHz)の飛行制御。IMU 割り込み 400Hz → rate_ctrl(最高優先度)→ 姿勢 250Hz・EKF 100Hz・テレメトリ・ログ・見回り。",
        Lesson = "タイムラインで、IMU 割り込みの直後に rate_ctrl が走り、重い ekf や logger が細切れに横取りされる様子を見る。CPU 使用率は 4 割弱で、締切超過はゼロ。",
        TryThis = "上の「マイコン」を STM32F405 に変える → 同じ処理でも 2.9 倍遅く、低い優先度のタスクから締切を落とす(③ と同じ)。",
    };

    static Scenario DroneInversion()
    {
        var tasks = DroneTasks(spiShared: true);
        tasks.Insert(5, new TaskSpec
        {
            Name = "vision", Priority = 3, PeriodUs = 50000, OffsetUs = 3000, StackBytes = 4096,
            Body = "compute 9000~5%", Note = "障害物検知の画像処理(中優先度・重い)。SPI は使わない。",
        });
        return new Scenario
        {
            Id = "drone-inversion", Category = "ドローン", Title = "② 優先度逆転(マーズ・パスファインダー型)",
            DeviceId = "stm32h743", Plant = PlantKind.DroneRoll,
            Os = new OsConfig { TickRateHz = 1000, Mutex = MutexProtocol.None, WatchdogMs = 0 },
            Isrs = DroneIsrs(), Tasks = tasks, Objects = DroneObjects(spi: true),
            Summary = "IMU とログ用フラッシュが同じ SPI バスを共有。最低優先度の logger がバスを持ったまま、中優先度の vision に横取りされると、最高優先度の rate_ctrl が vision の終わりまで待たされる。",
            Lesson = "ミューテックスの方式を「なし」にしているので、vision が走るたびに rate_ctrl のミューテックス待ちが 20ms 以上に伸び、その間モーター指令が更新されずロール角が大きく乱れる(制御の遅れ余裕は約 13ms の設計)。1997 年の火星探査機 Mars Pathfinder でも、低優先度の気象タスクが持つミューテックスを高優先度タスクが待たされ、締切超過→リセットが起きた(優先度継承を有効にするパッチで解決)。",
            TryThis = "ミューテックス方式を「継承(FreeRTOS 流)」に変えて再実行 → logger の優先度が一時的に 6 へ上がり、待ちが 1.5ms ほどで終わって姿勢が安定する。",
        };
    }

    static Scenario DroneSlowMcu() => new()
    {
        Id = "drone-slow", Category = "ドローン", Title = "③ 同じ処理を遅いマイコンで(過負荷)",
        DeviceId = "stm32f405", Plant = PlantKind.DroneRoll,
        Os = new OsConfig { TickRateHz = 1000, WatchdogMs = 200 },
        Isrs = DroneIsrs(), Tasks = DroneTasks(), Objects = DroneObjects(),
        Summary = "① と全く同じ台本を STM32F405(168MHz)で動かす。必要な CPU 時間は合計で 100% を超える。",
        Lesson = "固定優先度なので、rate_ctrl と attitude は守られ(締切超過ゼロ)、いちばん低い logger が CPU をもらえず締切超過を重ねる(遅れが積み上がり、周期に追いつけない=周期超過)。飛行は続くがログが欠ける、という壊れ方。",
        TryThis = "ekf の compute を 900→400 に減らす(処理の軽量化)か、ekf の周期を 20000 にする → logger も間に合う。解析タブで「理論上の応答時間」と比べるとよい。",
    };

    static Scenario DroneCooperative()
    {
        var s = DroneBasic();
        s.Id = "drone-coop";
        s.Title = "④ 協調型スケジューリング(横取りなし)";
        s.Os.Policy = SchedPolicy.Cooperative;
        s.Os.WatchdogMs = 0;
        s.Summary = "① と同じ構成で、横取り(プリエンプション)を止めた。走っているタスクが自分で待ちに入るまで、ほかのタスクは割り込めない(割り込みハンドラーは動く)。";
        s.Lesson = "ekf が走っている約 2ms の間、IMU 割り込みが来ても rate_ctrl は待たされる。rate_ctrl の応答時間の最大値・開始のゆらぎが大きくなる(制御の遅れ)。";
        s.TryThis = "方式を「固定優先度(横取りあり)」に戻して比べる。ekf の台本を「compute 300; yield; compute 300; yield; compute 300」に分けると協調型でも改善する。";
        return s;
    }

    // ------------------------------------------------------------------ ラジコンカー

    static Scenario CarBasic() => new()
    {
        Id = "car-basic", Category = "ラジコンカー", Title = "⑤ ラジコンカー(車線変更)",
        DeviceId = "rp2040", Plant = PlantKind.CarLateral,
        Os = new OsConfig { TickRateHz = 1000, WatchdogMs = 200 },
        Isrs = new()
        {
            new IsrSpec { Name = "エンコーダー", PeriodUs = 500, JitterUs = 40, Kcycles = 0.2, NvicPriority = 6, Note = "車輪の回転パルス(8m/s で約 2kHz を想定)。数えるだけ。" },
            new IsrSpec { Name = "受信機 SBUS", PeriodUs = 14000, Kcycles = 1.0, NvicPriority = 6, Action = "send:rc_q", Note = "SBUS は 100000bps・1 フレーム 25 バイト。" },
            new IsrSpec { Name = "超音波 エコー", PeriodUs = 50000, OffsetUs = 3000, Kcycles = 0.3, NvicPriority = 7, Action = "give:sonar_sem", Note = "前方の距離計 20Hz。" },
        },
        Tasks = new()
        {
            new TaskSpec { Name = "steer_ctrl", Priority = 5, PeriodUs = 20000, StackBytes = 1024, Role = ControlRole.Controller,
                Body = "compute 180~10%", Note = "横ずれ→舵角の計算 50Hz(サーボの PWM 周期 50Hz に合わせた)。FPU なしなので浮動小数点は重い。" },
            new TaskSpec { Name = "motor_ctrl", Priority = 4, PeriodUs = 5000, StackBytes = 768, Body = "compute 60~10%", Note = "速度制御 200Hz。" },
            new TaskSpec { Name = "rc_input", Priority = 4, DeadlineUs = 14000, StackBytes = 768, Body = "recv rc_q; compute 20", Note = "送信機の操作(手動/自動の切替)。" },
            new TaskSpec { Name = "obstacle", Priority = 3, DeadlineUs = 20000, StackBytes = 1024, Body = "take sonar_sem; compute 90", Note = "距離から減速判断。" },
            new TaskSpec { Name = "telemetry", Priority = 1, PeriodUs = 100000, StackBytes = 1536, Body = "compute 400~20%", Note = "無線で状態を送る 10Hz。" },
            new TaskSpec { Name = "health", Priority = 1, PeriodUs = 50000, StackBytes = 512, Body = "compute 5; kick" },
        },
        Objects = new()
        {
            new SyncSpec { Name = "rc_q", Kind = SyncKind.Queue, Capacity = 2 },
            new SyncSpec { Name = "sonar_sem", Kind = SyncKind.BinarySemaphore },
        },
        Summary = "RP2040(Cortex-M0+ 133MHz、FPU なし)で 8m/s のラジコンカーが 0.3 秒後に 0.5m 車線変更し、1.5 秒で段差に乗る。",
        Lesson = "舵の制御は 50Hz と遅いが、車の応答も遅いので十分。制御タブで目標線(灰)に実線が追従する。CPU 使用率は 2 割程度。",
        TryThis = "steer_ctrl の周期を 50000(20Hz)にすると振動が増える。⑥ では割り込みが暴走した時を見る。",
    };

    static Scenario CarIsrStorm()
    {
        var s = CarBasic();
        s.Id = "car-storm";
        s.Title = "⑥ 割り込み嵐(エンコーダー線のノイズ)";
        s.Faults.Add(new FaultSpec { Kind = FaultKind.IsrStorm, Target = "エンコーダー", AtMs = 400, DurationMs = 500, Value = 2 });
        s.Summary = "0.4〜0.9 秒の間、モーターのノイズでエンコーダー線が暴れ、割り込みが 2µs ごとに入る。";
        s.Lesson = "割り込みはどのタスクより優先されるので、嵐の間は CPU の約 8 割が割り込み処理に取られる(取りこぼしも出る)。舵の制御は最高優先度なので遅れは最大 9ms 程度で済み、車は遅れに強い(余裕 約 67ms)のでコースは保つ。一方、低い優先度の motor_ctrl・health は締切を落とし、見張りが進まずウォッチドッグの再起動が繰り返される(再起動中は舵も止まる)。";
        s.TryThis = "エンコーダーの NVIC 優先度を 8(より低い)にしても割り込みはタスクより上なので効かない。対策は入力のフィルター(ハード)・割り込みの一時禁止とポーリングへの切替・回数の上限。";
        return s;
    }

    // ------------------------------------------------------------------ 小型センサー端末(省電力)

    static Scenario SensorBase(bool tickless) => new()
    {
        DeviceId = "nrf52840", Category = "小型センサー端末", BatteryMah = 220,
        Os = new OsConfig { TickRateHz = 1000, TicklessIdle = tickless, SimMs = 10000, ContextSwitchCycles = 150, TickIsrCycles = 120 },
        Isrs = new()
        {
            new IsrSpec { Name = "RTC 計測", PeriodUs = 1_000_000, OffsetUs = 1000, Kcycles = 0.3, NvicPriority = 6, Action = "give:sample_sem", Note = "1 秒ごとの計測タイマー。" },
            new IsrSpec { Name = "無線 完了", PeriodUs = 5_000_000, OffsetUs = 3000, Kcycles = 0.5, NvicPriority = 6, Action = "give:radio_sem", Note = "5 秒ごとの送信完了。" },
        },
        Tasks = new()
        {
            new TaskSpec { Name = "sample", Priority = 3, DeadlineUs = 10000, StackBytes = 768, Body = "take sample_sem; compute 40", Note = "温湿度センサーを読む(I2C)。" },
            new TaskSpec { Name = "radio", Priority = 2, DeadlineUs = 50000, StackBytes = 1536, Body = "take radio_sem; compute 120", Note = "BLE で値を送る準備。" },
            new TaskSpec { Name = "battery", Priority = 1, PeriodUs = 10_000_000, OffsetUs = 5000, StackBytes = 512, Body = "compute 20" },
        },
        Objects = new()
        {
            new SyncSpec { Name = "sample_sem", Kind = SyncKind.BinarySemaphore },
            new SyncSpec { Name = "radio_sem", Kind = SyncKind.BinarySemaphore },
        },
    };

    static Scenario SensorTick()
    {
        var s = SensorBase(false);
        s.Id = "sensor-tick";
        s.Title = "⑦ センサー端末:ティック 1000Hz のまま";
        s.Summary = "nRF52840(64MHz)の電池式センサー。1 秒に 1 回測るだけなのに、OS のティックが 1 秒に 1000 回 CPU を起こす。";
        s.Lesson = "起床回数(ウェイク)が約 1 万回/10 秒。眠っている時間は長いのに、起きるたびの電流で平均電流が増え、電池の持ちが短くなる。電流は CPU だけの試算(無線の送受信・センサーの電流は含めない)。";
        s.TryThis = "「アイドル中はティック停止」をオンにする(⑧)と、起床が数十回になり電池の持ちが大きく伸びる。";
        return s;
    }

    static Scenario SensorTickless()
    {
        var s = SensorBase(true);
        s.Id = "sensor-tickless";
        s.Title = "⑧ センサー端末:ティックレス・アイドル";
        s.Summary = "⑦ と同じ構成で、アイドル中はティックを止め、次に起きる時刻にだけタイマーを合わせる(FreeRTOS の configUSE_TICKLESS_IDLE、Zephyr のティックレス)。";
        s.Lesson = "起床回数が激減し、平均電流がスリープ電流に近づく。ただし電流値は仮の値なので、比率で見る。";
        s.TryThis = "ティックを 100Hz に下げた場合とも比べる。";
        return s;
    }

    // ------------------------------------------------------------------ 故障と守り

    static Scenario StackOverflow()
    {
        var s = DroneBasic();
        s.Id = "stack-overflow";
        s.Category = "故障と守り";
        s.Title = "⑨ スタックあふれ(sprintf の使い過ぎ)";
        s.Tasks.First(t => t.Name == "logger").Body = "compute 20; stack 820; compute 330~20%; stack 200";
        s.Faults.Add(new FaultSpec { Kind = FaultKind.StackSpike, Target = "logger", AtMs = 600, Value = 400 });
        s.Os.StackCheck = 2;
        s.Os.WatchdogMs = 100;
        s.Summary = "logger は普段 820B 使う(確保 1024B)。0.6 秒に長いメッセージを整形してスタックを 1220B 使い、確保を超える。";
        s.Lesson = "方式 2(末尾の塗りつぶし模様 0xA5 が壊れたか)で次の切替時に検出 → フック関数で停止 → ウォッチドッグで再起動、という流れ。再起動の 30ms は制御が止まる。";
        s.TryThis = "スタック検査を「0(なし)」にする → 検出されず、隣のタスク(health)の保存領域が壊れて、別の場所で HardFault になる(原因の追跡が難しい)。方式 1 は切替の瞬間の SP しか見ないので見逃すことがある。";
        return s;
    }

    static Scenario WatchdogHang()
    {
        var s = DroneBasic();
        s.Id = "watchdog-hang";
        s.Category = "故障と守り";
        s.Title = "⑩ 無限ループとウォッチドッグ";
        s.Faults.Add(new FaultSpec { Kind = FaultKind.HangTask, Target = "telemetry", AtMs = 700 });
        s.Os.WatchdogMs = 150;
        s.Summary = "0.7 秒に telemetry(優先度 2)が無限ループに入る。それより低い logger と health は CPU をもらえなくなる。";
        s.Lesson = "rate_ctrl など上位のタスクは動き続けるので飛行は続くが、health が kick できずウォッチドッグが満了して再起動する。再起動中の 30ms は制御が止まり、姿勢が少し乱れる。";
        s.TryThis = "ウォッチドッグを 0(無効)にすると、ログもテレメトリも止まったまま気づかれない。";
        return s;
    }

    static Scenario Deadlock() => new()
    {
        Id = "deadlock", Category = "故障と守り", Title = "⑪ デッドロック(確保の順番違い)",
        DeviceId = "stm32f405",
        Os = new OsConfig { TickRateHz = 1000, WatchdogMs = 120, SimMs = 1000 },
        Tasks = new()
        {
            new TaskSpec { Name = "nav", Priority = 3, PeriodUs = 10000, StackBytes = 1024, Body = "lock gps; compute 300; lock map; compute 100; unlock map; unlock gps", Note = "GPS → 地図の順で確保。" },
            new TaskSpec { Name = "planner", Priority = 2, PeriodUs = 15000, OffsetUs = 0, StackBytes = 1024, Body = "lock map; compute 1000; lock gps; compute 100; unlock gps; unlock map", Note = "地図 → GPS の逆順で確保。" },
            new TaskSpec { Name = "health", Priority = 1, PeriodUs = 20000, StackBytes = 512, Body = "compute 5; kick", Note = "見回り。" },
        },
        Objects = new()
        {
            new SyncSpec { Name = "gps", Kind = SyncKind.Mutex },
            new SyncSpec { Name = "map", Kind = SyncKind.Mutex },
        },
        Summary = "nav は gps→map、planner は map→gps の順で確保する。互いに相手の持つ方を待つと永久に進まない。",
        Lesson = "nav と planner が止まっても、health は動き続ける。チェックイン方式(見張り対象の周期タスクが進んだ時だけ kick が効く)なので、ウォッチドッグが満了して再起動する。",
        TryThis = "「チェックイン方式」をオフにすると health の kick だけでウォッチドッグが満たされ、デッドロックに気づかない。根本対策は確保の順番を全タスクでそろえること。",
    };

    // ------------------------------------------------------------------ スケジューリング理論

    static Scenario RmVsEdf() => new()
    {
        Id = "rm-edf", Category = "スケジューリング理論", Title = "⑫ 固定優先度(RM)と EDF",
        DeviceId = "stm32h743",
        Os = new OsConfig { TickRateHz = 0, Policy = SchedPolicy.FixedPriority, SimMs = 70, ContextSwitchCycles = 100 },
        Tasks = new()
        {
            new TaskSpec { Name = "τ1", Priority = 2, PeriodUs = 5000, StackBytes = 512, Body = "compute 960", Note = "C=2ms, T=5ms" },
            new TaskSpec { Name = "τ2", Priority = 1, PeriodUs = 7000, StackBytes = 512, Body = "compute 1920", Note = "C=4ms, T=7ms" },
        },
        Summary = "教科書の例。C1=2ms/T1=5ms、C2=4ms/T2=7ms、使用率 U=0.971。周期が短い方を高優先度にする RM(Rate Monotonic)。",
        Lesson = "RM の保証上限は 2 タスクで 0.828。U=0.971 はそれを超え、τ2 が最初の 7ms の締切に間に合わない(応答 8ms)。",
        TryThis = "方式を EDF(締切が近い順)に変える → U ≤ 1 なら全部間に合う、が成り立つ。",
    };

    static Scenario TickRounding() => new()
    {
        Id = "tick-rounding", Category = "スケジューリング理論", Title = "⑬ ティックの丸めと遅延",
        DeviceId = "stm32f722",
        Os = new OsConfig { TickRateHz = 1000, SimMs = 60 },
        Isrs = new()
        {
            new IsrSpec { Name = "センサー割り込み", PeriodUs = 2500, Kcycles = 0.5, NvicPriority = 6, Action = "give:drdy", Note = "400Hz" },
        },
        Tasks = new()
        {
            new TaskSpec { Name = "loop400_tick", Priority = 3, PeriodUs = 2500, StackBytes = 768, Body = "compute 50", Note = "周期 2.5ms をティックで指定 → 2 ティックに切り捨て" },
            new TaskSpec { Name = "loop400_irq", Priority = 4, DeadlineUs = 2500, StackBytes = 768, Body = "take drdy; compute 50", Note = "センサー割り込みに起こしてもらう" },
            new TaskSpec { Name = "poll", Priority = 2, PeriodUs = 10000, StackBytes = 768, Body = "compute 10; delay 300; compute 10", Note = "300µs 待ちたいのに 1 ティック(最大 1ms)待つ" },
        },
        Objects = new() { new SyncSpec { Name = "drdy", Kind = SyncKind.BinarySemaphore } },
        Summary = "1000Hz のティックでは「2.5ms ごと」は表せず 2ms ごとになる(警告欄)。300µs の delay も 1 ティック単位に切り上げ。",
        Lesson = "ティックで刻むタスクと、ハード割り込みで起こすタスクのタイムラインを見比べる。速い制御ループは割り込み起点にする(PX4 も ArduPilot も IMU のデータ到着で回す)。",
        TryThis = "ティックを 0(ティックなし)にすると、指定どおりの 2.5ms 周期・300µs 待ちになる(その代わり起床のたびにタイマー設定の手間が増える)。",
    };

    static Scenario TimeSlice() => new()
    {
        Id = "time-slice", Category = "スケジューリング理論", Title = "⑭ 同じ優先度の順番(タイムスライス)",
        DeviceId = "stm32f405",
        Os = new OsConfig { TickRateHz = 1000, TimeSlicing = true, SimMs = 40 },
        Tasks = new()
        {
            new TaskSpec { Name = "calib_a", Priority = 2, PeriodUs = 20000, StackBytes = 768, Body = "compute 840", Note = "5ms 分の計算" },
            new TaskSpec { Name = "calib_b", Priority = 2, PeriodUs = 20000, StackBytes = 768, Body = "compute 840", Note = "5ms 分の計算" },
            new TaskSpec { Name = "blink", Priority = 3, PeriodUs = 4000, StackBytes = 512, Body = "compute 10" },
        },
        Summary = "同じ優先度のタスクが 2 つ。タイムスライスありならティックごとに交代し、なしなら先に走った方が終わるまで続く。",
        Lesson = "タイムラインで calib_a と calib_b が 1ms ごとに入れ替わる(FreeRTOS の configUSE_TIME_SLICING 既定 1)。",
        TryThis = "タイムスライスをオフにすると、calib_a が 5ms 走り切ってから calib_b が走る。両方の応答時間の平均を比べる。",
    };
}
