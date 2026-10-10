namespace RtosSim.Core;

/// <summary>
/// 小型デバイス向け RTOS カーネルの「動き方」を、ナノ秒単位の離散イベントで再現する。
/// 実機の命令を実行するのではなく、各処理の所要サイクル(台本の compute)とカーネルの規則
/// (優先度・ティック・割り込みの入れ子・ミューテックスの優先度継承・ウォッチドッグなど)だけを模型にしている。
/// </summary>
public sealed class Kernel
{
    enum TState { Ready, Blocked, Delayed }
    enum ExecKind { Isr, Tick, Switch }

    sealed class TaskRt
    {
        public required TaskSpec Spec;
        public required List<Op> Ops;
        public required List<Op> OrigOps;
        public required TaskStats Stats;
        public int Index;
        public TState State;
        public int Pc;
        public long RemNs;
        public long WakeNs = long.MaxValue;
        public SyncRt? BlockedOn;
        public long BlockStartNs;
        public int EffPrio;
        public long Seq;
        public bool JobActive;
        public bool JobFirstRun;
        public long ReleaseNs;
        public long DeadlineAbsNs = long.MaxValue;
        public long NextReleaseNs;
        public long PeriodNs;
        public long PendingReleaseNs = -1; // イベント駆動: 起こされた原因の時刻
        public readonly List<SyncRt> Held = new();
        public int CurStack;
        public bool Overflowed;
        public bool Corrupted;
        public bool CheckedIn;
        public int SpikePending;
    }

    sealed class SyncRt
    {
        public required SyncSpec Spec;
        public required SyncStats Stats;
        public int Count;
        public TaskRt? Owner;
        public long HoldStartNs;
        public readonly List<TaskRt> Waiters = new();
        public long LastGiveNs;
        public bool DeadlockReported;
    }

    sealed class IsrRt
    {
        public required IsrSpec Spec;
        public required IsrStats Stats;
        public int Lane;
        public long NextArrivalNs;
        public bool Pending;
        public long PendingSinceNs;
        public long CostNs;
        public string ActionKind = "";
        public SyncRt? ActionTarget;
    }

    sealed class Exec
    {
        public ExecKind Kind;
        public int Prio;
        public long RemNs;
        public IsrRt? Isr;
        public TaskRt? SwitchTo;
        public long TickTimeNs;
    }

    readonly Scenario _sc;
    readonly DeviceProfile _dev;
    readonly OsConfig _os;
    readonly SimResult _r;
    readonly Random _rng;
    readonly List<TaskRt> _tasks = new();
    readonly List<IsrRt> _isrs = new();
    readonly Dictionary<string, SyncRt> _objs = new(StringComparer.OrdinalIgnoreCase);
    readonly Stack<Exec> _exec = new();
    readonly Plant? _plant;

    long _now;
    long _end;
    TaskRt? _current;
    long _seq;
    long _tickNs;          // 0 = ティックなし(高分解能タイマー)
    long _nextTickNs;
    bool _tickPending;
    long _tickPendingTime;
    long _lastKickNs;
    long _wdtNs;
    long _bootUntilNs = -1;
    bool _halted;
    bool _wasIdle = true;
    readonly List<(FaultSpec F, long At, long Until, bool Started, bool Ended)> _faults = new();

    // 区間をまとめて記録するための作業域
    int _segLane = -1;
    SegKind _segKind;
    int _segPrio;
    long _segStart;

    readonly int _laneTick, _laneSwitch, _laneIdle, _laneSystem;

