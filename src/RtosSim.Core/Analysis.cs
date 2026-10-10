namespace RtosSim.Core;

public sealed record AnalysisRow(
    string Name,
    int Priority,
    double CUs,
    double TUs,
    double DUs,
    double Utilization,
    double BlockingUs,
    bool BlockingUnbounded,
    double? ResponseUs,
    string Verdict,
    string Note);

public sealed class AnalysisReport
{
    public List<AnalysisRow> Rows { get; } = new();
    public double TotalUtilization { get; set; }
    public double IsrUtilization { get; set; }
    public double KernelUtilization { get; set; }
    public int PeriodicCount { get; set; }
    public double LiuLaylandBound { get; set; }
    public List<string> Notes { get; } = new();
}

/// <summary>
/// 机上の検証(スケジューラビリティ解析)。実行せずに「最悪いつ終わるか」を式で求め、シミュレーションの実測と比べる。
/// <list type="bullet">
/// <item>Liu &amp; Layland(1973): 周期=締切の n 個の周期タスクは U ≤ n(2^(1/n)−1) なら RM で必ず間に合う(十分条件)。</item>
/// <item>応答時間解析(Joseph &amp; Pandya 1986): R = C + B + Σ⌈R/Tj⌉Cj を収束するまで繰り返す(D ≤ T・単一 CPU で必要十分)。</item>
/// <item>EDF: D = T なら U ≤ 1 で必ず間に合う。</item>
/// </list>
/// ここでは割り込みとティックを「最優先の周期タスク」とみなして干渉に足し、切替 2 回分をタスクの C に含める。
/// </summary>
public static class Analyzer
{
    public static double LiuLayland(int n) => n <= 0 ? 1 : n * (Math.Pow(2, 1.0 / n) - 1);

    /// <summary>R = C + B + Σ⌈R/Tj⌉·Cj の反復。上限を超えたら null(発散)。</summary>
    public static double? ResponseTime(double c, double b, IEnumerable<(double C, double T)> higher, double limit)
    {
        var hp = higher.Where(h => h.T > 0).ToList();
        var r = c + b;
        for (var i = 0; i < 10000; i++)
        {
            var next = c + b + hp.Sum(h => Math.Ceiling(r / h.T - 1e-9) * h.C);
            if (Math.Abs(next - r) < 1e-6) return next;
            if (next > limit) return null;
            r = next;
        }
        return null;
    }

