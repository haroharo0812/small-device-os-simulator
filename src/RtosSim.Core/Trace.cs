namespace RtosSim.Core;

public enum SegKind { Task, Isr, Tick, Switch, Idle, Boot, Halt }

/// <summary>タイムラインの 1 区間。Lane は SimResult.Lanes の番号。Prio はその時の実効優先度(継承で上がると変わる)。</summary>
public readonly record struct TraceSeg(long StartNs, long EndNs, int Lane, SegKind Kind, int Prio);

public enum MarkKind
{
    Release, Complete, DeadlineMiss, Lock, Unlock, BlockMutex, Give, Timeout, QueueFull,
    PrioBoost, PrioRestore, Deadlock, StackOverflow, StackDetected, HardFault,
    WatchdogKick, WatchdogReset, IsrLost, ApiViolation, Fault,
}

public readonly record struct TraceMark(long TimeNs, int Lane, MarkKind Kind, string Text);

public enum LaneKind { Isr, Tick, Switch, Task, Idle, System }

public sealed record LaneInfo(int Index, string Name, LaneKind Kind, int Priority);

public sealed class TaskStats
{
    public string Name { get; init; } = "";
    public int Priority { get; init; }
    public double PeriodUs { get; set; }
    public double DeadlineUs { get; init; }
    public int StackBytes { get; init; }
    public long Jobs { get; set; }
    public long Misses { get; set; }
    public long Overruns { get; set; }
    public long Timeouts { get; set; }
    public long Preemptions { get; set; }
    public double MaxResponseUs { get; set; }
    public double SumResponseUs { get; set; }
    public double MaxStartLatencyUs { get; set; }
    public double MinStartLatencyUs { get; set; } = double.MaxValue;
    public long RunNs { get; set; }
    public long MutexWaitNs { get; set; }
    public double MaxMutexWaitUs { get; set; }
    public int StackPeak { get; set; }
    public int MaxEffPriority { get; set; }
    public List<double> ResponsesUs { get; } = new();

    public double AvgResponseUs => Jobs == 0 ? 0 : SumResponseUs / Jobs;
    /// <summary>開始時刻のゆらぎ(最大−最小の開始遅れ)。</summary>
    public double StartJitterUs => Jobs == 0 ? 0 : MaxStartLatencyUs - MinStartLatencyUs;
}

public sealed class IsrStats
{
    public string Name { get; init; } = "";
    public int NvicPriority { get; init; }
    public long Count { get; set; }
    public long Lost { get; set; }
    public double MaxLatencyUs { get; set; }
    public long RunNs { get; set; }
}

public sealed class SyncStats
{
    public string Name { get; init; } = "";
    public SyncKind Kind { get; init; }
    public long Gives { get; set; }
    public long LostGives { get; set; }
    public long Full { get; set; }
    public double MaxHoldUs { get; set; }
    public int Ceiling { get; set; }
}

public sealed class SimResult
{
    public Scenario Scenario { get; init; } = new();
    public DeviceProfile Device { get; init; } = DeviceCatalog.All[0];
    public List<LaneInfo> Lanes { get; } = new();
    public List<TraceSeg> Segs { get; } = new();
    public List<TraceMark> Marks { get; } = new();
    public List<TaskStats> Tasks { get; } = new();
    public List<IsrStats> Isrs { get; } = new();
    public List<SyncStats> Objects { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Log { get; } = new();
    public long TotalNs { get; set; }
    /// <summary>0=起動 1=停止 2=割り込み 3=ティック 4=切替 5=タスク 6=アイドル の合計時間(ns)。</summary>
    internal readonly long[] Buckets = new long[7];
    public long BootNs => Buckets[0];
    public long HaltNs => Buckets[1];
    public long IsrNs => Buckets[2];
    public long TickNs => Buckets[3];
    public long SwitchNs => Buckets[4];
    public long TaskNs => Buckets[5];
    public long IdleNs => Buckets[6];
    public long ContextSwitches { get; set; }
    public long TicksRun { get; set; }
    public long TicksSuppressed { get; set; }
    public long Wakeups { get; set; }
    public int Resets { get; set; }
    public Plant? Plant { get; set; }
    public double AvgCurrentMa { get; set; }
    public double BatteryHours { get; set; }

    public double CpuLoad => TotalNs == 0 ? 0 : 1.0 - (double)IdleNs / TotalNs;
    public double KernelShare => TotalNs == 0 ? 0 : (double)(TickNs + SwitchNs) / TotalNs;
    public long TotalMisses => Tasks.Sum(t => t.Misses);
}
