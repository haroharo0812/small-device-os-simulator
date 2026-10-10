namespace RtosSim.Core;

/// <summary>メモリ 1 語(4 バイト)。Label は「タスク A の R4」のような説明。</summary>
public sealed record MemWord(uint Address, uint Value, string Label);

public sealed class CpuState
{
    public uint[] R { get; init; } = new uint[13];   // R0〜R12
    public uint Msp { get; set; }
    public uint Psp { get; set; }
    public uint Lr { get; set; }
    public uint Pc { get; set; }
    public uint Xpsr { get; set; }
    public bool Handler { get; set; }
    public int Ipsr { get; set; }
    public uint Basepri { get; set; }
    public string Current { get; set; } = "A";
    public uint TcbATop { get; set; }
    public uint TcbBTop { get; set; }
    public bool Lspact { get; set; }
    public bool PendSvPending { get; set; }
    public SortedDictionary<uint, MemWord> Memory { get; init; } = new();
    public long Cycles { get; set; }

    public CpuState Clone() => new()
    {
        R = (uint[])R.Clone(), Msp = Msp, Psp = Psp, Lr = Lr, Pc = Pc, Xpsr = Xpsr, Handler = Handler, Ipsr = Ipsr,
        Basepri = Basepri, Current = Current, TcbATop = TcbATop, TcbBTop = TcbBTop, Lspact = Lspact,
        PendSvPending = PendSvPending, Memory = new SortedDictionary<uint, MemWord>(Memory), Cycles = Cycles,
    };

    public uint Sp => Handler ? Msp : Psp;
}

public sealed record SwitchStep(string Title, string Explain, string[] Code, int Cycles, CpuState State, HashSet<string> Changed);

/// <summary>
/// Cortex-M(ARMv7-M)でタスク A から B へ切り替える一連の流れを、レジスタとスタックのメモリで 1 手ずつ再現する。
/// 例外の入口で CPU が自動で積む 8 語(R0〜R3, R12, LR, PC, xPSR)、PendSV ハンドラーがソフトで積む R4〜R11、
/// EXC_RETURN による復帰。FPU を使うタスクでは拡張フレーム(S0〜S15, FPSCR, 予約 = 18 語追加)と遅延退避(Lazy stacking)。
/// サイクル数は Cortex-M4 の技術資料の値(割込み入口 12・復帰 12・テイルチェイン 6、待ちなしメモリ)と命令ごとの概算。
/// </summary>
public static class ContextSwitchDemo
{
    public const uint ExcReturnThreadPsp = 0xFFFFFFFD;
    public const uint ExcReturnThreadPspFpu = 0xFFFFFFED;
    public const uint StackTopA = 0x20001000;
    public const uint StackTopB = 0x20002000;
    public const uint TaskAPc = 0x08001234;
    public const uint TaskBPc = 0x08005678;

    public static string[] PendSvSource(bool fpu) => fpu
        ? new[]
        {
            "PendSV_Handler:",
            "    mrs     r0, psp            @ 今のタスクのスタック位置",
            "    tst     r14, #0x10         @ EXC_RETURN の bit4=0 なら FPU を使っていた",
            "    it      eq",
            "    vstmdbeq r0!, {s16-s31}    @ S16〜S31 はソフトで退避(S0〜S15 は CPU が遅延退避)",
            "    stmdb   r0!, {r4-r11, r14} @ R4〜R11 と EXC_RETURN を退避",
            "    ldr     r3, =pxCurrentTCB",
            "    ldr     r2, [r3]",
            "    str     r0, [r2]           @ TCB 先頭(pxTopOfStack)に SP を保存",
            "    mov     r0, #MAX_SYSCALL   @ カーネルが使う割り込みを締め出す",
            "    msr     basepri, r0",
            "    bl      vTaskSwitchContext @ 次に走るタスクを選ぶ(pxCurrentTCB が変わる)",
            "    mov     r0, #0",
            "    msr     basepri, r0",
            "    ldr     r2, [r3]",
            "    ldr     r0, [r2]           @ 次のタスクの保存 SP",
            "    ldmia   r0!, {r4-r11, r14}",
            "    tst     r14, #0x10",
            "    it      eq",
            "    vldmiaeq r0!, {s16-s31}",
            "    msr     psp, r0",
            "    bx      r14                @ EXC_RETURN で例外から戻る → CPU が残りを復元",
        }
        : new[]
        {
            "PendSV_Handler:",
            "    mrs     r0, psp            @ 今のタスクのスタック位置",
            "    stmdb   r0!, {r4-r11}      @ CPU が積まない R4〜R11 をソフトで退避",
            "    ldr     r3, =pxCurrentTCB",
            "    ldr     r2, [r3]",
            "    str     r0, [r2]           @ TCB 先頭(pxTopOfStack)に SP を保存",
            "    mov     r0, #MAX_SYSCALL   @ カーネルが使う割り込みを締め出す",
            "    msr     basepri, r0",
            "    bl      vTaskSwitchContext @ 次に走るタスクを選ぶ(pxCurrentTCB が変わる)",
            "    mov     r0, #0",
            "    msr     basepri, r0",
            "    ldr     r2, [r3]",
            "    ldr     r0, [r2]           @ 次のタスクの保存 SP",
            "    ldmia   r0!, {r4-r11}",
            "    msr     psp, r0",
            "    bx      r14                @ EXC_RETURN で例外から戻る → CPU が残りを復元",
        };

