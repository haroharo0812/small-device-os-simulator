using RtosSim.Core;

namespace RtosSim.Tests;

public class AnalysisTests
{
    [Theory]
    [InlineData(1, 1.0)]
    [InlineData(2, 0.8284)]
    [InlineData(3, 0.7798)]
    [InlineData(4, 0.7568)]
    [InlineData(5, 0.7435)]
    public void LiuLaylandの上限(int n, double expected) => Assert.Equal(expected, Analyzer.LiuLayland(n), 4);

    [Fact]
    public void 応答時間解析は教科書どおり収束する()
    {
        // C2=4, T1=5, C1=2 → R = 4 → 6 → 8 → 8
        Assert.Equal(8, Analyzer.ResponseTime(4, 0, new[] { (2.0, 5.0) }, 100)!.Value, 6);
        // 過負荷なら発散(null)
        Assert.Null(Analyzer.ResponseTime(4, 0, new[] { (3.0, 5.0), (2.0, 4.0) }, 100));
    }

    [Fact]
    public void RMの例はτ2が締切超過と判定される()
    {
        var rep = Analyzer.Analyze(ScenarioCatalog.Get("rm-edf"));
        var t2 = rep.Rows.First(r => r.Name == "τ2");
        Assert.StartsWith("×", t2.Verdict);
        Assert.InRange(t2.ResponseUs!.Value, 8000, 8010);
        Assert.InRange(rep.TotalUtilization, 0.97, 0.98);
        Assert.StartsWith("○", rep.Rows.First(r => r.Name == "τ1").Verdict);
    }

    [Fact]
    public void EDFは使用率で判定する()
    {
        var sc = ScenarioCatalog.Get("rm-edf");
        sc.Os.Policy = SchedPolicy.Edf;
        var rep = Analyzer.Analyze(sc);
        Assert.All(rep.Rows, r => Assert.StartsWith("○", r.Verdict));
    }

    [Fact]
    public void 基本構成は全部間に合い解析は実測以上になる()
    {
        var sc = ScenarioCatalog.Get("drone-basic");
        var rep = Analyzer.Analyze(sc);
        var sim = Kernel.Run(sc);
        foreach (var row in rep.Rows)
        {
            Assert.StartsWith("○", row.Verdict);
            var measured = sim.Tasks.First(t => t.Name == row.Name).MaxResponseUs;
            Assert.True(row.ResponseUs >= measured * 0.98, $"{row.Name}: 解析 {row.ResponseUs:0} < 実測 {measured:0}");
        }
    }

    [Fact]
    public void 継承なしの逆転は上限なしと判定し継承ありは有限()
    {
        var sc = ScenarioCatalog.Get("drone-inversion");
        var none = Analyzer.Analyze(sc).Rows.First(r => r.Name == "rate_ctrl");
        Assert.True(none.BlockingUnbounded);
        Assert.Equal("× 上限なし", none.Verdict);

        sc.Os.Mutex = MutexProtocol.InheritanceSimple;
        var inh = Analyzer.Analyze(sc).Rows.First(r => r.Name == "rate_ctrl");
        Assert.False(inh.BlockingUnbounded);
        Assert.InRange(inh.BlockingUs, 1400, 1700); // logger の区間 720k サイクル÷480MHz×1.1
    }

    [Fact]
    public void イベント駆動は起こす側の周期を使う()
    {
        var rep = Analyzer.Analyze(ScenarioCatalog.Get("drone-basic"));
        Assert.Equal(2500, rep.Rows.First(r => r.Name == "rate_ctrl").TUs);
        Assert.Equal(6667, rep.Rows.First(r => r.Name == "rc_input").TUs);
    }
}

public class HeapTests
{
    [Fact]
    public void heap1は解放できない()
    {
        var h = new HeapSim(HeapScheme.Heap1, 1024);
        Assert.True(h.Alloc(100, 1));
        Assert.False(h.Free(1));
        Assert.Equal(1024 - 104, h.FreeBytes);
    }

