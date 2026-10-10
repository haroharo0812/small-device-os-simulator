using RtosSim.Core;

namespace RtosSim.Tests;

public class OpParserTests
{
    [Fact]
    public void 台本を命令に分解する()
    {
        var ops = OpParser.Parse("take imu_sem; compute 40~10%\nlock spi1; compute 8; unlock spi1 # コメント\ndelay 300; stack 900; kick; yield");
        Assert.Equal(new[] { OpKind.Take, OpKind.Compute, OpKind.Lock, OpKind.Compute, OpKind.Unlock, OpKind.Delay, OpKind.Stack, OpKind.Kick, OpKind.Yield }, ops.Select(o => o.Kind));
        Assert.Equal(40, ops[1].Value);
        Assert.Equal(0.1, ops[1].Value2, 6);
        Assert.Equal(-1, ops[0].Value); // 待ち上限なし
        Assert.Equal("spi1", ops[2].Target);
    }

    [Fact]
    public void 待ち上限とばらつきの別表記()
    {
        var ops = OpParser.Parse("recv q 500; compute 20 15%; send q 0");
        Assert.Equal(500, ops[0].Value);
        Assert.Equal(0.15, ops[1].Value2, 6);
        Assert.Equal(0, ops[2].Value);
    }

    [Theory]
    [InlineData("jump 3")]
    [InlineData("compute abc")]
    [InlineData("lock")]
    [InlineData("compute 10~150%")]
    public void 誤りは位置つきで知らせる(string body)
    {
        var ex = Assert.Throws<FormatException>(() => OpParser.Parse(body));
        Assert.Contains("1 個目", ex.Message);
    }

    [Fact]
    public void 書式化して読み直すと同じ命令になる()
    {
        var src = "take a 100; compute 12.5~20%; lock m; unlock m; give b; send q; recv q 50; delay 300; stack 512; kick; hang; yield";
        var ops = OpParser.Parse(src);
        Assert.Equal(ops, OpParser.Parse(OpParser.Format(ops)));
    }
}

public class SchedulerTests
{
    static Scenario Simple(params TaskSpec[] tasks) => new()
    {
        DeviceId = "stm32h743",
        Os = new OsConfig { TickRateHz = 0, SimMs = 50, ContextSwitchCycles = 0, KernelApiCycles = 1, TickIsrCycles = 1, IsrEntryExitCycles = 0 },
        Tasks = tasks.ToList(),
    };

    [Fact]
    public void 高い優先度のタスクが横取りする()
    {
        // 低: 0µs から 2000µs 分の計算、高: 500µs に起きて 480µs 分
        var sc = Simple(
            new TaskSpec { Name = "low", Priority = 1, PeriodUs = 100000, Body = "compute 960" },
            new TaskSpec { Name = "high", Priority = 2, PeriodUs = 100000, OffsetUs = 500, Body = "compute 230.4" });
        var r = Kernel.Run(sc);
        var high = r.Tasks[1];
        var low = r.Tasks[0];
        Assert.InRange(high.MaxResponseUs, 479, 482);   // 待たずに走る
        Assert.InRange(low.MaxResponseUs, 2470, 2490);  // 横取りされた分だけ延びる
        Assert.Equal(1, low.Preemptions);
    }

    [Fact]
    public void 協調型では横取りしない()
    {
        var sc = Simple(
            new TaskSpec { Name = "low", Priority = 1, PeriodUs = 100000, Body = "compute 960" },
            new TaskSpec { Name = "high", Priority = 2, PeriodUs = 100000, OffsetUs = 500, Body = "compute 230.4" });
        sc.Os.Policy = SchedPolicy.Cooperative;
        var r = Kernel.Run(sc);
        Assert.InRange(r.Tasks[1].MaxStartLatencyUs, 1490, 1510); // low が終わる 2000µs まで待つ
        Assert.Equal(0, r.Tasks[0].Preemptions);
    }

    [Fact]
    public void RMでは間に合わない例がEDFでは間に合う()
    {
        var rm = ScenarioCatalog.Get("rm-edf");
        var r1 = Kernel.Run(rm);
        Assert.True(r1.Tasks[1].Misses > 0);
        Assert.InRange(r1.Tasks[1].MaxResponseUs, 7990, 8100);

        var edf = ScenarioCatalog.Get("rm-edf");
        edf.Os.Policy = SchedPolicy.Edf;
        var r2 = Kernel.Run(edf);
        Assert.Equal(0, r2.TotalMisses);
    }

