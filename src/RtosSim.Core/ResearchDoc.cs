using System.Net;
using System.Text;

namespace RtosSim.Core;

/// <summary>調査メモ(事前の情報収集の結果)を 1 枚の HTML にする。外部リンクはすべて新しいタブで開く。</summary>
public static class ResearchDoc
{
    static string E(string s) => WebUtility.HtmlEncode(s);
    static string Link(string url, string? text = null) => $"<a href=\"{E(url)}\" target=\"_blank\" rel=\"noopener\">{E(text ?? url)}</a>";

    /// <summary>シミュレーターの中で「仮定」として置いた値の一覧。</summary>
    public static readonly IReadOnlyList<(string Item, string Value, string Why)> Assumptions = new[]
    {
        ("各処理のサイクル数(台本の compute)", "シナリオごとに設定", "動きを比べるための仮の値。実機で測った値に置き換えて使う。"),
        ("コンテキスト切替", "200 サイクル(既定)", "PendSV の命令数(切替の中身タブ)にカーネルの選択処理を足した概算。"),
        ("ティック処理", "150 サイクル(既定)", "時刻を進めて起床判定をする処理の概算。"),
        ("カーネル API 1 回", "120 サイクル(既定)", "give/take/lock などの概算。"),
        ("割り込みの出入り", "24 サイクル(既定)", "Cortex-M4 の入口最大 12・復帰 12 サイクル(待ちなしメモリ)を足した値。"),
        ("切替で積む文脈", "68 B / FPU 使用時 204 B", "ハード 8 語 + R4〜R11(+EXC_RETURN)、FPU は 26 語枠 + S16〜S31。"),
        ("消費電流(nRF52840 以外)", "端末表の RunMa / SleepMa", "比べるための仮の値。nRF52840 は Nordic 公表の 52µA/MHz・1.5µA を使用。"),
        ("起床 1 回の余分", "5〜15µs 分の動作電流", "眠りから戻る時間の仮定。"),
        ("TCB の大きさ", "100 B", "設定によって変わる。ヒープ量の試算に使用。"),
        ("Flash / RAM の各部の大きさ", "起動とメモリ配置タブの * 印", "ビルド後のマップファイルで確かめる。"),
        ("起動の各段の時間", "起動とメモリ配置タブの * 印", "SHA-256 25 サイクル/バイト・ECDSA 400 万サイクル・PLL 0.5ms・IMU 安定 50ms など。"),
        ("制御対象", "ロール 1 軸 / 自転車モデル", "OS の遅れが制御にどう響くかを見るための最小モデル(交差周波数・位相余裕から遅れ余裕を計算)。"),
    };

    public static string Html()
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"ja\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.AppendLine("<title>小型デバイス OS 開発 事前調査メモ(仮案)</title><style>");
        sb.AppendLine("body{font-family:'Yu Gothic UI','Meiryo',sans-serif;margin:0;background:#f7f8fa;color:#212529;line-height:1.75}");
        sb.AppendLine("main{max-width:1100px;margin:0 auto;padding:24px 20px 60px}h1{font-size:1.6em;margin:.2em 0}h2{border-left:6px solid #2563eb;padding-left:10px;margin-top:2em}");
        sb.AppendLine("table{border-collapse:collapse;width:100%;background:#fff;font-size:.92em;margin:.6em 0}th,td{border:1px solid #dde2e8;padding:6px 8px;vertical-align:top;text-align:left}th{background:#eef2f7}");
        sb.AppendLine(".note{background:#fff8e6;border:1px solid #f2d28b;padding:10px 14px;border-radius:6px}.muted{color:#6c757d;font-size:.9em}a{color:#1d4ed8;word-break:break-all}");
        sb.AppendLine("</style></head><body><main>");
        sb.AppendLine("<h1>小型デバイス OS 開発 事前調査メモ(仮案)</h1>");
        sb.AppendLine($"<p class=\"muted\">ドローン・ラジコンカー・小型センサー端末向け OS(RTOS)の開発をシミュレートするための事前調査。一次情報で確かめた日: {Knowledge.AsOf}</p>");
        sb.AppendLine("<p class=\"note\">この資料とシミュレーターは<strong>仮案</strong>です。OS の仕組み・版数・既定値は出典で確かめた事実、処理時間や電流などは比べるための<strong>仮定</strong>として分けて書いています(末尾の「仮定の一覧」)。</p>");