    [Fact]
    public void heap2は隣を結合せずheap4は結合する()
    {
        foreach (var scheme in new[] { HeapScheme.Heap2, HeapScheme.Heap4 })
        {
            var h = new HeapSim(scheme, 4096);
            for (var i = 1; i <= 8; i++) Assert.True(h.Alloc(500, i)); // 508→512 バイト × 8 = 4096 でちょうど満杯
            for (var i = 1; i <= 8; i++) Assert.True(h.Free(i));
            if (scheme == HeapScheme.Heap4)
            {
                Assert.Single(h.Blocks);
                Assert.Equal(4096 - HeapSim.Header, h.LargestFree);
            }
            else
            {
                Assert.Equal(8, h.Blocks.Count);
                Assert.False(h.Alloc(1500, 9)); // 合計は空いているのに大きな塊が無い
            }
        }
    }

    [Fact]
    public void heap2は最適適合heap4は最初適合()
    {
        // 空き: [1000] [使用] [200] [使用] [残り]  → 150 を確保
        HeapSim Prep(HeapScheme s)
        {
            var h = new HeapSim(s, 4096);
            h.Alloc(1000, 1); h.Alloc(64, 2); h.Alloc(200, 3); h.Alloc(64, 4);
            h.Free(1); h.Free(3);
            h.Alloc(150, 5);
            return h;
        }
        var best = Prep(HeapScheme.Heap2).Blocks.First(b => b.Id == 5);
        var first = Prep(HeapScheme.Heap4).Blocks.First(b => b.Id == 5);
        Assert.True(best.Offset > 1000); // 200 の空きに入る
        Assert.Equal(0, first.Offset);   // 先頭の 1000 の空きに入る
    }

    [Fact]
    public void heap5は領域をまたいで結合しない()
    {
        var h = new HeapSim(HeapScheme.Heap5, 10000);
        Assert.Equal(2, h.Blocks.Count);
        Assert.True(h.Alloc(100, 1));
        Assert.True(h.Free(1));
        Assert.Equal(2, h.Blocks.Count);
        Assert.False(h.Alloc(7000, 2)); // 合計 10000 でも 1 領域は 6000
    }

    [Fact]
    public void プールは箱より大きいものを断る()
    {
        var h = new HeapSim(HeapScheme.Pool, 2048, 256);
        Assert.Equal(8, h.Blocks.Count);
        Assert.False(h.Alloc(300, 1));
        Assert.True(h.Alloc(10, 2));
        Assert.Equal(256, h.LargestFree);
    }

    [Fact]
    public void 寿命が混ざると空きは足りても大きな確保が失敗する()
    {
        // heap_2: 失敗した時点で空きの合計は 3000 バイトよりずっと多い = 量ではなく細切れが原因
        var h2 = HeapLab.Run(HeapScheme.Heap2, HeapWorkload.MixedLifetime);
        Assert.Contains(h2, s => !s.Ok && s.Action.Contains("3000") && s.FreeBytes > 10000 && s.LargestFree < 3000);
        // heap_4: 解放時に隣と結合するので同じ手順で失敗しない
        Assert.All(HeapLab.Run(HeapScheme.Heap4, HeapWorkload.MixedLifetime), s => Assert.True(s.Ok));
        var startup = HeapLab.Run(HeapScheme.Heap1, HeapWorkload.StartupOnly);
        Assert.All(startup, s => Assert.True(s.Ok));
        var pool = HeapLab.Run(HeapScheme.Pool, HeapWorkload.SameSize, poolBlock: 128);
        Assert.All(pool.Where(s => s.Action.StartsWith("確保")), s => Assert.True(s.Ok));
    }
}