    public Kernel(Scenario scenario)
    {
        _sc = scenario;
        _dev = DeviceCatalog.Get(scenario.DeviceId);
        _os = scenario.Os;
        _rng = new Random(_os.Seed);
        _plant = Plant.Create(scenario.Plant);
        _r = new SimResult { Scenario = scenario, Device = _dev, Plant = _plant };

        foreach (var o in scenario.Objects)
        {
            var st = new SyncStats { Name = o.Name, Kind = o.Kind };
            _objs[o.Name] = new SyncRt { Spec = o, Stats = st };
            _r.Objects.Add(st);
        }

        for (var i = 0; i < scenario.Tasks.Count; i++)
        {
            var spec = scenario.Tasks[i];
            List<Op> ops;
            try { ops = OpParser.Parse(spec.Body); }
            catch (FormatException ex)
            {
                _r.Warnings.Add($"タスク {spec.Name}: {ex.Message}(この台本は compute 1 に置き換えて実行)");
                ops = new List<Op> { new(OpKind.Compute, "", 1) };
            }
            if (ops.Count == 0) ops.Add(new Op(OpKind.Compute, "", 1));
            foreach (var op in ops.Where(o => o.Target.Length > 0 && !_objs.ContainsKey(o.Target)))
            {
                var kind = op.Kind is OpKind.Lock or OpKind.Unlock ? SyncKind.Mutex
                    : op.Kind is OpKind.Send or OpKind.Receive ? SyncKind.Queue : SyncKind.BinarySemaphore;
                var auto = new SyncSpec { Name = op.Target, Kind = kind, Capacity = kind == SyncKind.Queue ? 8 : 1 };
                var st = new SyncStats { Name = auto.Name, Kind = auto.Kind };
                _objs[auto.Name] = new SyncRt { Spec = auto, Stats = st };
                _r.Objects.Add(st);
                _r.Warnings.Add($"「{op.Target}」が宣言されていないため {Ja(kind)} として自動で作りました。");
            }
            var stats = new TaskStats
            {
                Name = spec.Name, Priority = spec.Priority, PeriodUs = spec.PeriodUs,
                DeadlineUs = spec.EffectiveDeadlineUs, StackBytes = spec.StackBytes, MaxEffPriority = spec.Priority,
            };
            _tasks.Add(new TaskRt { Spec = spec, Ops = ops, OrigOps = ops, Stats = stats, Index = i });
            _r.Tasks.Add(stats);
            _r.Lanes.Add(new LaneInfo(i, spec.Name, LaneKind.Task, spec.Priority));
        }

        // 優先度上限(Ceiling)= そのミューテックスを使うタスクの最高優先度
        foreach (var o in _objs.Values.Where(o => o.Spec.Kind == SyncKind.Mutex))
        {
            o.Stats.Ceiling = _tasks.Where(t => t.Ops.Any(op => op.Kind == OpKind.Lock && Same(op.Target, o.Spec.Name)))
                .Select(t => t.Spec.Priority).DefaultIfEmpty(0).Max();
        }

        var lane = _tasks.Count;
        foreach (var s in scenario.Isrs)
        {
            var st = new IsrStats { Name = s.Name, NvicPriority = s.NvicPriority };
            var rt = new IsrRt
            {
                Spec = s, Stats = st, Lane = lane,
                CostNs = Cyc(s.Kcycles * 1000 + _os.IsrEntryExitCycles),
            };
            var colon = s.Action.IndexOf(':');
            if (colon > 0)
            {
                rt.ActionKind = s.Action[..colon].Trim().ToLowerInvariant();
                var target = s.Action[(colon + 1)..].Trim();
                if (!_objs.TryGetValue(target, out var obj))
                {
                    var kind = rt.ActionKind == "send" ? SyncKind.Queue : SyncKind.BinarySemaphore;
                    var auto = new SyncSpec { Name = target, Kind = kind, Capacity = kind == SyncKind.Queue ? 8 : 1 };
                    var ost = new SyncStats { Name = target, Kind = kind };
                    obj = new SyncRt { Spec = auto, Stats = ost };
                    _objs[target] = obj;
                    _r.Objects.Add(ost);
                    _r.Warnings.Add($"割り込み {s.Name} の通知先「{target}」が宣言されていないため {Ja(kind)} として自動で作りました。");
                }
                rt.ActionTarget = obj;
                if (s.NvicPriority < _os.MaxSyscallPriority)
                    _r.Warnings.Add($"割り込み {s.Name}(NVIC {s.NvicPriority})はカーネル API を呼べる範囲(NVIC {_os.MaxSyscallPriority} 以上の数字)より緊急です。実機の FreeRTOS では configASSERT で止まるか、カーネル内部の整合性が壊れます。");
            }
            _isrs.Add(rt);
            _r.Isrs.Add(st);
            _r.Lanes.Add(new LaneInfo(lane, s.Name, LaneKind.Isr, s.NvicPriority));
            lane++;
        }
        _laneTick = lane++;
        _laneSwitch = lane++;
        _laneIdle = lane++;
        _laneSystem = lane;
        _r.Lanes.Add(new LaneInfo(_laneTick, _os.TickRateHz > 0 ? $"SysTick {_os.TickRateHz}Hz" : "タイマー(ティックなし)", LaneKind.Tick, 255));
        _r.Lanes.Add(new LaneInfo(_laneSwitch, "PendSV 切替", LaneKind.Switch, 256));
        _r.Lanes.Add(new LaneInfo(_laneIdle, "Idle", LaneKind.Idle, 0));
        _r.Lanes.Add(new LaneInfo(_laneSystem, "起動 / 停止", LaneKind.System, -1));

        foreach (var f in scenario.Faults)
            _faults.Add((f, Ms(f.AtMs), Ms(f.AtMs + f.DurationMs), false, false));
    }

    public static SimResult Run(Scenario scenario) => new Kernel(scenario).Run();

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static string Ja(SyncKind k) => k switch
    {
        SyncKind.Mutex => "ミューテックス",
        SyncKind.BinarySemaphore => "2値セマフォ",
        SyncKind.CountingSemaphore => "計数セマフォ",
        _ => "キュー",
    };

    long Cyc(double cycles) => (long)Math.Round(cycles * 1000.0 / _dev.Mhz);
    static long Ms(double ms) => (long)Math.Round(ms * 1_000_000);
    static long Us(double us) => (long)Math.Round(us * 1000);
    static double ToUs(long ns) => ns / 1000.0;
    static double ToMs(long ns) => ns / 1_000_000.0;

    // ------------------------------------------------------------------ 実行

    public SimResult Run()
    {
        _end = Ms(_os.SimMs);
        _tickNs = _os.TickRateHz > 0 ? (long)Math.Round(1e9 / _os.TickRateHz) : 0;
        _wdtNs = _os.WatchdogMs > 0 ? Ms(_os.WatchdogMs) : 0;
        _plant?.Reset();
        Boot(0);

        var guard = 0L;
        while (_now < _end)
        {
            if (++guard > 50_000_000) { _r.Warnings.Add("処理が多すぎるため途中で打ち切りました。"); break; }

            HandleTimedEvents();
            if (_now >= _end) break;

            if (_bootUntilNs > _now)
            {
                RunFor(SegKind.Boot, _laneSystem, -1, Math.Min(_bootUntilNs, _end) - _now, ref _r.Buckets[0]);
                continue;
            }
            if (_bootUntilNs >= 0 && _now >= _bootUntilNs)
            {
                _bootUntilNs = -1;
                StartTasksAfterBoot();
            }
            if (_halted)
            {
                var until = Math.Min(NextEventTime(), _end);
                RunFor(SegKind.Halt, _laneSystem, -1, Math.Max(1, until - _now), ref _r.Buckets[1]);
                continue;
            }

            // 1) 割り込みの受付(入れ子)
            if (TryEnterInterrupt()) continue;

            var top = _exec.Count > 0 ? _exec.Peek() : null;

            // 2) 実行中の割り込み/カーネル処理がなければ、タスクの切替が要るか
            if (top is null)
            {
                var next = Pick();
                if (next != _current)
                {
                    var cost = Cyc(_os.ContextSwitchCycles);
                    if (cost <= 0) { DoSwitch(next); continue; }
                    _exec.Push(new Exec { Kind = ExecKind.Switch, Prio = 256, RemNs = cost, SwitchTo = next });
                    continue;
                }
                if (_current is not null && _current.State == TState.Ready && _current.RemNs == 0)
                {
                    if (StepTaskOps(_current)) continue;
                }
            }

            // 3) 次のできごとまで進める
            var horizon = NextEventTime() - _now;
            if (horizon <= 0) horizon = 1;
            if (top is not null)
            {
                var run = Math.Min(top.RemNs, horizon);
                switch (top.Kind)
                {
                    case ExecKind.Isr:
                        top.Isr!.Stats.RunNs += run;
                        RunFor(SegKind.Isr, top.Isr.Lane, top.Prio, run, ref _r.Buckets[2]);
                        break;
                    case ExecKind.Tick:
                        RunFor(SegKind.Tick, _laneTick, 255, run, ref _r.Buckets[3]);
                        break;
                    default:
                        RunFor(SegKind.Switch, _laneSwitch, 256, run, ref _r.Buckets[4]);
                        break;
                }
                top.RemNs -= run;
                if (top.RemNs <= 0) CompleteExec(_exec.Pop());
            }
            else if (_current is not null && _current.State == TState.Ready)
            {
                var t = _current;
                if (t.JobActive && !t.JobFirstRun) StartJobRun(t);
                var run = Math.Min(t.RemNs, horizon);
                if (run <= 0) run = 1;
                t.Stats.RunNs += run;
                RunFor(SegKind.Task, t.Index, t.EffPrio, run, ref _r.Buckets[5]);
                t.RemNs -= run;
                if (t.RemNs < 0) t.RemNs = 0;
            }
            else
            {
                RunFor(SegKind.Idle, _laneIdle, 0, horizon, ref _r.Buckets[6]);
            }
        }

        FlushSeg();
        Finish();
        return _r;
    }

