using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using RtosSim.Core;

namespace RtosSim.App;

sealed partial class MainForm
{
    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    /// <summary>主な画面を順に開いて PNG に保存する(説明書・README 用)。</summary>
    internal void CaptureAll(string dir)
    {
        Directory.CreateDirectory(dir);
        var n = 0;
        void Shot(string name, string scenario, int tab, Action? setup = null)
        {
            if (_sc.Id != scenario) LoadScenario(scenario);
            setup?.Invoke();
            Tabs.SelectedIndex = tab;
            Refresh();
            Application.DoEvents();
            Thread.Sleep(150);
            Application.DoEvents();
            using var bmp = new Bitmap(Width, Height);
            using (var g = Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                PrintWindow(Handle, hdc, 2);
                g.ReleaseHdc(hdc);
            }
            n++;
            bmp.Save(Path.Combine(dir, $"{n:00}_{name}.png"), ImageFormat.Png);
        }

        Shot("概要_ドローン基本", "drone-basic", 0);
        Shot("タイムライン_ドローン基本", "drone-basic", 1, () => _timeline.SetView(0, 12_000_000));
        Shot("設定とタスク", "drone-basic", 2);
        Shot("タイムライン_優先度逆転", "drone-inversion", 1);
        Shot("制御_優先度逆転_継承なし", "drone-inversion", 4);
        Shot("制御_優先度逆転_継承あり", "drone-inversion", 4, () => { _mutex.SelectedIndex = (int)MutexProtocol.InheritanceSimple; RunNow(); });
        Shot("タイムライン_継承あり", "drone-inversion", 1, () => { if (_res?.Marks.FirstOrDefault(m => m.Kind == MarkKind.PrioBoost) is { Text: not null } m) _timeline.SetView(m.TimeNs - 1_000_000, 4_000_000); });
        Shot("解析_優先度逆転", "drone-inversion", 3, () => { _mutex.SelectedIndex = (int)MutexProtocol.None; RunNow(); });
        Shot("概要_遅いマイコン", "drone-slow", 0);
        Shot("解析_RMとEDF", "rm-edf", 3);
        Shot("タイムライン_RM", "rm-edf", 1, () => _timeline.ShowAll());
        Shot("タイムライン_EDF", "rm-edf", 1, () => { _policy.SelectedIndex = (int)SchedPolicy.Edf; RunNow(); _timeline.ShowAll(); });
        Shot("制御_ラジコンカー", "car-basic", 4);
        Shot("タイムライン_割り込み嵐", "car-storm", 1, () => _timeline.SetView(399_000_000, 1_500_000));
        Shot("概要_ティック1000Hz", "sensor-tick", 0);
        Shot("概要_ティックレス", "sensor-tickless", 0);
        Shot("タイムライン_スタックあふれ", "stack-overflow", 1);
        Shot("メモリ_スタックとヒープ", "stack-overflow", 5);
        Shot("タイムライン_デッドロック", "deadlock", 1, () => _timeline.SetView(15_000_000, 20_000_000));
        Shot("切替の中身_入口", "drone-basic", 6, () => { _swFpu.Checked = false; _swSteps.SelectedIndex = 1; });
        Shot("切替の中身_FPU", "drone-basic", 6, () => { _swFpu.Checked = true; _swSteps.SelectedIndex = 4; });
        Shot("起動とメモリ配置", "car-basic", 7, () => { _bootloader.Checked = true; });
        Shot("コード生成", "drone-basic", 8, () => _codeFiles.SelectedIndex = 1);
        Shot("調査メモ", "drone-basic", 9);
    }
}