public class ContextSwitchTests
{
    [Fact]
    public void 例外の入口で8語を下位からR0の順に積む()
    {
        var steps = ContextSwitchDemo.Build(fpu: false);
        var s1 = steps[1].State;
        Assert.Equal(ContextSwitchDemo.ExcReturnThreadPsp, s1.Lr);
        Assert.True(s1.Handler);
        var psp = s1.Psp;
        Assert.Equal(ContextSwitchDemo.StackTopA - 0x40 - 32, psp);
        Assert.Equal(0xA0000000u, s1.Memory[psp].Value);              // R0
        Assert.Equal(0xA000000Cu, s1.Memory[psp + 16].Value);         // R12
        Assert.Equal(ContextSwitchDemo.TaskAPc, s1.Memory[psp + 24].Value); // PC
        Assert.Equal(0x01000000u, s1.Memory[psp + 28].Value);         // xPSR
    }

    [Fact]
    public void 切替後はBのレジスタとPCで再開しスタックは元の位置に戻る()
    {
        foreach (var fpu in new[] { false, true })
        {
            var last = ContextSwitchDemo.Build(fpu).Last().State;
            Assert.False(last.Handler);
            Assert.Equal("B", last.Current);
            Assert.Equal(ContextSwitchDemo.TaskBPc, last.Pc);
            Assert.Equal(0xB0000004u, last.R[4]);
            Assert.Equal(0xB0000000u, last.R[0]);
            Assert.Equal(ContextSwitchDemo.StackTopB - 0x40, last.Psp);
        }
    }

    [Fact]
    public void FPUを使うと拡張フレーム26語とEXC_RETURN_ED()
    {
        var steps = ContextSwitchDemo.Build(fpu: true);
        var s1 = steps[1].State;
        Assert.Equal(ContextSwitchDemo.ExcReturnThreadPspFpu, s1.Lr);
        Assert.Equal(ContextSwitchDemo.StackTopA - 0x40 - 26 * 4, s1.Psp);
        Assert.True(s1.Lspact);
        Assert.False(steps[4].State.Lspact); // FPU 命令で遅延退避が実行された
        // A の TCB に記録された位置: 26 語 + R4〜R11 + EXC_RETURN + S16〜S31
        Assert.Equal(ContextSwitchDemo.StackTopA - 0x40 - (26 + 9 + 16) * 4, steps[5].State.TcbATop);
    }

    [Fact]
    public void サイクル数の目安は入口12とテイルチェイン6()
    {
        var steps = ContextSwitchDemo.Build(false);
        Assert.Equal(12, steps[1].Cycles);
        Assert.Equal(6, steps[3].Cycles);
        Assert.Equal(12, steps[^1].Cycles);
    }
}

public class BootAndCodeTests
{
    [Fact]
    public void 起動はSystemInitの後にdataを複写する()
    {
        var plan = BootPlanner.Plan(ScenarioCatalog.Get("drone-basic"), false);
        var names = plan.Boot.Select(b => b.Name).ToList();
        Assert.True(names.IndexOf("SystemInit") < names.IndexOf(".data を複写"));
        Assert.True(names.IndexOf(".data を複写") < names.IndexOf(".bss をゼロ埋め"));
        Assert.Equal(0, plan.HeapBytes % 1024);
        Assert.Contains("ORIGIN = 0x08000000", plan.LinkerScript);
        Assert.Contains("ORIGIN = 0x24000000", plan.LinkerScript);
    }

    [Fact]
    public void ブートローダーありは署名検証が加わり配置がずれる()
    {
        var sc = ScenarioCatalog.Get("car-basic");
        var with = BootPlanner.Plan(sc, true);
        var without = BootPlanner.Plan(sc, false);
        Assert.Contains(with.Boot, b => b.Name.Contains("署名"));
        Assert.True(with.BootUs > without.BootUs);
        Assert.Contains("ORIGIN = 0x10010200, LENGTH = 0x1EFE00", with.LinkerScript); // 2MB − 64KB − 0x200
        Assert.Contains(without.Warnings, w => w.Contains("外付け"));
    }