    // ------------------------------------------------------------------ 起動・再起動

    void Boot(long at)
    {
        _exec.Clear();
        _current = null;
        _halted = false;
        _tickPending = false;
        _bootUntilNs = at == 0 ? 0 : at + Ms(_os.RebootMs);
        foreach (var i in _isrs)
        {
            i.Pending = false;
            i.NextArrivalNs = _bootUntilNs + Us(i.Spec.OffsetUs);
        }
        foreach (var o in _objs.Values)
        {
            o.Count = o.Spec.Kind == SyncKind.Mutex ? 0 : Math.Clamp(o.Spec.Initial, 0, Math.Max(1, o.Spec.Capacity));
            o.Owner = null;
            o.Waiters.Clear();
            o.DeadlockReported = false;
        }
        foreach (var t in _tasks)
        {
            t.State = TState.Delayed;
            t.WakeNs = long.MaxValue;
            t.Ops = t.OrigOps;
            _hangTargets.Remove(t);
            t.Pc = 0; t.RemNs = 0; t.BlockedOn = null; t.Held.Clear();
            t.EffPrio = t.Spec.Priority;
            t.JobActive = false; t.JobFirstRun = false;
            t.CurStack = 0; t.Overflowed = false; t.Corrupted = false; t.CheckedIn = false;
            t.PendingReleaseNs = -1;
            t.DeadlineAbsNs = long.MaxValue;
        }
        _lastKickNs = _bootUntilNs;
        _nextTickNs = _tickNs > 0 ? (_bootUntilNs / _tickNs + 1) * _tickNs : long.MaxValue;
    }

    void StartTasksAfterBoot()
    {
        var baseNs = _now;
        foreach (var t in _tasks)
        {
            if (t.Spec.IsPeriodic)
            {
                t.PeriodNs = Us(t.Spec.PeriodUs);
                var offset = Us(t.Spec.OffsetUs);
                if (_tickNs > 0)
                {
                    var ticks = Math.Max(1, (long)Math.Floor(t.Spec.PeriodUs * 1000 / _tickNs + 1e-9));
                    if (ticks * _tickNs != t.PeriodNs && baseNs == 0)
                        _r.Warnings.Add($"タスク {t.Spec.Name}: 周期 {t.Spec.PeriodUs:0.#}µs はティック({ToUs(_tickNs):0.#}µs)の整数倍でないため {ticks} ティック = {ToUs(ticks * _tickNs):0.#}µs に切り捨てられます(pdMS_TO_TICKS と同じ整数割り算)。");
                    t.PeriodNs = ticks * _tickNs;
                    t.Stats.PeriodUs = ToUs(t.PeriodNs);
                    offset = (long)Math.Ceiling((double)offset / _tickNs) * _tickNs;
                }
                // 起動直後は全タスクが一斉に準備完了になる(臨界時刻)。
                var first = baseNs + offset;
                if (first <= _now)
                {
                    BeginPeriodicJob(t, first);
                    MakeReady(t);
                }
                else
                {
                    t.NextReleaseNs = first;
                    t.State = TState.Delayed;
                    t.WakeNs = first;
                }
            }
            else
            {
                MakeReady(t);
            }
        }
        Log($"起動完了(タスク {_tasks.Count} 個・割り込み {_isrs.Count} 本)");
    }

    void Reset(string why)
    {
        _r.Resets++;
        Mark(_laneSystem, MarkKind.WatchdogReset, why);
        Log($"再起動: {why}");
        if (_current is not null) _current = null;
        Boot(_now);
    }

    // ------------------------------------------------------------------ 時刻で起きるできごと

    void HandleTimedEvents()
    {
        // 故障の開始・終了
        for (var i = 0; i < _faults.Count; i++)
        {
            var (f, at, until, started, ended) = _faults[i];
            if (!started && _now >= at)
            {
                started = true;
                StartFault(f);
            }
            if (started && !ended && _now >= until)
            {
                ended = true;
                if (f.Kind == FaultKind.IsrStorm)
                {
                    var isr = _isrs.FirstOrDefault(x => Same(x.Spec.Name, f.Target));
                    if (isr is not null) isr.NextArrivalNs = Math.Max(_now, isr.NextArrivalNs);
                }
            }
            _faults[i] = (f, at, until, started, ended);
        }

        // ウォッチドッグ
        if (_wdtNs > 0 && _bootUntilNs < _now && _now >= _lastKickNs + _wdtNs)
        {
            Reset($"ウォッチドッグが {_os.WatchdogMs:0.#}ms 蹴られず満了");
            return;
        }
        if (_bootUntilNs > _now) return;

        // 割り込みの到着(停止中は割り込み禁止なので受け付けない)
        foreach (var i in _isrs)
        {
            if (_halted)
            {
                while (i.NextArrivalNs <= _now) i.NextArrivalNs += NextIsrInterval(i, i.NextArrivalNs);
                continue;
            }
            while (i.NextArrivalNs <= _now)
            {
                var arrival = i.NextArrivalNs;
                if (i.Pending)
                {
                    i.Stats.Lost++;
                    if (i.Stats.Lost <= 20) Mark(i.Lane, MarkKind.IsrLost, $"{i.Spec.Name} 取りこぼし(前の要求が未処理)");
                }
                else
                {
                    i.Pending = true;
                    i.PendingSinceNs = arrival;
                }
                i.NextArrivalNs = arrival + NextIsrInterval(i, arrival);
            }
        }

        // ティック
        if (_tickNs > 0)
        {
            while (_nextTickNs <= _now)
            {
                var tickTime = _nextTickNs;
                _nextTickNs += _tickNs;
                if (_tickPending || _halted) { _r.TicksSuppressed++; continue; }
                if (_os.TicklessIdle && IsIdleNow() && !AnyWakeDue(tickTime))
                {
                    _r.TicksSuppressed++;
                    continue;
                }
                _tickPending = true;
                _tickPendingTime = tickTime;
            }
        }
        else
        {
            var due = MinWake();
            if (due <= _now && !_tickPending && !_exec.Any(e => e.Kind == ExecKind.Tick))
            {
                _tickPending = true;
                _tickPendingTime = due;
            }
        }
    }

