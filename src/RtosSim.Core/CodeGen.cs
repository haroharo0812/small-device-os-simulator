using System.Text;
using System.Text.RegularExpressions;

namespace RtosSim.Core;

public sealed record GeneratedFile(string FileName, string Title, string Content);

/// <summary>
/// シミュレーションした構成から、実機開発の叩き台になるソースを書き出す(FreeRTOS 版と Zephyr 版)。
/// 中身の処理は「ここに処理を書く」場所の印だけで、ビルドは未確認。API 名・設定名は公式資料の名前に合わせている。
/// </summary>
public static class CodeGenerator
{
    public static List<GeneratedFile> Generate(Scenario sc)
    {
        var files = new List<GeneratedFile>
        {
            new("FreeRTOSConfig.h", "FreeRTOS 設定", FreeRtosConfig(sc)),
            new("main_freertos.c", "FreeRTOS のタスク骨組み", FreeRtosMain(sc)),
            new("prj.conf", "Zephyr 設定", ZephyrConf(sc)),
            new("main_zephyr.c", "Zephyr のスレッド骨組み", ZephyrMain(sc)),
            new("linker_sketch.ld", "リンカースクリプトの叩き台", BootPlanner.Plan(sc, false).LinkerScript),
        };
        return files;
    }

    public static string Ident(string name, string fallback)
    {
        var s = Regex.Replace(name, "[^A-Za-z0-9_]", "_").Trim('_');
        if (s.Length == 0 || !s.Any(char.IsLetter)) s = fallback;
        if (char.IsDigit(s[0])) s = "_" + s;
        return s.ToLowerInvariant();
    }

    static List<Op> SafeOps(TaskSpec t)
    {
        try { return OpParser.Parse(t.Body); } catch (FormatException) { return new List<Op>(); }
    }