    [Fact]
    public void ティックで周期が切り捨てられ警告が出る()
    {
        var r = Kernel.Run(ScenarioCatalog.Get("tick-rounding"));
        Assert.Contains(r.Warnings, w => w.Contains("2000µs に切り捨て"));
        Assert.Equal(2000, r.Tasks[0].PeriodUs);
        Assert.Equal(30, r.Tasks[0].Jobs); // 60ms ÷ 2ms
        // 300µs の delay は 1 ティック単位に切り上がる
        Assert.True(r.Tasks[2].MaxResponseUs > 900);
    }

    [Fact]
    public void ティックなしなら指定どおりの周期()
    {
        var sc = ScenarioCatalog.Get("tick-rounding");
        sc.Os.TickRateHz = 0;
        var r = Kernel.Run(sc);
        Assert.Empty(r.Warnings);
        Assert.Equal(24, r.Tasks[0].Jobs); // 60ms ÷ 2.5ms
        Assert.True(r.Tasks[2].MaxResponseUs < 900); // 300µs 待ち+計算+上位タスクの横取り(ティック待ちが無い)
    }

    [Fact]
    public void タイムスライスで同じ優先度が交代する()
    {
        var on = Kernel.Run(ScenarioCatalog.Get("time-slice"));
        var offSc = ScenarioCatalog.Get("time-slice");
        offSc.Os.TimeSlicing = false;
        var off = Kernel.Run(offSc);
        // 交代すると両方とも 2 本分(約10ms)かかり、交代しなければ先の方は 1 本分(約5ms)で終わる
        Assert.True(on.Tasks[0].MaxResponseUs > 9000);
        Assert.True(off.Tasks[0].MaxResponseUs < 5600);
        Assert.True(on.Tasks[0].Preemptions > off.Tasks[0].Preemptions);
    }

    [Fact]
    public void 同じ種と設定なら結果は毎回同じ()
    {
        var a = Kernel.Run(ScenarioCatalog.Get("drone-basic"));
        var b = Kernel.Run(ScenarioCatalog.Get("drone-basic"));
        Assert.Equal(a.ContextSwitches, b.ContextSwitches);
        Assert.Equal(a.Tasks.Select(t => t.MaxResponseUs), b.Tasks.Select(t => t.MaxResponseUs));
        Assert.Equal(a.Segs.Count, b.Segs.Count);
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void すべてのシナリオが例外なく走る(string id)
    {
        var r = Kernel.Run(ScenarioCatalog.Get(id));
        Assert.True(r.TotalNs >= (long)(ScenarioCatalog.Get(id).Os.SimMs * 1_000_000) - 1);
        Assert.NotEmpty(r.Segs);
        Assert.All(r.Segs, s => Assert.True(s.EndNs > s.StartNs));
        // 区間は時間の順に並び、重ならない(CPU は 1 つ)
        for (var i = 1; i < r.Segs.Count; i++) Assert.True(r.Segs[i].StartNs >= r.Segs[i - 1].EndNs);
        var sum = r.BootNs + r.HaltNs + r.IsrNs + r.TickNs + r.SwitchNs + r.TaskNs + r.IdleNs;
        Assert.Equal(r.TotalNs, sum);
    }

    public static IEnumerable<object[]> AllIds() => ScenarioCatalog.All.Select(s => new object[] { s.Id });
}

public class MutexTests
{
    [Fact]
    public void 継承なしだと優先度逆転で待ちが長くなる()
    {
        var none = Kernel.Run(ScenarioCatalog.Get("drone-inversion"));
        var rate = none.Tasks.First(t => t.Name == "rate_ctrl");
        Assert.True(rate.MaxMutexWaitUs > 10000, $"待ち {rate.MaxMutexWaitUs}µs");
        Assert.True(rate.Misses > 0);
        Assert.Equal(1, none.Tasks.First(t => t.Name == "logger").MaxEffPriority);
    }

    [Theory]
    [InlineData(MutexProtocol.InheritanceSimple)]
    [InlineData(MutexProtocol.Inheritance)]
    [InlineData(MutexProtocol.Ceiling)]
    public void 継承や上限があれば待ちは区間の長さで収まる(MutexProtocol p)
    {
        var sc = ScenarioCatalog.Get("drone-inversion");
        sc.Os.Mutex = p;
        var r = Kernel.Run(sc);
        var rate = r.Tasks.First(t => t.Name == "rate_ctrl");
        Assert.True(rate.MaxMutexWaitUs < 2000, $"待ち {rate.MaxMutexWaitUs}µs");
        Assert.Equal(0, rate.Misses);
        Assert.Equal(6, r.Tasks.First(t => t.Name == "logger").MaxEffPriority);
    }