    long NextIsrInterval(IsrRt i, long arrival)
    {
        var period = i.Spec.PeriodUs;
        var storm = false;
        foreach (var (f, at, until, _, _) in _faults)
        {
            if (f.Kind == FaultKind.IsrStorm && Same(f.Target, i.Spec.Name) && arrival >= at && arrival < until && f.Value > 0)
            {
                period = f.Value;
                storm = true;
            }
        }
        var jitter = i.Spec.JitterUs > 0 && !storm ? (_rng.NextDouble() * 2 - 1) * i.Spec.JitterUs : 0;
        return Math.Max(1000, Us(period + jitter));
    }

    void StartFault(FaultSpec f)
    {
        Mark(_laneSystem, MarkKind.Fault, f.ToString());
        Log($"故障を注入: {f}");
        switch (f.Kind)
        {
            case FaultKind.HangTask:
                var t = FindTask(f.Target);
                if (t is null) break;
                t.Ops = new List<Op>(t.Ops); // この実行の間だけ、本体の先頭に hang を差し込む
                if (t.RemNs > 0 && t.State == TState.Ready) t.RemNs = long.MaxValue / 4;
                else t.Ops.Insert(Math.Min(t.Pc, t.Ops.Count), new Op(OpKind.Hang));
                _hangTargets.Add(t);
                break;
            case FaultKind.StackSpike:
                var s = FindTask(f.Target);
                if (s is not null) s.SpikePending += (int)f.Value;
                break;
            case FaultKind.IsrStorm:
                var isr = _isrs.FirstOrDefault(x => Same(x.Spec.Name, f.Target));
                if (isr is not null) isr.NextArrivalNs = Math.Min(isr.NextArrivalNs, _now);
                break;
        }
    }

    readonly HashSet<TaskRt> _hangTargets = new();

    TaskRt? FindTask(string name) => _tasks.FirstOrDefault(t => Same(t.Spec.Name, name));

    double SlowFactor(TaskRt t)
    {
        var k = 1.0;
        foreach (var (f, at, until, _, _) in _faults)
            if (f.Kind == FaultKind.SlowTask && Same(f.Target, t.Spec.Name) && _now >= at && _now < until && f.Value > 0)
                k *= f.Value;
        return k;
    }

    bool IsIdleNow() => _exec.Count == 0 && (_current is null || _current.State != TState.Ready) && Pick() is null;

    bool AnyWakeDue(long t) => _tasks.Any(x => x.State != TState.Ready && x.WakeNs <= t);

    long MinWake()
    {
        var m = long.MaxValue;
        foreach (var t in _tasks)
            if (t.State != TState.Ready && t.WakeNs < m) m = t.WakeNs;
        return m;
    }

    long NextEventTime()
    {
        var next = _end;
        if (_bootUntilNs > _now) next = Math.Min(next, _bootUntilNs);
        foreach (var i in _isrs) next = Math.Min(next, i.NextArrivalNs);
        if (_tickNs > 0) next = Math.Min(next, _nextTickNs);
        else
        {
            var w = MinWake();
            if (w > _now) next = Math.Min(next, w);
        }
        if (_wdtNs > 0) next = Math.Min(next, _lastKickNs + _wdtNs);
        foreach (var (_, at, until, started, ended) in _faults)
        {
            if (!started) next = Math.Min(next, at);
            else if (!ended) next = Math.Min(next, until);
        }
        if (_exec.Count > 0) next = Math.Min(next, _now + _exec.Peek().RemNs);
        else if (_current is not null && _current.State == TState.Ready && !_halted)
            next = Math.Min(next, _now + Math.Max(1, _current.RemNs));
        return Math.Max(next, _now + 1);
    }

    // ------------------------------------------------------------------ 割り込み

    bool TryEnterInterrupt()
    {
        var top = _exec.Count > 0 ? _exec.Peek() : null;
        var threshold = top is null ? int.MaxValue
            : top.Kind == ExecKind.Isr ? top.Prio
            : _os.MaxSyscallPriority; // カーネル処理中は BASEPRI で MaxSyscall 以下の緊急度を締め出す
        IsrRt? best = null;
        foreach (var i in _isrs)
            if (i.Pending && i.Spec.NvicPriority < threshold && (best is null || i.Spec.NvicPriority < best.Spec.NvicPriority))
                best = i;
        if (best is not null)
        {
            best.Pending = false;
            var lat = ToUs(_now - best.PendingSinceNs);
            best.Stats.Count++;
            if (lat > best.Stats.MaxLatencyUs) best.Stats.MaxLatencyUs = lat;
            _exec.Push(new Exec { Kind = ExecKind.Isr, Prio = best.Spec.NvicPriority, RemNs = Math.Max(1, best.CostNs), Isr = best });
            NoteWake();
            return true;
        }
        if (_tickPending && top is null)
        {
            // SysTick と PendSV はどちらも最低優先度なので、互いに横取りしない
            _tickPending = false;
            var cost = Cyc(_os.TickIsrCycles + _os.IsrEntryExitCycles);
            _exec.Push(new Exec { Kind = ExecKind.Tick, Prio = 255, RemNs = Math.Max(1, cost), TickTimeNs = _tickPendingTime });
            _r.TicksRun++;
            NoteWake();
            return true;
        }
        return false;
    }

