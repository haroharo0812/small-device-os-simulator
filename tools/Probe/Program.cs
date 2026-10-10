using RtosSim.Core;
// 開発用: 全シナリオを実行して要点を表示する(引数でシナリオIDと上書き設定を指定できる)
if (args.Length > 0 && args[0] == "heapcheck")
{
    foreach (var sch in Enum.GetValues<HeapScheme>())
    {
        var st = HeapLab.Run(sch, HeapWorkload.MixedLifetime);
        Console.WriteLine($"{sch}: steps {st.Count} fail {st.Count(x => !x.Ok)} " + string.Join(",", st.Where(x => !x.Ok).Take(5).Select(x => $"{x.Action}/free{x.FreeBytes}/lg{x.LargestFree}")));
    }
    return;
}
var ids = args.Length > 0 ? args[0].Split(',') : ScenarioCatalog.All.Select(s => s.Id).ToArray();
foreach (var id in ids)
{
    var sc = ScenarioCatalog.Get(id);
    foreach (var kv in args.Skip(1))
    {
        var p = kv.Split('=');
        switch (p[0])
        {
            case "mutex": sc.Os.Mutex = Enum.Parse<MutexProtocol>(p[1]); break;
            case "policy": sc.Os.Policy = Enum.Parse<SchedPolicy>(p[1]); break;
            case "device": sc.DeviceId = p[1]; break;
            case "tick": sc.Os.TickRateHz = int.Parse(p[1]); break;
            case "stack": sc.Os.StackCheck = int.Parse(p[1]); break;
            case "wdt": sc.Os.WatchdogMs = double.Parse(p[1]); break;
            case "checkin": sc.Os.WatchdogCheckin = bool.Parse(p[1]); break;
            case "slice": sc.Os.TimeSlicing = bool.Parse(p[1]); break;
            case "offset": sc.Tasks.First(t => t.Name == p[1].Split(':')[0]).OffsetUs = double.Parse(p[1].Split(':')[1]); break;
        }
    }
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var r = Kernel.Run(sc);
    Console.WriteLine($"=== {sc.Id} {sc.Title}  ({sw.ElapsedMilliseconds}ms, segs {r.Segs.Count}, marks {r.Marks.Count})");
    Console.WriteLine($" CPU {r.CpuLoad:P1} kernel {r.KernelShare:P2} isr {(double)r.IsrNs / r.TotalNs:P1} cs {r.ContextSwitches} ticks {r.TicksRun}/{r.TicksSuppressed} wake {r.Wakeups} resets {r.Resets} halt {r.HaltNs / 1e6:0.0}ms avgI {r.AvgCurrentMa:0.0000}mA batt {r.BatteryHours / 24:0.0}days");
    foreach (var t in r.Tasks)
        Console.WriteLine($"  {t.Name,-14} P{t.Priority}->{t.MaxEffPriority} jobs {t.Jobs,6} miss {t.Misses,4} ovr {t.Overruns,3} Rmax {t.MaxResponseUs,9:0.0} Ravg {t.AvgResponseUs,8:0.0} startJit {t.StartJitterUs,8:0.0} mtxWait {t.MaxMutexWaitUs,8:0.0} stack {t.StackPeak}/{t.StackBytes} pre {t.Preemptions}");
    foreach (var i in r.Isrs) Console.WriteLine($"  [ISR] {i.Name,-14} n {i.Count} lost {i.Lost} maxLat {i.MaxLatencyUs:0.00}");
    if (r.Plant is { } pl) Console.WriteLine($"  plant {pl.Name}: maxErr {pl.MaxAbsError:0.000} rms {pl.RmsError:0.0000} failed {pl.FailedAtMs} updates {pl.Updates} maxLat {(pl.LatenciesUs.Count > 0 ? pl.LatenciesUs.Max() : 0):0}us");
    foreach (var w in r.Warnings) Console.WriteLine("  ! " + w);
    foreach (var l in r.Log.Take(8)) Console.WriteLine("  > " + l);
}
