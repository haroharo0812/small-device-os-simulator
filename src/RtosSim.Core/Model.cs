using System.Globalization;

namespace RtosSim.Core;

/// <summary>タスク本体を構成する 1 命令。小さな台本言語(OpParser)から作る。</summary>
public enum OpKind { Compute, Lock, Unlock, Take, Give, Send, Receive, Delay, Stack, Kick, Hang, Yield }

/// <summary>
/// Compute: Value=千サイクル, Value2=ばらつき(0〜1)。Take/Send/Receive: Value=待ち上限µs(負=無期限)。
/// Delay: Value=µs。Stack: Value=その時点のスタック使用バイト。
/// </summary>
public sealed record Op(OpKind Kind, string Target = "", double Value = 0, double Value2 = 0)
{
    public override string ToString() => Kind switch
    {
        OpKind.Compute => Value2 > 0 ? $"compute {Fmt(Value)}~{Fmt(Value2 * 100)}%" : $"compute {Fmt(Value)}",
        OpKind.Lock => $"lock {Target}",
        OpKind.Unlock => $"unlock {Target}",
        OpKind.Take => Value >= 0 ? $"take {Target} {Fmt(Value)}" : $"take {Target}",
        OpKind.Give => $"give {Target}",
        OpKind.Send => Value >= 0 ? $"send {Target} {Fmt(Value)}" : $"send {Target}",
        OpKind.Receive => Value >= 0 ? $"recv {Target} {Fmt(Value)}" : $"recv {Target}",
        OpKind.Delay => $"delay {Fmt(Value)}",
        OpKind.Stack => $"stack {Fmt(Value)}",
        OpKind.Kick => "kick",
        OpKind.Hang => "hang",
        OpKind.Yield => "yield",
        _ => Kind.ToString(),
    };