    void NoteWake()
    {
        if (_wasIdle) { _r.Wakeups++; _wasIdle = false; }
    }

    void CompleteExec(Exec e)
    {
        switch (e.Kind)
        {
            case ExecKind.Isr:
                var isr = e.Isr!;
                if (isr.ActionTarget is not null)
                {
                    if (isr.Spec.NvicPriority < _os.MaxSyscallPriority && isr.Stats.Count <= 3)
                        Mark(isr.Lane, MarkKind.ApiViolation, $"{isr.Spec.Name}: MaxSyscall より緊急な割り込みから FromISR API を呼んだ");
                    if (isr.ActionKind == "send") SendFrom(null, isr.ActionTarget, isr.Lane);
                    else GiveFrom(null, isr.ActionTarget, isr.Lane);
                }
                break;
            case ExecKind.Tick:
                ProcessWakeups(e.TickTimeNs);
                if (_os.Policy == SchedPolicy.FixedPriority && _os.TimeSlicing && _current is not null && _current.State == TState.Ready
                    && _tasks.Any(t => t != _current && t.State == TState.Ready && t.EffPrio == _current.EffPrio))
                    _current.Seq = ++_seq; // 同じ優先度の後ろへ回る(タイムスライス)
                break;
            case ExecKind.Switch:
                DoSwitch(e.SwitchTo);
                break;
        }
    }

    void ProcessWakeups(long tickTime)
    {
        foreach (var t in _tasks)
        {
            if (t.State == TState.Ready || t.WakeNs > tickTime) continue;
            if (t.State == TState.Delayed)
            {
                if (t.Spec.IsPeriodic && t.Pc == 0 && !t.JobActive) BeginPeriodicJob(t, t.NextReleaseNs);
                t.WakeNs = long.MaxValue;
                MakeReady(t);
            }
            else if (t.State == TState.Blocked && t.BlockedOn is not null)
            {
                // 待ち上限に達した
                var o = t.BlockedOn;
                o.Waiters.Remove(t);
                t.BlockedOn = null;
                t.WakeNs = long.MaxValue;
                t.Stats.Timeouts++;
                Mark(t.Index, MarkKind.Timeout, $"{t.Spec.Name}: {o.Spec.Name} の待ちが時間切れ");
                if (o.Spec.Kind == SyncKind.Mutex) RecomputeOwnerChain(o.Owner);
                if (t.Pc == 0 && !t.Spec.IsPeriodic) t.PendingReleaseNs = _now;
                t.Pc++;
                MakeReady(t);
            }
        }
    }

    // ------------------------------------------------------------------ スケジューラ

    TaskRt? Pick()
    {
        if (_os.Policy == SchedPolicy.Cooperative && _current is not null && _current.State == TState.Ready)
            return _current;
        TaskRt? best = null;
        foreach (var t in _tasks)
        {
            if (t.State != TState.Ready) continue;
            if (best is null || Better(t, best)) best = t;
        }
        return best;
    }

    bool Better(TaskRt a, TaskRt b)
    {
        if (_os.Policy == SchedPolicy.Edf)
        {
            var da = EffDeadline(a); var db = EffDeadline(b);
            if (da != db) return da < db;
        }
        if (a.EffPrio != b.EffPrio) return a.EffPrio > b.EffPrio;
        return a.Seq < b.Seq;
    }

    long EffDeadline(TaskRt t)
    {
        var d = t.JobActive ? t.DeadlineAbsNs : long.MaxValue;
        if (_os.Mutex != MutexProtocol.None)
            foreach (var m in t.Held)
                foreach (var w in m.Waiters)
                    if (w.JobActive && w.DeadlineAbsNs < d) d = w.DeadlineAbsNs;
        return d;
    }

    void MakeReady(TaskRt t)
    {
        t.State = TState.Ready;
        t.Seq = ++_seq;
    }

    void DoSwitch(TaskRt? next)
    {
        var prev = _current;
        if (prev == next) return;
        if (prev is not null)
        {
            if (prev.State == TState.Ready) prev.Stats.Preemptions++;
            if (CheckStackOnSwitchOut(prev)) return;
        }
        _current = next;
        _r.ContextSwitches++;
        if (next is not null && next.Corrupted)
        {
            Mark(next.Index, MarkKind.HardFault, $"{next.Spec.Name}: 保存されていたレジスタ/スタックが壊れていて HardFault");
            Log($"HardFault: {next.Spec.Name} の保存領域が他タスクのスタックあふれで壊されていた");
            Halt();
        }
    }

    bool CheckStackOnSwitchOut(TaskRt t)
    {
        var frame = t.Spec.UsesFpu ? 204 : 68; // 切替で積む文脈(ハード 8 語 + R4〜R11 + EXC_RETURN、FPU 使用時は拡張)
        var inUse = t.CurStack + frame;
        if (inUse > t.Stats.StackPeak) t.Stats.StackPeak = inUse;
        if (inUse > t.Spec.StackBytes && !t.Overflowed) OverflowHappened(t, inUse);
        var detected = _os.StackCheck switch
        {
            1 => inUse > t.Spec.StackBytes,
            2 => t.Overflowed,
            _ => false,
        };
        if (!detected) return false;
        Mark(t.Index, MarkKind.StackDetected, $"{t.Spec.Name}: スタックあふれを検出(方式{_os.StackCheck})→ フック関数で停止");
        Log($"スタックあふれ検出: {t.Spec.Name}(確保 {t.Spec.StackBytes}B、使用 {Math.Max(inUse, t.Stats.StackPeak)}B)");
        Halt();
        return true;
    }

    void OverflowHappened(TaskRt t, int bytes)
    {
        t.Overflowed = true;
        var victim = _tasks.Count > 1 ? _tasks[(t.Index + 1) % _tasks.Count] : null;
        if (victim is not null) victim.Corrupted = true;
        Mark(t.Index, MarkKind.StackOverflow,
            $"{t.Spec.Name}: スタック {bytes}B 使用 > 確保 {t.Spec.StackBytes}B" + (victim is null ? "" : $"(隣の {victim.Spec.Name} の領域を上書き)"));
    }