    [Fact]
    public void 優先度逆転は制御を乱す()
    {
        var none = Kernel.Run(ScenarioCatalog.Get("drone-inversion"));
        var sc = ScenarioCatalog.Get("drone-inversion");
        sc.Os.Mutex = MutexProtocol.InheritanceSimple;
        var inh = Kernel.Run(sc);
        Assert.True(none.Plant!.MaxAbsError > 3 * inh.Plant!.MaxAbsError,
            $"継承なし {none.Plant.MaxAbsError:0.000} / あり {inh.Plant.MaxAbsError:0.000}");
    }

    static Scenario TwoMutex(MutexProtocol p) => new()
    {
        DeviceId = "stm32h743",
        Os = new OsConfig { TickRateHz = 0, SimMs = 20, Mutex = p, ContextSwitchCycles = 0, KernelApiCycles = 1, TickIsrCycles = 1, IsrEntryExitCycles = 0 },
        Tasks = new()
        {
            new TaskSpec { Name = "L", Priority = 1, PeriodUs = 100000, Body = "lock a; lock b; compute 100; unlock a; compute 500; unlock b" },
            new TaskSpec { Name = "H", Priority = 3, PeriodUs = 100000, OffsetUs = 50, Body = "lock a; compute 10; unlock a" },
            new TaskSpec { Name = "M", Priority = 2, PeriodUs = 100000, OffsetUs = 300, Body = "compute 10" },
        },
    };

    [Fact]
    public void FreeRTOSの簡略版は全部返すまで優先度を戻さない()
    {
        var simple = Kernel.Run(TwoMutex(MutexProtocol.InheritanceSimple));
        var full = Kernel.Run(TwoMutex(MutexProtocol.Inheritance));
        var mSimple = simple.Tasks.First(t => t.Name == "M");
        var mFull = full.Tasks.First(t => t.Name == "M");
        // 簡略版: L は b を持っている間ずっと優先度 3 → M(2)は L が b を返すまで待つ
        Assert.True(mSimple.MaxStartLatencyUs > 700, $"{mSimple.MaxStartLatencyUs}");
        // 完全版: a を返した時点で L は 1 に戻り、M はすぐ走れる
        Assert.True(mFull.MaxStartLatencyUs < 50, $"{mFull.MaxStartLatencyUs}");
    }

    [Fact]
    public void 確保の順番が逆だとデッドロックし見張りが再起動する()
    {
        var r = Kernel.Run(ScenarioCatalog.Get("deadlock"));
        Assert.Contains(r.Marks, m => m.Kind == MarkKind.Deadlock);
        Assert.True(r.Resets >= 1);

        var sc = ScenarioCatalog.Get("deadlock");
        sc.Os.WatchdogCheckin = false;
        var r2 = Kernel.Run(sc);
        Assert.Equal(0, r2.Resets); // health の kick だけでは止まったタスクに気づかない
        Assert.True(r2.Tasks[0].Jobs < 5);
    }
}

public class FaultTests
{
    [Fact]
    public void スタック検査の方式2はあふれを検出して停止し再起動する()
    {
        var r = Kernel.Run(ScenarioCatalog.Get("stack-overflow"));
        Assert.Contains(r.Marks, m => m.Kind == MarkKind.StackDetected);
        Assert.DoesNotContain(r.Marks, m => m.Kind == MarkKind.HardFault);
        Assert.Equal(1, r.Resets);
        Assert.True(r.HaltNs > 0);
        Assert.True(r.Tasks.First(t => t.Name == "logger").StackPeak > 1024);
    }

    [Fact]
    public void 検査なしだと別のタスクがHardFaultで落ちる()
    {
        var sc = ScenarioCatalog.Get("stack-overflow");
        sc.Os.StackCheck = 0;
        var r = Kernel.Run(sc);
        Assert.DoesNotContain(r.Marks, m => m.Kind == MarkKind.StackDetected);
        var hf = Assert.Single(r.Marks, m => m.Kind == MarkKind.HardFault);
        Assert.StartsWith("health", hf.Text); // logger の隣のタスク
    }