    public static AnalysisReport Analyze(Scenario sc)
    {
        var dev = DeviceCatalog.Get(sc.DeviceId);
        var os = sc.Os;
        var rep = new AnalysisReport();
        double Us(double cycles) => cycles / dev.Mhz;

        var tasks = sc.Tasks.Select(t =>
        {
            List<Op> ops;
            try { ops = OpParser.Parse(t.Body); } catch (FormatException) { ops = new List<Op>(); }
            return (Spec: t, Ops: ops);
        }).ToList();

        // ---- 割り込みとティック(最優先の干渉)
        var isrLoad = new List<(double C, double T)>();
        foreach (var i in sc.Isrs)
        {
            var c = Us(i.Kcycles * 1000 + os.IsrEntryExitCycles);
            isrLoad.Add((c, i.PeriodUs));
            rep.IsrUtilization += c / i.PeriodUs;
        }
        var tickUs = os.TickRateHz > 0 ? 1e6 / os.TickRateHz : 0;
        if (tickUs > 0)
        {
            var c = Us(os.TickIsrCycles + os.IsrEntryExitCycles);
            isrLoad.Add((c, tickUs));
            rep.KernelUtilization += c / tickUs;
        }

        // ---- 各タスクの C・T・D
        var info = new List<(TaskSpec Spec, List<Op> Ops, double C, double T, double D, string Note)>();
        foreach (var (spec, ops) in tasks)
        {
            var cycles = ops.Where(o => o.Kind == OpKind.Compute).Sum(o => o.Value * 1000 * (1 + o.Value2));
            var apiCount = ops.Count(o => o.Kind is not (OpKind.Compute or OpKind.Stack or OpKind.Hang or OpKind.Delay));
            cycles += apiCount * os.KernelApiCycles + 2 * os.ContextSwitchCycles;
            var c = Us(cycles);
            double t;
            var note = "";
            if (spec.IsPeriodic)
            {
                t = spec.PeriodUs;
                if (tickUs > 0)
                {
                    var rounded = Math.Max(1, Math.Floor(spec.PeriodUs / tickUs + 1e-9)) * tickUs;
                    if (Math.Abs(rounded - t) > 1e-6) note = $"周期はティックで {rounded:0}µs に丸め";
                    t = rounded;
                }
            }
            else
            {
                t = EventPeriod(sc, ops);
                note = t > 0 ? $"起こす側の周期 {t:0}µs を最短間隔とみなす" : "起こす側の周期が分からないため解析対象外";
            }
            var d = spec.EffectiveDeadlineUs > 0 ? spec.EffectiveDeadlineUs : t;
            if (ops.Any(o => o.Kind == OpKind.Delay)) note = Join(note, "delay は待ち時間なので C に含めない(応答には足される)");
            info.Add((spec, ops, c, t, d, note));
        }

        rep.PeriodicCount = info.Count(x => x.Spec.IsPeriodic);
        rep.LiuLaylandBound = LiuLayland(info.Count(x => x.T > 0));
        rep.TotalUtilization = info.Where(x => x.T > 0).Sum(x => x.C / x.T) + rep.IsrUtilization + rep.KernelUtilization;

        // ---- ミューテックスの区間(確保〜解放の C)
        var critical = new Dictionary<(int Task, string Mutex), double>();
        for (var k = 0; k < info.Count; k++)
        {
            var open = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var op in info[k].Ops)
            {
                if (op.Kind == OpKind.Lock) open[op.Target] = 0;
                else if (op.Kind == OpKind.Unlock && open.Remove(op.Target, out var len))
                {
                    var key = (k, op.Target.ToLowerInvariant());
                    critical[key] = Math.Max(critical.GetValueOrDefault(key), len);
                }
                else if (op.Kind == OpKind.Compute)
                    foreach (var m in open.Keys.ToList()) open[m] += Us(op.Value * 1000 * (1 + op.Value2));
            }
        }
        int Ceiling(string m) => critical.Keys.Where(k => k.Mutex == m).Select(k => info[k.Task].Spec.Priority).DefaultIfEmpty(0).Max();

        for (var k = 0; k < info.Count; k++)
        {
            var (spec, ops, c, t, d, note) = info[k];
            if (t <= 0)
            {
                rep.Rows.Add(new AnalysisRow(spec.Name, spec.Priority, c, 0, d, 0, 0, false, null, "対象外", note));
                continue;
            }

            // 自分より低い優先度のタスクが持つミューテックスで待たされる時間 B
            double b = 0;
            var unbounded = false;
            // 直接の待ち: 自分も使うミューテックス。継承では「押し上げられた低いタスク」に間接的にも待たされる(上限 ≥ 自分)。
            var usesOwn = critical.Keys.Where(x => x.Task == k).Select(x => x.Mutex).ToHashSet();
            var blockers = critical.Where(kv => info[kv.Key.Task].Spec.Priority < spec.Priority
                && (os.Mutex == MutexProtocol.None ? usesOwn.Contains(kv.Key.Mutex) : Ceiling(kv.Key.Mutex) >= spec.Priority)).ToList();
            if (os.Policy == SchedPolicy.Cooperative)
            {
                b = info.Where(x => x.Spec.Priority <= spec.Priority && x.Spec != spec).Select(x => x.C).DefaultIfEmpty(0).Max();
                note = Join(note, "協調型: 低い(同じ)優先度のタスクが 1 回走り切るまで待つ");
            }
            else if (blockers.Count > 0)
            {
                switch (os.Mutex)
                {
                    case MutexProtocol.Ceiling:
                        b = blockers.Max(x => x.Value);
                        break;
                    case MutexProtocol.None:
                        b = blockers.GroupBy(x => x.Key.Mutex).Sum(g => g.Max(x => x.Value));
                        var lowest = blockers.Min(x => info[x.Key.Task].Spec.Priority);
                        unbounded = info.Any(x => x.Spec.Priority > lowest && x.Spec.Priority < spec.Priority);
                        if (unbounded) note = Join(note, "継承なし: 間の優先度のタスクが割り込むと待ちに上限がない(優先度逆転)");
                        break;
                    default:
                        b = blockers.GroupBy(x => x.Key.Mutex).Sum(g => g.Max(x => x.Value));
                        break;
                }
            }

            var higher = new List<(double C, double T)>(isrLoad);
            foreach (var other in info.Where(x => x.Spec != spec && x.T > 0))
            {
                var interferes = os.Policy == SchedPolicy.Edf ? false
                    : os.Policy == SchedPolicy.Cooperative ? other.Spec.Priority > spec.Priority
                    : other.Spec.Priority >= spec.Priority;
                if (interferes) higher.Add((other.C, other.T));
            }
            var delays = ops.Where(o => o.Kind == OpKind.Delay).Sum(o => tickUs > 0 ? Math.Ceiling(o.Value / tickUs) * tickUs : o.Value);

            double? r;
            string verdict;
            if (os.Policy == SchedPolicy.Edf)
            {
                r = null;
                verdict = rep.TotalUtilization <= 1 ? "○ (U≤1)" : "× (U>1)";
                note = Join(note, "EDF は使用率の合計で判定(個別の応答時間は出さない)");
            }
            else
            {
                r = ResponseTime(c, b, higher, Math.Max(d, t) * 20);
                if (r is not null) r += delays;
                verdict = unbounded ? "× 上限なし"
                    : r is null ? "× 発散"
                    : r <= d ? "○" : "×";
            }
            rep.Rows.Add(new AnalysisRow(spec.Name, spec.Priority, c, t, d, c / t, b, unbounded, r, verdict, note));
        }