    internal static string Fmt(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>制御対象とつながるタスクの役割。Controller の仕事の開始で計測し、終了で出力する。</summary>
public enum ControlRole { None, Controller }

public sealed class TaskSpec
{
    public string Name { get; set; } = "task";
    /// <summary>大きいほど優先(FreeRTOS / NuttX と同じ向き)。0 はアイドルと同じ最低。</summary>
    public int Priority { get; set; } = 1;
    /// <summary>周期µs。0 ならイベント駆動(先頭の take/recv で起きる)。</summary>
    public double PeriodUs { get; set; }
    /// <summary>相対締切µs。0 なら周期と同じ(イベント駆動で 0 なら判定しない)。</summary>
    public double DeadlineUs { get; set; }
    public double OffsetUs { get; set; }
    public int StackBytes { get; set; } = 1024;
    public string Body { get; set; } = "compute 10";
    public ControlRole Role { get; set; }
    /// <summary>FPU を使うタスク(コンテキスト保存が拡張フレームになる)。</summary>
    public bool UsesFpu { get; set; }
    public string Note { get; set; } = "";

    public double EffectiveDeadlineUs => DeadlineUs > 0 ? DeadlineUs : PeriodUs;
    public bool IsPeriodic => PeriodUs > 0;

    public TaskSpec Clone() => (TaskSpec)MemberwiseClone();
}

public sealed class IsrSpec
{
    public string Name { get; set; } = "irq";
    public double PeriodUs { get; set; } = 1000;
    public double OffsetUs { get; set; }
    /// <summary>到着時刻のばらつき(±µs、一様)。</summary>
    public double JitterUs { get; set; }
    /// <summary>本体の千サイクル数(ハードウェアの出入りは OsConfig.IsrEntryExitCycles で別に足す)。</summary>
    public double Kcycles { get; set; } = 0.5;
    /// <summary>NVIC 優先度。数字が小さいほど緊急(Cortex-M の向き)。</summary>
    public int NvicPriority { get; set; } = 6;
    /// <summary>"give:名前" / "send:名前" / 空。FromISR API を呼ぶ ISR は MaxSyscall 以上の数字である必要がある。</summary>
    public string Action { get; set; } = "";
    public string Note { get; set; } = "";

    public IsrSpec Clone() => (IsrSpec)MemberwiseClone();
}

public enum SyncKind { Mutex, BinarySemaphore, CountingSemaphore, Queue }

public sealed class SyncSpec
{
    public string Name { get; set; } = "obj";
    public SyncKind Kind { get; set; }
    /// <summary>計数セマフォの最大値 / キューの長さ。</summary>
    public int Capacity { get; set; } = 1;
    public int Initial { get; set; }
    public SyncSpec Clone() => (SyncSpec)MemberwiseClone();
}

public enum SchedPolicy { FixedPriority, Cooperative, Edf }
/// <summary>
/// None=何もしない / InheritanceSimple=FreeRTOS の簡略版(持っている全ミューテックスを返すまで上げた優先度を戻さない) /
/// Inheritance=解放のたびに計算し直す完全版(Zephyr の考え方) / Ceiling=確保した瞬間に上限優先度まで上げる(即時天井)
/// </summary>
public enum MutexProtocol { None, InheritanceSimple, Inheritance, Ceiling }

public sealed class OsConfig
{
    public SchedPolicy Policy { get; set; } = SchedPolicy.FixedPriority;
    /// <summary>同じ優先度のタスクをティックごとに交代させる(configUSE_TIME_SLICING)。</summary>
    public bool TimeSlicing { get; set; } = true;
    /// <summary>0 は「ティックなし(起床予定の時刻ぴったりにタイマー割り込み)」。</summary>
    public int TickRateHz { get; set; } = 1000;
    /// <summary>アイドル中はティックを止める(configUSE_TICKLESS_IDLE)。</summary>
    public bool TicklessIdle { get; set; }
    public MutexProtocol Mutex { get; set; } = MutexProtocol.InheritanceSimple;
    /// <summary>0=検出なし, 1=切替時にSPを見る, 2=末尾の塗りつぶし模様を見る(FreeRTOS の方式1/2 と同じ考え方)。</summary>
    public int StackCheck { get; set; } = 2;
    /// <summary>ウォッチドッグのタイムアウトms。0 で無効。</summary>
    public double WatchdogMs { get; set; }
    /// <summary>true なら見張り対象の周期タスクが全部進んでいる時だけ kick が効く(チェックイン方式)。</summary>
    public bool WatchdogCheckin { get; set; } = true;
    /// <summary>再起動にかかる時間(この間タスクも割り込みも動かない)。</summary>
    public double RebootMs { get; set; } = 30;
    /// <summary>カーネル API を呼んでよい最も緊急な NVIC 優先度(configMAX_SYSCALL_INTERRUPT_PRIORITY 相当)。</summary>
    public int MaxSyscallPriority { get; set; } = 5;
    public double ContextSwitchCycles { get; set; } = 200;
    public double TickIsrCycles { get; set; } = 150;
    public double KernelApiCycles { get; set; } = 120;
    /// <summary>割り込みの入口と出口(ハードウェアの退避・復帰)にかかるサイクル。</summary>
    public double IsrEntryExitCycles { get; set; } = 24;
    public double SimMs { get; set; } = 2000;
    public int Seed { get; set; } = 1;

    public OsConfig Clone() => (OsConfig)MemberwiseClone();
}

public enum FaultKind { HangTask, StackSpike, IsrStorm, SlowTask }

/// <summary>途中から起こす故障。HangTask=無限ループ、StackSpike=スタック使用を足す、IsrStorm=割り込み周期を一時的に縮める、SlowTask=計算を倍率で重くする。</summary>
public sealed class FaultSpec
{
    public FaultKind Kind { get; set; }
    public string Target { get; set; } = "";
    public double AtMs { get; set; } = 500;
    public double DurationMs { get; set; } = 100;
    public double Value { get; set; }
    public FaultSpec Clone() => (FaultSpec)MemberwiseClone();

    public override string ToString() => Kind switch
    {
        FaultKind.HangTask => $"{AtMs:0}ms: {Target} が無限ループ",
        FaultKind.StackSpike => $"{AtMs:0}ms: {Target} のスタック使用 +{Value:0}B",
        FaultKind.IsrStorm => $"{AtMs:0}ms から {DurationMs:0}ms 間: {Target} が {Value:0.#}µs 周期で連発",
        FaultKind.SlowTask => $"{AtMs:0}ms から {DurationMs:0}ms 間: {Target} の計算が {Value:0.#} 倍",
        _ => Kind.ToString(),
    };
}

public enum PlantKind { None, DroneRoll, CarLateral }

public sealed class Scenario
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string DeviceId { get; set; } = "stm32h743";
    public OsConfig Os { get; set; } = new();
    public List<TaskSpec> Tasks { get; set; } = new();
    public List<IsrSpec> Isrs { get; set; } = new();
    public List<SyncSpec> Objects { get; set; } = new();
    public List<FaultSpec> Faults { get; set; } = new();
    public PlantKind Plant { get; set; }
    /// <summary>電池容量 mAh(省電力の試算用)。0 なら試算しない。</summary>
    public double BatteryMah { get; set; }
    public string Summary { get; set; } = "";
    /// <summary>何を見ればよいか(画面の「見どころ」)。</summary>
    public string Lesson { get; set; } = "";
    /// <summary>比べると面白い設定の変え方。</summary>
    public string TryThis { get; set; } = "";

    public Scenario Clone()
    {
        var s = (Scenario)MemberwiseClone();
        s.Os = Os.Clone();
        s.Tasks = Tasks.Select(t => t.Clone()).ToList();
        s.Isrs = Isrs.Select(i => i.Clone()).ToList();
        s.Objects = Objects.Select(o => o.Clone()).ToList();
        s.Faults = Faults.Select(f => f.Clone()).ToList();
        return s;
    }
}