    void Halt()
    {
        _halted = true;
        _exec.Clear();
        _current = null;
    }

    // ------------------------------------------------------------------ タスクの命令

    /// <summary>計算以外の命令を時間ゼロで処理する。状態が変わったら true(呼び出し側で選び直す)。</summary>
    bool StepTaskOps(TaskRt t)
    {
        for (var guard = 0; guard < 64; guard++)
        {
            if (t.State != TState.Ready || t.RemNs > 0) return true;
            if (t.Pc >= t.Ops.Count)
            {
                CompleteJob(t);
                if (t.State != TState.Ready || Pick() != t) return true;
                continue;
            }
            if (t.JobActive && !t.JobFirstRun) StartJobRun(t);
            var op = t.Ops[t.Pc];
            var api = Math.Max(1, Cyc(_os.KernelApiCycles));
            switch (op.Kind)
            {
                case OpKind.Compute:
                    var cycles = op.Value * 1000 * SlowFactor(t);
                    if (op.Value2 > 0) cycles *= 1 + (_rng.NextDouble() * 2 - 1) * op.Value2;
                    t.RemNs = Math.Max(1, Cyc(cycles));
                    t.Pc++;
                    return false;
                case OpKind.Hang:
                    t.RemNs = long.MaxValue / 4;
                    if (_hangTargets.Contains(t)) { t.Ops.RemoveAt(t.Pc); _hangTargets.Remove(t); }
                    else t.Pc++;
                    Mark(t.Index, MarkKind.Fault, $"{t.Spec.Name}: 無限ループに入った");
                    return false;
                case OpKind.Stack:
                    var bytes = (int)op.Value + t.SpikePending;
                    t.SpikePending = 0;
                    t.CurStack = bytes;
                    if (bytes > t.Stats.StackPeak) t.Stats.StackPeak = bytes;
                    if (bytes > t.Spec.StackBytes && !t.Overflowed) OverflowHappened(t, bytes);
                    t.Pc++;
                    continue;
                case OpKind.Kick:
                    t.Pc++;
                    t.RemNs = api;
                    Kick(t);
                    return false;
                case OpKind.Yield:
                    t.Pc++;
                    t.Seq = ++_seq;
                    t.RemNs = api;
                    return true;
                case OpKind.Delay:
                    t.Pc++;
                    BlockUntil(t, DelayWake(Us(op.Value)));
                    return true;
                case OpKind.Lock:
                    t.RemNs = api;
                    if (LockMutex(t, Obj(op.Target))) { t.Pc++; return true; }
                    t.RemNs = 0;
                    return true;
                case OpKind.Unlock:
                    t.Pc++;
                    t.RemNs = api;
                    UnlockMutex(t, Obj(op.Target));
                    return true;
                case OpKind.Take:
                case OpKind.Receive:
                    {
                        var o = Obj(op.Target);
                        if (o.Count > 0)
                        {
                            o.Count--;
                            if (op.Kind == OpKind.Receive) WakeOneSender(o);
                            if (t.Pc == 0 && !t.Spec.IsPeriodic) BeginEventJob(t, o.LastGiveNs);
                            t.Pc++;
                            t.RemNs = api;
                            return true;
                        }
                        if (op.Value == 0)
                        {
                            t.Stats.Timeouts++;
                            t.Pc++;
                            t.RemNs = api;
                            return true;
                        }
                        Block(t, o, op.Value < 0 ? long.MaxValue : DelayWake(Us(op.Value)));
                        return true;
                    }
                case OpKind.Give:
                    t.Pc++;
                    t.RemNs = api;
                    GiveFrom(t, Obj(op.Target), t.Index);
                    return true;
                case OpKind.Send:
                    {
                        var o = Obj(op.Target);
                        if (o.Waiters.Count > 0 && o.Count == 0 && o.Waiters.Any(w => IsReceiver(w)))
                        {
                            t.Pc++; t.RemNs = api;
                            SendFrom(t, o, t.Index);
                            return true;
                        }
                        if (o.Count < Math.Max(1, o.Spec.Capacity))
                        {
                            t.Pc++; t.RemNs = api;
                            SendFrom(t, o, t.Index);
                            return true;
                        }
                        o.Stats.Full++;
                        if (op.Value == 0)
                        {
                            Mark(t.Index, MarkKind.QueueFull, $"{t.Spec.Name}: {o.Spec.Name} が満杯で送れず");
                            t.Pc++; t.RemNs = api;
                            return true;
                        }
                        Block(t, o, op.Value < 0 ? long.MaxValue : DelayWake(Us(op.Value)));
                        return true;
                    }
            }
            t.Pc++;
        }
        return true;
    }

    bool IsReceiver(TaskRt w) => w.Pc < w.Ops.Count && w.Ops[w.Pc].Kind is OpKind.Receive or OpKind.Take;

    SyncRt Obj(string name) => _objs[name];

    long DelayWake(long ns)
    {
        if (_tickNs <= 0) return _now + Math.Max(1, ns);
        var ticks = Math.Max(1, (long)Math.Ceiling((double)ns / _tickNs));
        var currentTick = _now / _tickNs;
        return (currentTick + ticks) * _tickNs;
    }

    void BlockUntil(TaskRt t, long wake)
    {
        t.State = TState.Delayed;
        t.WakeNs = wake;
    }

    void Block(TaskRt t, SyncRt o, long wake)
    {
        t.State = TState.Blocked;
        t.BlockedOn = o;
        t.BlockStartNs = _now;
        t.WakeNs = wake;
        o.Waiters.Add(t);
    }

    void Kick(TaskRt by)
    {
        // チェックイン方式: 見張り対象(周期がタイムアウトの半分以下の周期タスク)が前回の蹴り以降に
        // 1 回以上仕事を終えていなければ蹴らない。止まったタスクを見逃さないための作り方。
        if (_os.WatchdogCheckin && _tasks.Any(x => x != by && IsWatched(x) && !x.CheckedIn)) return;
        foreach (var x in _tasks) x.CheckedIn = false;
        _lastKickNs = _now;
    }

    bool IsWatched(TaskRt t) => t.Spec.IsPeriodic && _wdtNs > 0 && t.PeriodNs * 2 <= _wdtNs;