        if (os.Policy == SchedPolicy.FixedPriority)
        {
            var order = info.Where(x => x.Spec.IsPeriodic).OrderBy(x => x.T).ToList();
            var isRm = order.Zip(order.Skip(1)).All(p => p.First.Spec.Priority >= p.Second.Spec.Priority);
            rep.Notes.Add(isRm
                ? "周期が短いほど優先度が高い = Rate Monotonic(RM)の割り当てになっている。"
                : "周期の短さと優先度の順が一致していない(RM ではない)。役割上わざとそうする場合もあるが、解析で確認するとよい。");
        }
        rep.Notes.Add($"使用率の合計 U = {rep.TotalUtilization:0.000}(タスク {rep.TotalUtilization - rep.IsrUtilization - rep.KernelUtilization:0.000} + 割り込み {rep.IsrUtilization:0.000} + ティック {rep.KernelUtilization:0.000})。");
        rep.Notes.Add($"Liu & Layland の上限(n={info.Count(x => x.T > 0)}): {rep.LiuLaylandBound:0.000}。U がこれ以下なら RM で必ず間に合う(超えても応答時間解析で確かめれば間に合うことがある)。");
        if (rep.TotalUtilization > 1) rep.Notes.Add("U が 1 を超えている = どんな方式でも全部は間に合わない(過負荷)。");
        return rep;
    }

    static double EventPeriod(Scenario sc, List<Op> ops)
    {
        var first = ops.FirstOrDefault(o => o.Kind is OpKind.Take or OpKind.Receive);
        if (first is null) return 0;
        var src = sc.Isrs.Where(i => i.Action.Contains(':') && string.Equals(i.Action[(i.Action.IndexOf(':') + 1)..].Trim(), first.Target, StringComparison.OrdinalIgnoreCase))
            .Select(i => i.PeriodUs).ToList();
        foreach (var t in sc.Tasks.Where(t => t.IsPeriodic))
        {
            List<Op> tops;
            try { tops = OpParser.Parse(t.Body); } catch (FormatException) { continue; }
            if (tops.Any(o => o.Kind is OpKind.Give or OpKind.Send && string.Equals(o.Target, first.Target, StringComparison.OrdinalIgnoreCase)))
                src.Add(t.PeriodUs);
        }
        return src.Count == 0 ? 0 : src.Min();
    }

    static string Join(string a, string b) => string.IsNullOrEmpty(a) ? b : a + " / " + b;
}
