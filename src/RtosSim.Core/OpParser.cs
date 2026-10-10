using System.Globalization;

namespace RtosSim.Core;

/// <summary>
/// タスク本体の台本を読む。命令は「;」か改行で区切る。
/// <code>
/// compute 20        … 2万サイクル計算する(千サイクル単位)
/// compute 20~15%    … ±15% ばらつく
/// lock spi / unlock spi
/// take gyro_sem [待ち上限µs] / give att_sem
/// send log_q [待ち上限µs] / recv log_q [待ち上限µs]
/// delay 500         … 500µs 待つ(ティック単位に切り上げ)
/// stack 900         … ここでスタックを 900B 使っている
/// kick              … ウォッチドッグを蹴る
/// yield / hang
/// </code>
/// </summary>
public static class OpParser
{
    public static List<Op> Parse(string body)
    {
        var ops = new List<Op>();
        var lineNo = 0;
        foreach (var raw in body.Replace("\r", "").Split(new[] { ';', '\n' }))
        {
            lineNo++;
            var s = raw;
            var hash = s.IndexOf('#');
            if (hash >= 0) s = s[..hash];
            s = s.Trim();
            if (s.Length == 0) continue;
            var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var cmd = parts[0].ToLowerInvariant();
            try
            {
                ops.Add(cmd switch
                {
                    "compute" or "calc" => ParseCompute(parts),
                    "lock" => new Op(OpKind.Lock, Need(parts, 1)),
                    "unlock" => new Op(OpKind.Unlock, Need(parts, 1)),
                    "take" => new Op(OpKind.Take, Need(parts, 1), parts.Length > 2 ? Num(parts[2]) : -1),
                    "give" => new Op(OpKind.Give, Need(parts, 1)),
                    "send" => new Op(OpKind.Send, Need(parts, 1), parts.Length > 2 ? Num(parts[2]) : -1),
                    "recv" or "receive" => new Op(OpKind.Receive, Need(parts, 1), parts.Length > 2 ? Num(parts[2]) : -1),
                    "delay" => new Op(OpKind.Delay, "", Num(Need(parts, 1))),
                    "stack" => new Op(OpKind.Stack, "", Num(Need(parts, 1))),
                    "kick" => new Op(OpKind.Kick),
                    "hang" => new Op(OpKind.Hang),
                    "yield" => new Op(OpKind.Yield),
                    _ => throw new FormatException($"知らない命令 '{parts[0]}'"),
                });
            }
            catch (FormatException ex)
            {
                throw new FormatException($"{lineNo} 個目の命令「{s}」: {ex.Message}");
            }
        }
        return ops;
    }

    public static string Format(IEnumerable<Op> ops) => string.Join("; ", ops.Select(o => o.ToString()));

    static Op ParseCompute(string[] parts)
    {
        var a = Need(parts, 1);
        double jitter = 0;
        var tilde = a.IndexOf('~');
        if (tilde >= 0)
        {
            jitter = Pct(a[(tilde + 1)..]);
            a = a[..tilde];
        }
        else if (parts.Length > 2)
        {
            jitter = Pct(parts[2]);
        }
        var v = Num(a);
        if (v < 0) throw new FormatException("サイクル数が負です");
        if (jitter < 0 || jitter > 1) throw new FormatException("ばらつきは 0〜100% で指定します");
        return new Op(OpKind.Compute, "", v, jitter);
    }

    static double Pct(string s)
    {
        s = s.Trim().TrimStart('±', '~');
        var pct = s.EndsWith('%');
        var v = Num(s.TrimEnd('%'));
        return pct || v > 1 ? v / 100.0 : v;
    }

    static string Need(string[] parts, int i) =>
        parts.Length > i ? parts[i] : throw new FormatException("引数が足りません");

    static double Num(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new FormatException($"数値ではありません: {s}");
}