    [Fact]
    public void 無限ループはウォッチドッグが再起動で止める()
    {
        var r = Kernel.Run(ScenarioCatalog.Get("watchdog-hang"));
        Assert.Equal(1, r.Resets);
        Assert.Contains(r.Log, l => l.Contains("ウォッチドッグ"));

        var sc = ScenarioCatalog.Get("watchdog-hang");
        sc.Os.WatchdogMs = 0;
        var r2 = Kernel.Run(sc);
        Assert.Equal(0, r2.Resets);
        // 無限ループより低い logger は 0.7 秒以降まったく動けない(約 70 回で止まる)
        Assert.InRange(r2.Tasks.First(t => t.Name == "logger").Jobs, 60, 75);
    }

    [Fact]
    public void 割り込み嵐で取りこぼしと再起動が起きる()
    {
        var r = Kernel.Run(ScenarioCatalog.Get("car-storm"));
        Assert.True(r.Isrs[0].Lost > 0);
        Assert.True(r.Resets >= 1);
        Assert.True((double)r.IsrNs / r.TotalNs > 0.1);
        var basic = Kernel.Run(ScenarioCatalog.Get("car-basic"));
        Assert.Equal(0, basic.Resets);
        Assert.True(r.Tasks[0].MaxResponseUs > 3 * basic.Tasks[0].MaxResponseUs);
    }

    [Fact]
    public void 緊急すぎる割り込みからのAPI呼び出しは警告する()
    {
        var sc = ScenarioCatalog.Get("drone-basic");
        sc.Isrs[0].NvicPriority = 2;
        var r = Kernel.Run(sc);
        Assert.Contains(r.Warnings, w => w.Contains("configASSERT"));
        Assert.Contains(r.Marks, m => m.Kind == MarkKind.ApiViolation);
    }

    [Fact]
    public void 過負荷では低い優先度から締切を落とす()
    {
        var r = Kernel.Run(ScenarioCatalog.Get("drone-slow"));
        Assert.Equal(0, r.Tasks.First(t => t.Name == "rate_ctrl").Misses);
        Assert.Equal(0, r.Tasks.First(t => t.Name == "attitude").Misses);
        Assert.True(r.Tasks.First(t => t.Name == "logger").Misses > 50);
        Assert.True(r.CpuLoad > 0.95);
    }
}

public class PowerAndPlantTests
{
    [Fact]
    public void ティックレスアイドルは起床と電流を大きく減らす()
    {
        var tick = Kernel.Run(ScenarioCatalog.Get("sensor-tick"));
        var less = Kernel.Run(ScenarioCatalog.Get("sensor-tickless"));
        Assert.True(tick.Wakeups > 9000);
        Assert.True(less.Wakeups < 100);
        Assert.True(less.AvgCurrentMa < tick.AvgCurrentMa / 5);
        Assert.True(less.BatteryHours > tick.BatteryHours * 5);
        // 仕事の結果は同じ
        Assert.Equal(tick.Tasks.Select(t => t.Jobs), less.Tasks.Select(t => t.Jobs));
    }

    [Fact]
    public void 基本構成ではドローンは安定して追従する()
    {
        var r = Kernel.Run(ScenarioCatalog.Get("drone-basic"));
        Assert.Null(r.Plant!.FailedAtMs);
        Assert.True(r.Plant.MaxAbsError < 0.05);
        Assert.Equal(800, r.Plant.Updates); // 400Hz × 2 秒
        Assert.True(r.Plant.LatenciesUs.Max() < 200);
    }

    [Fact]
    public void 協調型では制御の遅れが伸びる()
    {
        var pre = Kernel.Run(ScenarioCatalog.Get("drone-basic"));
        var coop = Kernel.Run(ScenarioCatalog.Get("drone-coop"));
        Assert.True(coop.Plant!.LatenciesUs.Max() > 10 * pre.Plant!.LatenciesUs.Max());
        Assert.True(coop.Tasks[0].MaxResponseUs > 1000);
    }

    [Fact]
    public void 制御を止めるとドローンは傾き続ける()
    {
        // 制御タスクが一度も出力しない = 指令ゼロのまま。突風で傾いたまま戻らない
        var p = new DroneRollPlant();
        p.Reset();
        p.AdvanceTo(2.0);
        Assert.True(p.MaxAbsError > 0.3);
    }
}