    [Fact]
    public void FreeRTOSの設定と骨組みを生成する()
    {
        var sc = ScenarioCatalog.Get("drone-basic");
        var files = CodeGenerator.Generate(sc);
        var cfg = files.First(f => f.FileName == "FreeRTOSConfig.h").Content;
        var main = files.First(f => f.FileName == "main_freertos.c").Content;
        Assert.Contains("#define configUSE_PREEMPTION                    1", cfg);
        Assert.Contains("#define configTICK_RATE_HZ                      ( 1000 )", cfg);
        Assert.Contains("configLIBRARY_MAX_SYSCALL_INTERRUPT_PRIORITY 5", cfg);
        Assert.Contains("xSemaphoreGiveFromISR(imu_sem, &woken);", main);
        Assert.Contains("vTaskDelayUntil(&last, period);", main);
        Assert.Contains("xTaskCreate(rate_ctrl_task, \"rate_ctrl\", 256 /* 語 = 1024B */, NULL, 6, NULL);", main);
        Assert.Contains("const TickType_t period = 4;", main); // attitude 4000µs
        // C の識別子は英数字だけ
        Assert.DoesNotMatch("void [^\\x00-\\x7F]", main);
    }

    [Fact]
    public void 協調型とEDFは設定に反映される()
    {
        var coop = ScenarioCatalog.Get("drone-coop");
        Assert.Contains("#define configUSE_PREEMPTION                    0", CodeGenerator.Generate(coop)[0].Content);
        var edf = ScenarioCatalog.Get("rm-edf");
        edf.Os.Policy = SchedPolicy.Edf;
        var files = CodeGenerator.Generate(edf);
        Assert.Contains("CONFIG_SCHED_DEADLINE=y", files.First(f => f.FileName == "prj.conf").Content);
        Assert.Contains("FreeRTOS に EDF は無い", files[0].Content);
        Assert.Contains("K_THREAD_DEFINE(", files.First(f => f.FileName == "main_zephyr.c").Content);
    }

    [Fact]
    public void 識別子の変換()
    {
        Assert.Equal("rate_ctrl", CodeGenerator.Ident("rate_ctrl", "x"));
        Assert.Equal("imu", CodeGenerator.Ident("IMU データ準備", "irq3"));
        Assert.Equal("irq3", CodeGenerator.Ident("受信機", "irq3"));
        Assert.Equal("_1abc", CodeGenerator.Ident("1abc", "x"));
    }
}

public class KnowledgeTests
{
    [Fact]
    public void 調査メモのリンクはすべて新しいタブで開く()
    {
        var html = ResearchDoc.Html();
        var anchors = System.Text.RegularExpressions.Regex.Matches(html, "<a [^>]*>");
        Assert.True(anchors.Count >= Knowledge.Sources.Count);
        Assert.All(anchors, a => Assert.Contains("target=\"_blank\" rel=\"noopener\"", a.Value));
        Assert.Contains("仮定の一覧", html);
        foreach (var sc in ScenarioCatalog.All) Assert.Contains(System.Net.WebUtility.HtmlEncode(sc.Title), html);
    }

    [Fact]
    public void 出典はすべてhttpsで重複しない()
    {
        Assert.All(Knowledge.Sources, s => Assert.StartsWith("https://", s.Url));
        Assert.All(Knowledge.Oses.Concat(Knowledge.Autopilots), o => Assert.StartsWith("https://", o.Url));
        Assert.Equal(Knowledge.Sources.Count, Knowledge.Sources.Select(s => s.Topic).Distinct().Count());
    }

    [Fact]
    public void 端末の表は公開値と一致する()
    {
        var f405 = DeviceCatalog.Get("stm32f405");
        Assert.Equal(168, f405.Mhz);
        Assert.Equal(192, f405.RamKb);
        Assert.Equal(480, DeviceCatalog.Get("stm32h743").Mhz);
        Assert.Equal(264, DeviceCatalog.Get("rp2040").RamKb);
        Assert.Equal(3.3, DeviceCatalog.Get("nrf52840").RunMa, 1);
    }
}