    // ------------------------------------------------------------------ 仕事(ジョブ)の区切り

    void BeginPeriodicJob(TaskRt t, long release)
    {
        t.JobActive = true;
        t.JobFirstRun = false;
        t.ReleaseNs = release;
        t.DeadlineAbsNs = release + Us(t.Spec.EffectiveDeadlineUs);
        t.NextReleaseNs = release + t.PeriodNs;
        if (t.Stats.Jobs < 400) Mark(t.Index, MarkKind.Release, "");
    }

    void BeginEventJob(TaskRt t, long cause)
    {
        t.JobActive = true;
        t.JobFirstRun = false;
        t.ReleaseNs = cause > 0 && cause <= _now ? cause : _now;
        t.DeadlineAbsNs = t.Spec.EffectiveDeadlineUs > 0 ? t.ReleaseNs + Us(t.Spec.EffectiveDeadlineUs) : long.MaxValue;
    }

    void StartJobRun(TaskRt t)
    {
        t.JobFirstRun = true;
        var lat = ToUs(_now - t.ReleaseNs);
        if (lat > t.Stats.MaxStartLatencyUs) t.Stats.MaxStartLatencyUs = lat;
        if (lat < t.Stats.MinStartLatencyUs) t.Stats.MinStartLatencyUs = lat;
        // 割り込み起点のタスクはデータが届いた時刻(起こされた時刻)、周期タスクは走り始めた時刻にセンサーを読んだとみなす
        if (t.Spec.Role == ControlRole.Controller) _plant?.OnSample((t.Spec.IsPeriodic ? _now : t.ReleaseNs) / 1e9);
    }

    void CompleteJob(TaskRt t)
    {
        if (t.JobActive)
        {
            var resp = ToUs(_now - t.ReleaseNs);
            t.Stats.Jobs++;
            t.Stats.SumResponseUs += resp;
            if (resp > t.Stats.MaxResponseUs) t.Stats.MaxResponseUs = resp;
            if (t.Stats.ResponsesUs.Count < 20000) t.Stats.ResponsesUs.Add(resp);
            if (_now > t.DeadlineAbsNs)
            {
                t.Stats.Misses++;
                if (t.Stats.Misses <= 200)
                    _r.Marks.Add(new TraceMark(t.DeadlineAbsNs, t.Index, MarkKind.DeadlineMiss, $"{t.Spec.Name}: 締切超過(応答 {resp:0.#}µs)"));
            }
            t.CheckedIn = true;
            if (t.Spec.Role == ControlRole.Controller) _plant?.OnOutput(_now / 1e9);
        }
        t.JobActive = false;
        t.CurStack = 0;
        t.Pc = 0;
        t.DeadlineAbsNs = long.MaxValue;

        if (t.Spec.IsPeriodic)
        {
            var next = t.NextReleaseNs;
            if (next <= _now)
            {
                t.Stats.Overruns++;
                BeginPeriodicJob(t, next); // vTaskDelayUntil は過ぎた時刻なら待たずに戻る
                t.RemNs = Math.Max(1, Cyc(_os.KernelApiCycles));
            }
            else
            {
                BlockUntil(t, next);
            }
        }
        else
        {
            t.RemNs = Math.Max(1, Cyc(_os.KernelApiCycles)); // 先頭へ戻るだけでも時間は進む
        }
    }

    // ------------------------------------------------------------------ セマフォ / キュー

    void GiveFrom(TaskRt? by, SyncRt o, int lane)
    {
        o.Stats.Gives++;
        o.LastGiveNs = _now;
        var w = HighestWaiter(o);
        if (w is not null)
        {
            WakeWaiter(o, w);
            if (w.Pc == 0 && !w.Spec.IsPeriodic) BeginEventJob(w, _now);
            w.Pc++;
            return;
        }
        var cap = o.Spec.Kind == SyncKind.BinarySemaphore ? 1 : Math.Max(1, o.Spec.Capacity);
        if (o.Count >= cap)
        {
            o.Stats.LostGives++;
            if (o.Stats.LostGives <= 20) Mark(lane, MarkKind.Give, $"{o.Spec.Name}: すでに通知済み(重なった通知は 1 回分に潰れる)");
            return;
        }
        o.Count++;
    }

    void SendFrom(TaskRt? by, SyncRt o, int lane)
    {
        o.Stats.Gives++;
        o.LastGiveNs = _now;
        var w = o.Waiters.Where(IsReceiver).OrderByDescending(x => x.EffPrio).ThenBy(x => x.BlockStartNs).FirstOrDefault();
        if (w is not null)
        {
            WakeWaiter(o, w);
            if (w.Pc == 0 && !w.Spec.IsPeriodic) BeginEventJob(w, _now);
            w.Pc++;
            return;
        }
        if (o.Count >= Math.Max(1, o.Spec.Capacity))
        {
            o.Stats.Full++;
            o.Stats.LostGives++;
            if (o.Stats.LostGives <= 20) Mark(lane, MarkKind.QueueFull, $"{o.Spec.Name} が満杯で捨てた");
            return;
        }
        o.Count++;
    }

    void WakeOneSender(SyncRt o)
    {
        var s = o.Waiters.Where(w => !IsReceiver(w)).OrderByDescending(x => x.EffPrio).ThenBy(x => x.BlockStartNs).FirstOrDefault();
        if (s is null) return;
        WakeWaiter(o, s);
        s.Pc++;
        o.Count++;
    }

    TaskRt? HighestWaiter(SyncRt o) =>
        o.Waiters.OrderByDescending(x => x.EffPrio).ThenBy(x => x.BlockStartNs).FirstOrDefault();

    void WakeWaiter(SyncRt o, TaskRt w)
    {
        o.Waiters.Remove(w);
        w.BlockedOn = null;
        w.WakeNs = long.MaxValue;
        MakeReady(w);
    }

    // ------------------------------------------------------------------ ミューテックス