        foreach (var ch in Knowledge.Chapters)
        {
            sb.AppendLine($"<h2>{E(ch.Title)}</h2>");
            foreach (var p in ch.Paragraphs) sb.AppendLine($"<p>{E(p)}</p>");
        }

        sb.AppendLine("<h2>RTOS・OS の最新版(2026-10-11 時点)</h2><table><tr><th>名前</th><th>最新版</th><th>日付</th><th>方式</th><th>使われ方</th><th>メモ</th><th>出典</th></tr>");
        foreach (var o in Knowledge.Oses)
            sb.AppendLine($"<tr><td>{E(o.Name)}</td><td>{E(o.Version)}</td><td>{E(o.Date)}</td><td>{E(o.Style)}</td><td>{E(o.UsedBy)}</td><td>{E(o.Note)}</td><td>{Link(o.Url, "開く")}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<h2>飛行制御ソフトと、その下の OS</h2><table><tr><th>名前</th><th>最新版</th><th>日付</th><th>構成</th><th>対象</th><th>メモ</th><th>出典</th></tr>");
        foreach (var o in Knowledge.Autopilots)
            sb.AppendLine($"<tr><td>{E(o.Name)}</td><td>{E(o.Version)}</td><td>{E(o.Date)}</td><td>{E(o.Style)}</td><td>{E(o.UsedBy)}</td><td>{E(o.Note)}</td><td>{Link(o.Url, "開く")}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<h2>マイコン</h2><table><tr><th>マイコン</th><th>コア</th><th>MHz</th><th>Flash</th><th>RAM</th><th>FPU</th><th>MPU 領域</th><th>用途</th><th>メモ</th><th>出典</th></tr>");
        foreach (var d in DeviceCatalog.All)
            sb.AppendLine($"<tr><td>{E(d.Name)}</td><td>{E(d.Core)}</td><td>{d.Mhz:0}</td><td>{(d.FlashKb > 0 ? d.FlashKb + "KB" : "外付け")}</td><td>{d.RamKb}KB</td><td>{E(d.Fpu)}</td><td>{d.MpuRegions}</td><td>{E(d.Typical)}</td><td>{E(d.Note)}</td><td>{Link(d.SourceUrl, "開く")}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine($"<h2>確かめた事実と出典({Knowledge.Sources.Count} 件)</h2><table><tr><th>項目</th><th>事実</th><th>出典</th></tr>");
        foreach (var s in Knowledge.Sources)
            sb.AppendLine($"<tr><td>{E(s.Topic)}</td><td>{E(s.Fact)}</td><td>{Link(s.Url)}</td></tr>");
        sb.AppendLine("</table>");
        sb.AppendLine("<p class=\"muted\">確認できなかった点: PREEMPT_RT の対応アーキテクチャの一次資料、NuttX のスポラディック方式の定数名、Betaflight の MCU ごとの PID 分周の既定値、ArduPilot の MAVLink 送信頻度の既定値、DShot のチェックサム式、Cortex-M3 固有の割り込み遅延。st.com は取得できず、STM32 の数値は ST の CMSIS ヘッダー(GitHub)と検索結果で照合した。</p>");

        sb.AppendLine("<h2>シミュレーターのシナリオ</h2><table><tr><th>シナリオ</th><th>内容</th><th>見どころ</th><th>試してみる</th></tr>");
        foreach (var sc in ScenarioCatalog.All)
            sb.AppendLine($"<tr><td>{E(sc.Title)}</td><td>{E(sc.Summary)}</td><td>{E(sc.Lesson)}</td><td>{E(sc.TryThis)}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<h2>仮定の一覧(実測ではない値)</h2><table><tr><th>項目</th><th>値</th><th>理由・扱い</th></tr>");
        foreach (var (item, value, why) in Assumptions)
            sb.AppendLine($"<tr><td>{E(item)}</td><td>{E(value)}</td><td>{E(why)}</td></tr>");
        sb.AppendLine("</table>");
        sb.AppendLine("</main></body></html>");
        return sb.ToString();
    }
}