    static List<SyncSpec> AllObjects(Scenario sc)
    {
        var list = sc.Objects.Select(o => o.Clone()).ToList();
        void Ensure(string name, SyncKind kind)
        {
            if (!list.Any(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)))
                list.Add(new SyncSpec { Name = name, Kind = kind, Capacity = kind == SyncKind.Queue ? 8 : 1 });
        }
        foreach (var t in sc.Tasks)
            foreach (var op in SafeOps(t).Where(o => o.Target.Length > 0))
                Ensure(op.Target, op.Kind is OpKind.Lock or OpKind.Unlock ? SyncKind.Mutex : op.Kind is OpKind.Send or OpKind.Receive ? SyncKind.Queue : SyncKind.BinarySemaphore);
        foreach (var i in sc.Isrs.Where(i => i.Action.Contains(':')))
        {
            var kind = i.Action.StartsWith("send", StringComparison.OrdinalIgnoreCase) ? SyncKind.Queue : SyncKind.BinarySemaphore;
            Ensure(i.Action[(i.Action.IndexOf(':') + 1)..].Trim(), kind);
        }
        return list;
    }

    // ------------------------------------------------------------------ FreeRTOS

    static string FreeRtosConfig(Scenario sc)
    {
        var d = DeviceCatalog.Get(sc.DeviceId);
        var os = sc.Os;
        var plan = BootPlanner.Plan(sc, false);
        var maxPrio = sc.Tasks.Select(t => t.Priority).DefaultIfEmpty(1).Max() + 2;
        var tick = os.TickRateHz > 0 ? os.TickRateHz : 1000;
        var sb = new StringBuilder();
        sb.AppendLine($"/* FreeRTOSConfig.h — 「{sc.Title}」の設定から生成した叩き台(未ビルド) */");
        sb.AppendLine($"/* 対象: {d.Name} {d.Core} {d.Mhz:0}MHz */");
        sb.AppendLine("#ifndef FREERTOS_CONFIG_H");
        sb.AppendLine("#define FREERTOS_CONFIG_H");
        sb.AppendLine();
        sb.AppendLine($"#define configCPU_CLOCK_HZ                      ( {d.Mhz * 1_000_000:0}UL )");
        sb.AppendLine($"#define configTICK_RATE_HZ                      ( {tick} )");
        if (os.TickRateHz == 0)
            sb.AppendLine("/* シミュレーターの「ティックなし」は FreeRTOS には無い。近いのは下のティックレス・アイドル(待ちはティック単位のまま) */");
        sb.AppendLine($"#define configUSE_PREEMPTION                    {(os.Policy == SchedPolicy.Cooperative ? 0 : 1)}");
        sb.AppendLine($"#define configUSE_TIME_SLICING                  {(os.TimeSlicing ? 1 : 0)}");
        sb.AppendLine($"#define configUSE_TICKLESS_IDLE                 {(os.TicklessIdle || os.TickRateHz == 0 ? 1 : 0)}");
        if (os.Policy == SchedPolicy.Edf)
            sb.AppendLine("/* 注意: FreeRTOS に EDF は無い。締切の近い順に優先度を付け直すか、Zephyr の CONFIG_SCHED_DEADLINE を検討 */");
        sb.AppendLine($"#define configMAX_PRIORITIES                    ( {maxPrio} )");
        sb.AppendLine("#define configMINIMAL_STACK_SIZE                ( 128 )   /* 単位は語(4 バイト)。バイトではない */");
        sb.AppendLine($"#define configTOTAL_HEAP_SIZE                   ( {plan.HeapBytes} )   /* heap_4.c を使う想定 */");
        sb.AppendLine($"#define configUSE_MUTEXES                       {(sc.Objects.Any(o => o.Kind == SyncKind.Mutex) || sc.Tasks.Any(t => t.Body.Contains("lock")) ? 1 : 0)}");
        sb.AppendLine("#define configUSE_COUNTING_SEMAPHORES           1");
        sb.AppendLine("#define configUSE_TASK_NOTIFICATIONS            1   /* 1 対 1 の通知はセマフォより軽い */");
        if (os.Mutex == MutexProtocol.None)
            sb.AppendLine("/* 注意: シミュレーターでは「継承なし」。FreeRTOS のミューテックスは常に優先度継承する。継承させたくない通知には 2 値セマフォを使う */");
        if (os.Mutex == MutexProtocol.Ceiling)
            sb.AppendLine("/* 注意: FreeRTOS に優先度上限(Ceiling)は無い。区間の前後で vTaskPrioritySet により上げ下げするなどで代用 */");
        if (os.Mutex == MutexProtocol.Inheritance)
            sb.AppendLine("/* 注意: FreeRTOS の継承は簡略版(持っている全ミューテックスを返すまで上げた優先度を戻さない) */");
        sb.AppendLine($"#define configCHECK_FOR_STACK_OVERFLOW          {Math.Clamp(os.StackCheck, 0, 2)}");
        sb.AppendLine("#define configUSE_TIMERS                        1");
        sb.AppendLine($"#define configTIMER_TASK_PRIORITY               ( {maxPrio - 1} )");
        sb.AppendLine("#define configTIMER_QUEUE_LENGTH                10");
        sb.AppendLine("#define configTIMER_TASK_STACK_DEPTH            ( 256 )");
        sb.AppendLine("#define configUSE_IDLE_HOOK                     0");
        sb.AppendLine("#define configUSE_TICK_HOOK                     0");
        sb.AppendLine("#define configGENERATE_RUN_TIME_STATS           1   /* タスクごとの CPU 時間を測る(実機で解析タブと比べる) */");
        sb.AppendLine("#define configRECORD_STACK_HIGH_ADDRESS         1");
        sb.AppendLine("#define INCLUDE_uxTaskGetStackHighWaterMark     1   /* スタックの最小残量(水位)を見る */");
        sb.AppendLine("#define INCLUDE_vTaskDelayUntil                 1");
        sb.AppendLine("#define INCLUDE_vTaskPrioritySet                1");
        sb.AppendLine();
        sb.AppendLine("/* Cortex-M の割り込み優先度: 数字が小さいほど緊急。STM32 は上位 4 ビットだけ実装 */");
        sb.AppendLine("#define configPRIO_BITS                         4");
        sb.AppendLine("#define configLIBRARY_LOWEST_INTERRUPT_PRIORITY 15");
        sb.AppendLine($"#define configLIBRARY_MAX_SYSCALL_INTERRUPT_PRIORITY {os.MaxSyscallPriority}   /* これより緊急な割り込みから FreeRTOS の API を呼んではいけない */");
        sb.AppendLine("#define configKERNEL_INTERRUPT_PRIORITY         ( configLIBRARY_LOWEST_INTERRUPT_PRIORITY << (8 - configPRIO_BITS) )");
        sb.AppendLine("#define configMAX_SYSCALL_INTERRUPT_PRIORITY    ( configLIBRARY_MAX_SYSCALL_INTERRUPT_PRIORITY << (8 - configPRIO_BITS) )");
        sb.AppendLine();
        sb.AppendLine("#define configASSERT( x ) if( ( x ) == 0 ) { taskDISABLE_INTERRUPTS(); for( ;; ); }");
        sb.AppendLine();
        sb.AppendLine("#define vPortSVCHandler    SVC_Handler");
        sb.AppendLine("#define xPortPendSVHandler PendSV_Handler");
        sb.AppendLine("#define xPortSysTickHandler SysTick_Handler");
        sb.AppendLine();
        sb.AppendLine("#endif /* FREERTOS_CONFIG_H */");
        return sb.ToString();
    }

    static string FreeRtosTimeout(double us, int tickHz) => us < 0 ? "portMAX_DELAY" : $"{Math.Max(us == 0 ? 0 : 1, Math.Ceiling(us * tickHz / 1e6)):0} /* ティック */";

    static string FreeRtosMain(Scenario sc)
    {
        var os = sc.Os;
        var tickHz = os.TickRateHz > 0 ? os.TickRateHz : 1000;
        var objs = AllObjects(sc);
        var sb = new StringBuilder();
        sb.AppendLine($"/* main_freertos.c — 「{sc.Title}」のタスク構成を FreeRTOS で書いた骨組み(未ビルド)。");
        sb.AppendLine("   compute の行は「ここに処理を書く」場所。サイクル数はシミュレーター上の仮定。 */");
        sb.AppendLine("#include \"FreeRTOS.h\"");
        sb.AppendLine("#include \"task.h\"");
        sb.AppendLine("#include \"semphr.h\"");
        sb.AppendLine("#include \"queue.h\"");
        sb.AppendLine();
        sb.AppendLine("typedef struct { uint32_t data[3]; } msg_t;   /* キューで送る 1 件(仮) */");
        sb.AppendLine("extern void watchdog_kick(void);              /* IWDG のリロード(HAL_IWDG_Refresh など) */");
        sb.AppendLine();
        foreach (var o in objs)
        {
            var id = Ident(o.Name, "obj");
            sb.AppendLine(o.Kind == SyncKind.Queue ? $"static QueueHandle_t {id};" : $"static SemaphoreHandle_t {id};");
        }
        sb.AppendLine();

        var ti = 0;
        foreach (var t in sc.Tasks)
        {
            var name = Ident(t.Name, $"task{ti++}");
            var ops = SafeOps(t);
            sb.AppendLine($"/* {t.Name}: 優先度 {t.Priority}" + (t.IsPeriodic ? $"・周期 {t.PeriodUs:0}µs" : "・イベント駆動") + (string.IsNullOrEmpty(t.Note) ? "" : $" — {t.Note}") + " */");
            sb.AppendLine($"static void {name}_task(void *arg)");
            sb.AppendLine("{");
            sb.AppendLine("    (void)arg;");
            if (t.IsPeriodic)
            {
                var ticks = Math.Max(1, Math.Floor(t.PeriodUs * tickHz / 1e6 + 1e-9));
                sb.AppendLine("    TickType_t last = xTaskGetTickCount();");
                sb.AppendLine($"    const TickType_t period = {ticks:0};   /* {t.PeriodUs:0}µs ÷ ティック {1e6 / tickHz:0.#}µs(切り捨て) */");
            }
            if (ops.Any(o => o.Kind is OpKind.Send or OpKind.Receive)) sb.AppendLine("    msg_t msg = {0};");
            sb.AppendLine("    for (;;) {");
            foreach (var op in ops)
                sb.AppendLine("        " + FreeRtosOp(op, tickHz));
            if (t.IsPeriodic) sb.AppendLine("        vTaskDelayUntil(&last, period);   /* 前回の起床時刻から数えるので周期がずれない */");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        var ii = 0;
        foreach (var i in sc.Isrs)
        {
            var name = Ident(i.Name, $"irq{ii}");
            ii++;
            sb.AppendLine($"/* 割り込み「{i.Name}」: 周期 約{i.PeriodUs:0}µs・NVIC 優先度 {i.NvicPriority}" + (string.IsNullOrEmpty(i.Note) ? "" : $" — {i.Note}") + " */");
            sb.AppendLine($"void {name}_IRQHandler(void)");
            sb.AppendLine("{");
            sb.AppendLine("    BaseType_t woken = pdFALSE;");
            sb.AppendLine("    /* 割り込み要因をクリアし、データを受け取る(短く!) */");
            if (i.Action.Contains(':'))
            {
                var target = Ident(i.Action[(i.Action.IndexOf(':') + 1)..].Trim(), "obj");
                if (i.Action.StartsWith("send", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("    msg_t msg = {0};");
                    sb.AppendLine($"    xQueueSendFromISR({target}, &msg, &woken);   /* 満杯なら捨てる(待てない) */");
                }
                else
                {
                    sb.AppendLine($"    xSemaphoreGiveFromISR({target}, &woken);   /* 待っているタスクを起こす */");
                }
                if (i.NvicPriority < os.MaxSyscallPriority)
                    sb.AppendLine($"    /* 警告: NVIC {i.NvicPriority} は MaxSyscall({os.MaxSyscallPriority})より緊急。この割り込みから FromISR を呼ぶと configASSERT で止まる */");
            }
            sb.AppendLine("    portYIELD_FROM_ISR(woken);   /* 起こしたタスクの方が高い優先度なら、割り込み直後に切り替える */");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        sb.AppendLine("void vApplicationStackOverflowHook(TaskHandle_t task, char *name)");
        sb.AppendLine("{");
        sb.AppendLine("    (void)task; (void)name;");
        sb.AppendLine("    taskDISABLE_INTERRUPTS();");
        sb.AppendLine("    for (;;) { }   /* ここで止まる → ウォッチドッグが再起動する */");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("int main(void)");
        sb.AppendLine("{");
        sb.AppendLine("    /* クロック・周辺の初期化(HAL_Init / SystemClock_Config など)は省略 */");
        foreach (var o in objs)
        {
            var id = Ident(o.Name, "obj");
            sb.AppendLine(o.Kind switch
            {
                SyncKind.Mutex => $"    {id} = xSemaphoreCreateMutex();",
                SyncKind.BinarySemaphore => $"    {id} = xSemaphoreCreateBinary();",
                SyncKind.CountingSemaphore => $"    {id} = xSemaphoreCreateCounting({Math.Max(1, o.Capacity)}, {o.Initial});",
                _ => $"    {id} = xQueueCreate({Math.Max(1, o.Capacity)}, sizeof(msg_t));",
            });
        }
        ti = 0;
        foreach (var t in sc.Tasks)
        {
            var name = Ident(t.Name, $"task{ti++}");
            sb.AppendLine($"    xTaskCreate({name}_task, \"{name}\", {Math.Max(64, t.StackBytes / 4)} /* 語 = {t.StackBytes}B */, NULL, {t.Priority}, NULL);");
        }
        ii = 0;
        foreach (var i in sc.Isrs)
        {
            var name = Ident(i.Name, $"irq{ii++}");
            sb.AppendLine($"    NVIC_SetPriority({name.ToUpperInvariant()}_IRQn, {i.NvicPriority});   /* IRQn は実機の名前に置き換える */");
            sb.AppendLine($"    NVIC_EnableIRQ({name.ToUpperInvariant()}_IRQn);");
        }
        sb.AppendLine("    vTaskStartScheduler();   /* ここからは戻らない */");
        sb.AppendLine("    for (;;) { }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    static string FreeRtosOp(Op op, int tickHz)
    {
        var id = Ident(op.Target, "obj");
        return op.Kind switch
        {
            OpKind.Compute => $"/* 処理: 約 {op.Value:0.#} 千サイクル" + (op.Value2 > 0 ? $"(±{op.Value2 * 100:0}%)" : "") + " */",
            OpKind.Lock => $"xSemaphoreTake({id}, portMAX_DELAY);   /* ミューテックス確保 */",
            OpKind.Unlock => $"xSemaphoreGive({id});   /* ミューテックス解放 */",
            OpKind.Take => $"xSemaphoreTake({id}, {FreeRtosTimeout(op.Value, tickHz)});",
            OpKind.Give => $"xSemaphoreGive({id});",
            OpKind.Send => $"xQueueSend({id}, &msg, {FreeRtosTimeout(op.Value, tickHz)});",
            OpKind.Receive => $"xQueueReceive({id}, &msg, {FreeRtosTimeout(op.Value, tickHz)});",
            OpKind.Delay => $"vTaskDelay({Math.Max(1, Math.Ceiling(op.Value * tickHz / 1e6)):0});   /* {op.Value:0}µs → ティックに切り上げ */",
            OpKind.Stack => $"/* ここでスタックを約 {op.Value:0}B 使う(大きな局所配列・printf など) */",
            OpKind.Kick => "watchdog_kick();",
            OpKind.Yield => "taskYIELD();",
            OpKind.Hang => "/* (故障の再現用: 無限ループ) */",
            _ => "",
        };
    }

    // ------------------------------------------------------------------ Zephyr

    static string ZephyrConf(Scenario sc)
    {
        var os = sc.Os;
        var sb = new StringBuilder();
        sb.AppendLine($"# prj.conf — 「{sc.Title}」の設定から生成した叩き台(未ビルド)");
        sb.AppendLine($"CONFIG_SYS_CLOCK_TICKS_PER_SEC={(os.TickRateHz > 0 ? os.TickRateHz : 10000)}");
        sb.AppendLine($"CONFIG_TICKLESS_KERNEL={(os.TicklessIdle || os.TickRateHz == 0 ? "y" : "n")}");
        sb.AppendLine($"CONFIG_TIMESLICING={(os.TimeSlicing ? "y" : "n")}");
        if (os.TimeSlicing && os.TickRateHz > 0) sb.AppendLine($"CONFIG_TIMESLICE_SIZE={Math.Max(1, 1000 / os.TickRateHz)}   # ms(既定は 20)");
        sb.AppendLine($"CONFIG_NUM_PREEMPT_PRIORITIES={Math.Max(15, sc.Tasks.Select(t => t.Priority).DefaultIfEmpty(1).Max() + 2)}");
        if (os.Policy == SchedPolicy.Edf) sb.AppendLine("CONFIG_SCHED_DEADLINE=y   # 同じ優先度の中で締切が近い順");
        if (os.Policy == SchedPolicy.Cooperative) sb.AppendLine("# 協調型: スレッドを負の優先度(K_PRIO_COOP)で作る");
        if (sc.Tasks.Any(t => t.UsesFpu)) sb.AppendLine("CONFIG_FPU=y\nCONFIG_FPU_SHARING=y   # 複数スレッドで FPU を使う");
        if (os.StackCheck > 0) sb.AppendLine("CONFIG_HW_STACK_PROTECTION=y   # MPU でスタックの端を守る\nCONFIG_STACK_SENTINEL=y");
        sb.AppendLine("CONFIG_THREAD_ANALYZER=y   # スタック使用量と CPU 使用率");
        if (os.WatchdogMs > 0) sb.AppendLine("CONFIG_WATCHDOG=y");
        sb.AppendLine("CONFIG_ASSERT=y");
        return sb.ToString();
    }

    static string ZephyrMain(Scenario sc)
    {
        var objs = AllObjects(sc);
        var maxPrio = sc.Tasks.Select(t => t.Priority).DefaultIfEmpty(1).Max();
        var sb = new StringBuilder();
        sb.AppendLine($"/* main_zephyr.c — 「{sc.Title}」を Zephyr で書いた骨組み(未ビルド)。");
        sb.AppendLine("   Zephyr の優先度は数字が小さいほど優先(FreeRTOS と逆)。0 以上は横取りあり、負は協調型。 */");
        sb.AppendLine("#include <zephyr/kernel.h>");
        sb.AppendLine();
        sb.AppendLine("struct msg { uint32_t data[3]; };");
        foreach (var o in objs)
        {
            var id = Ident(o.Name, "obj");
            sb.AppendLine(o.Kind switch
            {
                SyncKind.Mutex => $"K_MUTEX_DEFINE({id});   /* Zephyr のミューテックスは解放のたびに優先度を計算し直す */",
                SyncKind.BinarySemaphore => $"K_SEM_DEFINE({id}, 0, 1);",
                SyncKind.CountingSemaphore => $"K_SEM_DEFINE({id}, {o.Initial}, {Math.Max(1, o.Capacity)});",
                _ => $"K_MSGQ_DEFINE({id}, sizeof(struct msg), {Math.Max(1, o.Capacity)}, 4);",
            });
        }
        sb.AppendLine();
        var ti = 0;
        var defs = new List<string>();
        foreach (var t in sc.Tasks)
        {
            var name = Ident(t.Name, $"task{ti++}");
            var zprio = sc.Os.Policy == SchedPolicy.Cooperative ? $"K_PRIO_COOP({maxPrio - t.Priority})" : $"{maxPrio - t.Priority}";
            if (t.IsPeriodic) sb.AppendLine($"K_TIMER_DEFINE({name}_timer, NULL, NULL);");
            sb.AppendLine($"static void {name}_entry(void *p1, void *p2, void *p3)");
            sb.AppendLine("{");
            if (t.IsPeriodic) sb.AppendLine($"    k_timer_start(&{name}_timer, K_USEC({t.PeriodUs:0}), K_USEC({t.PeriodUs:0}));");
            if (SafeOps(t).Any(o => o.Kind is OpKind.Send or OpKind.Receive)) sb.AppendLine("    struct msg m = {0};");
            sb.AppendLine("    for (;;) {");
            if (t.IsPeriodic) sb.AppendLine($"        k_timer_status_sync(&{name}_timer);   /* 周期の到来を待つ */");
            foreach (var op in SafeOps(t)) sb.AppendLine("        " + ZephyrOp(op));
            sb.AppendLine("    }");
            sb.AppendLine("}");
            defs.Add($"K_THREAD_DEFINE({name}_tid, {t.StackBytes}, {name}_entry, NULL, NULL, NULL, {zprio}, {(t.UsesFpu ? "K_FP_REGS" : "0")}, 0);");
            sb.AppendLine();
        }
        foreach (var dline in defs) sb.AppendLine(dline);
        sb.AppendLine();
        sb.AppendLine("/* 割り込みはデバイスツリーで定義したドライバーのコールバックから k_sem_give / k_msgq_put(K_NO_WAIT) を呼ぶ */");
        return sb.ToString();
    }

    static string ZephyrTimeout(double us) => us < 0 ? "K_FOREVER" : us == 0 ? "K_NO_WAIT" : $"K_USEC({us:0})";

    static string ZephyrOp(Op op)
    {
        var id = Ident(op.Target, "obj");
        return op.Kind switch
        {
            OpKind.Compute => $"/* 処理: 約 {op.Value:0.#} 千サイクル */",
            OpKind.Lock => $"k_mutex_lock(&{id}, K_FOREVER);",
            OpKind.Unlock => $"k_mutex_unlock(&{id});",
            OpKind.Take => $"k_sem_take(&{id}, {ZephyrTimeout(op.Value)});",
            OpKind.Give => $"k_sem_give(&{id});",
            OpKind.Send => $"k_msgq_put(&{id}, &m, {ZephyrTimeout(op.Value)});",
            OpKind.Receive => $"k_msgq_get(&{id}, &m, {ZephyrTimeout(op.Value)});",
            OpKind.Delay => $"k_usleep({op.Value:0});",
            OpKind.Stack => $"/* ここでスタックを約 {op.Value:0}B 使う */",
            OpKind.Kick => "/* wdt_feed(wdt_dev, channel); */",
            OpKind.Yield => "k_yield();",
            OpKind.Hang => "/* (故障の再現用: 無限ループ) */",
            _ => "",
        };
    }
}