    bool LockMutex(TaskRt t, SyncRt m)
    {
        if (m.Owner is null)
        {
            m.Owner = t;
            m.HoldStartNs = _now;
            t.Held.Add(m);
            if (_os.Mutex == MutexProtocol.Ceiling) Recompute(t);
            if (m.Stats.Gives < 300) Mark(t.Index, MarkKind.Lock, $"{t.Spec.Name}: {m.Spec.Name} を確保");
            m.Stats.Gives++;
            return true;
        }
        Block(t, m, long.MaxValue);
        Mark(t.Index, MarkKind.BlockMutex, $"{t.Spec.Name}: {m.Spec.Name} は {m.Owner.Spec.Name} が使用中で待ち");
        if (Inherits) RecomputeOwnerChain(m.Owner);
        DetectDeadlock(t, m);
        return false;
    }

    void UnlockMutex(TaskRt t, SyncRt m)
    {
        if (m.Owner != t) return;
        var held = ToUs(_now - m.HoldStartNs);
        if (held > m.Stats.MaxHoldUs) m.Stats.MaxHoldUs = held;
        t.Held.Remove(m);
        m.Owner = null;
        if (m.Stats.Gives < 300) Mark(t.Index, MarkKind.Unlock, $"{t.Spec.Name}: {m.Spec.Name} を解放");
        var w = HighestWaiter(m);
        if (w is not null)
        {
            var waited = _now - w.BlockStartNs;
            w.Stats.MutexWaitNs += waited;
            if (ToUs(waited) > w.Stats.MaxMutexWaitUs) w.Stats.MaxMutexWaitUs = ToUs(waited);
            WakeWaiter(m, w);
            m.Owner = w;
            m.HoldStartNs = _now;
            w.Held.Add(m);
            w.Pc++;
            Recompute(w);
        }
        Recompute(t);
    }

    void RecomputeOwnerChain(TaskRt? owner)
    {
        for (var guard = 0; owner is not null && guard < 16; guard++)
        {
            Recompute(owner);
            owner = owner.BlockedOn is { Spec.Kind: SyncKind.Mutex } bm ? bm.Owner : null;
        }
    }

    bool Inherits => _os.Mutex is MutexProtocol.Inheritance or MutexProtocol.InheritanceSimple;

    void Recompute(TaskRt t)
    {
        var eff = t.Spec.Priority;
        foreach (var m in t.Held)
        {
            if (_os.Mutex == MutexProtocol.Ceiling) eff = Math.Max(eff, m.Stats.Ceiling);
            if (Inherits)
                foreach (var w in m.Waiters) eff = Math.Max(eff, w.EffPrio);
        }
        // FreeRTOS の簡略版: まだ別のミューテックスを持っている間は、上げた優先度を下げない
        if (_os.Mutex == MutexProtocol.InheritanceSimple && t.Held.Count > 0 && eff < t.EffPrio) eff = t.EffPrio;
        if (eff == t.EffPrio) return;
        var up = eff > t.EffPrio;
        t.EffPrio = eff;
        if (eff > t.Stats.MaxEffPriority) t.Stats.MaxEffPriority = eff;
        Mark(t.Index, up ? MarkKind.PrioBoost : MarkKind.PrioRestore,
            up ? $"{t.Spec.Name}: 優先度 {t.Spec.Priority}→{eff} に引き上げ" : $"{t.Spec.Name}: 優先度を {eff} に戻す");
    }

    void DetectDeadlock(TaskRt t, SyncRt m)
    {
        var owner = m.Owner;
        var chain = new List<string> { t.Spec.Name };
        for (var guard = 0; owner is not null && guard < 16; guard++)
        {
            chain.Add(owner.Spec.Name);
            if (owner == t)
            {
                if (!m.DeadlockReported)
                {
                    m.DeadlockReported = true;
                    Mark(t.Index, MarkKind.Deadlock, "デッドロック: " + string.Join(" → ", chain));
                    Log("デッドロック(互いに相手のミューテックスを待つ): " + string.Join(" → ", chain));
                }
                return;
            }
            owner = owner.BlockedOn is { Spec.Kind: SyncKind.Mutex } bm ? bm.Owner : null;
        }
    }

    // ------------------------------------------------------------------ 記録

    void RunFor(SegKind kind, int lane, int prio, long ns, ref long bucket)
    {
        if (ns <= 0) return;
        if (_segLane != lane || _segKind != kind || _segPrio != prio)
        {
            FlushSeg();
            _segLane = lane; _segKind = kind; _segPrio = prio; _segStart = _now;
        }
        bucket += ns;
        if (kind == SegKind.Idle) _wasIdle = true;
        _now += ns;
    }

    void FlushSeg()
    {
        if (_segLane >= 0 && _now > _segStart)
            _r.Segs.Add(new TraceSeg(_segStart, _now, _segLane, _segKind, _segPrio));
        _segLane = -1;
    }

    void Mark(int lane, MarkKind kind, string text) => _r.Marks.Add(new TraceMark(_now, lane, kind, text));

    void Log(string text) => _r.Log.Add($"{ToMs(_now),9:0.000} ms  {text}");

    void Finish()
    {
        _r.TotalNs = _now;
        foreach (var t in _tasks)
        {
            if (t.JobActive && t.DeadlineAbsNs < _now)
            {
                t.Stats.Misses++;
                _r.Marks.Add(new TraceMark(t.DeadlineAbsNs, t.Index, MarkKind.DeadlineMiss, $"{t.Spec.Name}: 締切超過(終わらないまま)"));
            }
            if (t.Stats.MinStartLatencyUs == double.MaxValue) t.Stats.MinStartLatencyUs = 0;
        }
        _plant?.AdvanceTo(_now / 1e9);
        _r.Marks.Sort((a, b) => a.TimeNs.CompareTo(b.TimeNs));

        // 消費電流の試算: 動作中=RunMa、アイドル(WFI)=SleepMa、起床ごとに WakeUs だけ動作電流
        if (_r.TotalNs > 0)
        {
            var active = _r.TotalNs - _r.IdleNs;
            var wakeNs = _r.Wakeups * Us(_dev.WakeUs);
            var mAns = active * _dev.RunMa + _r.IdleNs * _dev.SleepMa + wakeNs * (_dev.RunMa - _dev.SleepMa);
            _r.AvgCurrentMa = mAns / _r.TotalNs;
            if (_sc.BatteryMah > 0 && _r.AvgCurrentMa > 0) _r.BatteryHours = _sc.BatteryMah / _r.AvgCurrentMa;
        }
    }
}