    static readonly string[] HwNames = { "R0", "R1", "R2", "R3", "R12", "LR", "PC", "xPSR" };

    public static List<SwitchStep> Build(bool fpu, int maxSyscall = 5)
    {
        var steps = new List<SwitchStep>();
        var s = new CpuState();
        for (var i = 0; i < 13; i++) s.R[i] = 0xA0000000u + (uint)i;
        s.Pc = TaskAPc;
        s.Lr = 0x08001201;
        s.Xpsr = 0x01000000; // Thumb ビット
        s.Psp = StackTopA - 0x40; // タスク A は少しスタックを使っている
        s.Msp = 0x20008000;
        s.Current = "A";

        // タスク B は以前に切り替えられて、保存済みの文脈がスタックにある
        var b = StackTopB - 0x40;
        var bWords = new List<(uint Val, string Label)>();
        for (var i = 4; i <= 11; i++) bWords.Add((0xB0000000u + (uint)i, $"B の R{i}(保存)"));
        if (fpu) bWords.Add((ExcReturnThreadPspFpu, "B の EXC_RETURN(保存)"));
        if (fpu) for (var i = 16; i <= 31; i++) bWords.Add((0xB5000000u + (uint)i, $"B の S{i}(保存)"));
        var hwB = new uint[] { 0xB0000000, 0xB0000001, 0xB0000002, 0xB0000003, 0xB000000C, 0x08005601, TaskBPc, 0x01000000 };
        for (var i = 0; i < 8; i++) bWords.Add((hwB[i], $"B の {HwNames[i]}(CPU が保存)"));
        if (fpu)
        {
            for (var i = 0; i < 16; i++) bWords.Add((0xB4000000u + (uint)i, $"B の S{i}(CPU が保存)"));
            bWords.Add((0x00000000, "B の FPSCR"));
            bWords.Add((0x00000000, "(予約)"));
        }
        var bTop = b - (uint)(bWords.Count * 4);
        for (var i = 0; i < bWords.Count; i++)
            s.Memory[bTop + (uint)(i * 4)] = new MemWord(bTop + (uint)(i * 4), bWords[i].Val, bWords[i].Label);
        s.TcbBTop = bTop;
        s.TcbATop = 0;

        void Add(string title, string explain, string[] code, int cycles, params string[] changed)
        {
            s.Cycles += cycles;
            steps.Add(new SwitchStep(title, explain, code, cycles, s.Clone(), new HashSet<string>(changed)));
        }

        Add("0. タスク A 実行中",
            "スレッドモードで、スタックはプロセス用の PSP を使っている。R0〜R12 はタスク A の計算途中の値(A0000000+番号)。",
            Array.Empty<string>(), 0);

        // 1) SysTick 例外の入口: CPU が自動で 8 語(FPU 使用なら 26 語分)を PSP に積む
        var frameWords = fpu ? 26 : 8;
        var newPsp = s.Psp - (uint)(frameWords * 4);
        var hwA = new uint[] { s.R[0], s.R[1], s.R[2], s.R[3], s.R[12], s.Lr, s.Pc, s.Xpsr };
        var changed = new List<string> { "PSP", "LR", "PC", "MODE" };
        for (var i = 0; i < 8; i++)
        {
            var addr = newPsp + (uint)(i * 4);
            s.Memory[addr] = new MemWord(addr, hwA[i], $"A の {HwNames[i]}(CPU が保存)");
            changed.Add($"M{addr:X8}");
        }
        if (fpu)
        {
            for (var i = 0; i < 18; i++)
            {
                var addr = newPsp + 32 + (uint)(i * 4);
                s.Memory[addr] = new MemWord(addr, 0, i < 16 ? $"A の S{i} 用(場所だけ確保)" : i == 16 ? "A の FPSCR 用(場所だけ確保)" : "(予約)");
                changed.Add($"M{addr:X8}");
            }
            s.Lspact = true;
        }
        s.Psp = newPsp;
        s.Handler = true;
        s.Ipsr = 15;
        s.Lr = fpu ? ExcReturnThreadPspFpu : ExcReturnThreadPsp;
        s.Pc = 0x08000400;
        Add("1. SysTick 例外の入口(CPU が自動で退避)",
            fpu
                ? "タイマー割り込みが入ると、CPU が PSP に R0〜R3・R12・LR・PC・xPSR の 8 語を積み、さらに S0〜S15・FPSCR・予約の 18 語分の「場所だけ」確保する(遅延退避=Lazy stacking。LSPACT=1)。ハンドラーが FPU を使わなければ書き込み自体が省かれる。LR には戻り方を表す EXC_RETURN 0xFFFFFFED(スレッドへ・PSP・FPU 枠あり)が入る。"
                : "タイマー割り込みが入ると、CPU が PSP に R0〜R3・R12・LR・PC・xPSR の 8 語を自動で積む(下位アドレスから R0)。同時にベクター表からハンドラーの番地を読む。ハンドラーモードに入り、スタックはメイン用の MSP に切り替わる。LR には戻り方を表す EXC_RETURN 0xFFFFFFFD(スレッドへ・PSP)が入る。",
            new[] { "(ハードウェア) 退避 → ベクター取得 → ハンドラーへ" }, 12, changed.ToArray());

        s.PendSvPending = true;
        Add("2. SysTick ハンドラー(ティック処理)",
            "ティック数を 1 進め、待ち時間が満了したタスクを起こす。高い優先度のタスク B が起きたので「切替が必要」= PendSV を保留にする(ICSR の PENDSVSET)。ここでは切り替えない。PendSV は最低優先度なので、ほかの割り込みが全部終わってから実行される。",
            new[] { "xPortSysTickHandler:", "    ... xTaskIncrementTick() → B が準備完了", "    SCB->ICSR = PENDSVSET  @ 切替を予約" }, 100, "PENDSV");

        s.Ipsr = 14;
        s.PendSvPending = false;
        s.Pc = 0x08000300;
        Add("3. テイルチェインで PendSV へ",
            "SysTick から戻る時に保留中の PendSV があるので、スタックを戻して積み直す処理を省き、そのまま PendSV ハンドラーへ移る(テイルチェイン)。",
            new[] { "(ハードウェア) 復帰と再退避を省略して次のハンドラーへ" }, 6, "PC", "PENDSV");

        // 4) R4〜R11 をソフトで退避
        var r0 = s.Psp;
        var ch = new List<string> { "R0" };
        if (fpu)
        {
            // FPU 命令(vstmdb)を実行した時点で、遅延していた S0〜S15 の書き込みが実際に起きる
            for (var i = 0; i < 16; i++)
            {
                var addr = s.Psp + 32 + (uint)(i * 4);
                s.Memory[addr] = new MemWord(addr, 0xA4000000u + (uint)i, $"A の S{i}(CPU が遅延退避)");
                ch.Add($"M{addr:X8}");
            }
            s.Lspact = false;
            for (var i = 31; i >= 16; i--)
            {
                r0 -= 4;
                s.Memory[r0] = new MemWord(r0, 0xA5000000u + (uint)i, $"A の S{i}(保存)");
                ch.Add($"M{r0:X8}");
            }
        }
        var regsToPush = new List<(uint Val, string Label)>();
        for (var i = 4; i <= 11; i++) regsToPush.Add((s.R[i], $"A の R{i}(保存)"));
        if (fpu) regsToPush.Add((s.Lr, "A の EXC_RETURN(保存)"));
        r0 -= (uint)(regsToPush.Count * 4);
        for (var i = 0; i < regsToPush.Count; i++)
        {
            var addr = r0 + (uint)(i * 4);
            s.Memory[addr] = new MemWord(addr, regsToPush[i].Val, regsToPush[i].Label);
            ch.Add($"M{addr:X8}");
        }
        s.R[0] = r0;
        Add("4. PendSV: 残りのレジスタをソフトで退避",
            fpu
                ? "PSP を R0 に取り、EXC_RETURN の bit4 が 0(FPU を使っていた)なので S16〜S31 を積む。この FPU 命令が引き金になって、場所だけ確保していた S0〜S15 も CPU が書き込む。続いて R4〜R11 と EXC_RETURN を積む。"
                : "CPU が自動で積まない R4〜R11 を、STMDB 命令で PSP の下へ積む。これでタスク A の全レジスタがスタック上にそろった。",
            fpu ? new[] { "mrs r0, psp", "tst r14, #0x10", "vstmdbeq r0!, {s16-s31}", "stmdb r0!, {r4-r11, r14}" } : new[] { "mrs r0, psp", "stmdb r0!, {r4-r11}" },
            fpu ? 1 + 1 + 17 + 10 + 18 : 1 + 9, ch.ToArray());

        s.TcbATop = r0;
        Add("5. 保存した位置を A の TCB に記録",
            "タスク管理領域(TCB)の先頭 pxTopOfStack に、退避し終えたスタック位置を書く。次に A を再開する時はここから読み戻す。",
            new[] { "ldr r3, =pxCurrentTCB", "ldr r2, [r3]", "str r0, [r2]" }, 6, "TCBA");

        s.Basepri = (uint)(maxSyscall << 4);
        s.Current = "B";
        s.Basepri = 0;
        Add("6. 次のタスクを選ぶ(vTaskSwitchContext)",
            $"BASEPRI に MaxSyscall(NVIC {maxSyscall}、上位 4 ビットに置くので 0x{maxSyscall << 4:X2})を入れて、カーネルを触る割り込みを一時的に締め出してから選ぶ。準備完了の中で最も優先度の高い B が選ばれ、pxCurrentTCB が B を指す。選び終えたら BASEPRI を 0 に戻す(より緊急な割り込みはこの間も入れる)。",
            new[] { "mov r0, #MAX_SYSCALL", "msr basepri, r0", "bl vTaskSwitchContext", "mov r0, #0", "msr basepri, r0" }, 60, "CUR", "BASEPRI");

        // 7) B の R4〜R11 を戻す
        var p = s.TcbBTop;
        var ch7 = new List<string> { "R0" };
        for (var i = 4; i <= 11; i++)
        {
            s.R[i] = s.Memory[p].Value;
            ch7.Add($"R{i}");
            p += 4;
        }
        if (fpu)
        {
            s.Lr = s.Memory[p].Value;
            p += 4;
            p += 16 * 4; // S16〜S31
            ch7.Add("LR");
        }
        s.R[0] = p;
        s.Psp = p;
        ch7.Add("PSP");
        Add("7. B の保存位置から R4〜R11 を戻す",
            fpu
                ? "B の TCB から保存 SP を読み、R4〜R11 と B の EXC_RETURN、続けて S16〜S31 を戻す。PSP を、CPU が積んだ枠の先頭(B の R0 の位置)に合わせる。"
                : "B の TCB から保存 SP を読み、LDMIA で R4〜R11 を戻す。PSP を、CPU が積んだ 8 語の先頭(B の R0 の位置)に合わせる。",
            fpu ? new[] { "ldr r2, [r3]", "ldr r0, [r2]", "ldmia r0!, {r4-r11, r14}", "vldmiaeq r0!, {s16-s31}", "msr psp, r0" } : new[] { "ldr r2, [r3]", "ldr r0, [r2]", "ldmia r0!, {r4-r11}", "msr psp, r0" },
            fpu ? 4 + 10 + 17 + 1 : 4 + 9 + 1, ch7.ToArray());

        // 8) EXC_RETURN で戻る: CPU が 8 語(+FPU)を PSP から戻す
        var q = s.Psp;
        s.R[0] = s.Memory[q].Value; s.R[1] = s.Memory[q + 4].Value; s.R[2] = s.Memory[q + 8].Value; s.R[3] = s.Memory[q + 12].Value;
        s.R[12] = s.Memory[q + 16].Value; s.Lr = s.Memory[q + 20].Value; s.Pc = s.Memory[q + 24].Value; s.Xpsr = s.Memory[q + 28].Value;
        s.Psp = q + (uint)((fpu ? 26 : 8) * 4);
        s.Handler = false;
        s.Ipsr = 0;
        Add("8. EXC_RETURN で復帰(CPU が自動で復元)",
            fpu
                ? "BX r14(EXC_RETURN 0xFFFFFFED)で例外から戻ると、CPU が PSP から R0〜R3・R12・LR・PC・xPSR と S0〜S15・FPSCR を戻し、スレッドモードで B の続きの番地から実行を再開する。"
                : "BX r14(EXC_RETURN 0xFFFFFFFD)で例外から戻ると、CPU が PSP から R0〜R3・R12・LR・PC・xPSR を戻し、スレッドモード・PSP で B の続きの番地から実行を再開する。B から見ると、何事もなかったかのように計算が続く。",
            new[] { "bx r14", "(ハードウェア) 8 語を復元 → タスク B へ" }, 12,
            "R0", "R1", "R2", "R3", "R12", "LR", "PC", "XPSR", "PSP", "MODE");
        return steps;
    }
}
