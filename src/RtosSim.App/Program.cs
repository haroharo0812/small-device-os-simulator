namespace RtosSim.App;

static class Program
{
    /// <summary>
    /// 引数: --shots &lt;フォルダー&gt; で主な画面を PNG に保存して終了。--doc &lt;ファイル&gt; で調査メモの HTML を書き出して終了。--scenario &lt;id&gt; で最初に開くシナリオ。
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        var doc = Array.IndexOf(args, "--doc");
        if (doc >= 0 && doc + 1 < args.Length)
        {
            File.WriteAllText(args[doc + 1], Core.ResearchDoc.Html(), new System.Text.UTF8Encoding(false));
            return;
        }
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var form = new MainForm();
        var shots = Array.IndexOf(args, "--shots");
        var scenario = Array.IndexOf(args, "--scenario");
        if (scenario >= 0 && scenario + 1 < args.Length) form.LoadScenario(args[scenario + 1]);
        if (shots >= 0 && shots + 1 < args.Length)
        {
            var dir = args[shots + 1];
            form.Shown += (_, _) =>
            {
                form.CaptureAll(dir);
                form.Close();
            };
        }
        Application.Run(form);
    }
}
