namespace RtosSim.Core;

/// <summary>
/// マイコンの性能表。クロック・Flash・RAM・FPU はメーカー公開情報(出典は Sources)。
/// STM32 のクロック・RAM は ST のデータシート(検索で照合)、FPU・MPU・Flash 末尾番地は ST の CMSIS ヘッダー(SourceUrl)で確認。
/// 消費電流の RunMa / SleepMa は「省電力の比べ方を見るための仮の値」で、製品の保証値ではない(nRF52840 だけ公表値)。
/// </summary>
public sealed record DeviceProfile(
    string Id,
    string Name,
    string Core,
    double Mhz,
    int FlashKb,
    int RamKb,
    string Fpu,
    int MpuRegions,
    uint FlashBase,
    uint RamBase,
    double RunMa,
    double SleepMa,
    double WakeUs,
    bool IsCurrentAssumed,
    string Typical,
    string Note,
    string SourceUrl)
{
    public bool HasFpu => !Fpu.StartsWith("なし");
    public override string ToString() => $"{Name}({Core} {Mhz:0}MHz / RAM {RamKb}KB)";
}

public static class DeviceCatalog
{
    public static readonly IReadOnlyList<DeviceProfile> All = new[]
    {
        new DeviceProfile("stm32h743", "STM32H743", "Cortex-M7", 480, 2048, 1024, "倍精度", 16,
            0x08000000, 0x24000000, 100, 30, 5, true,
            "高性能フライトコントローラー(PX4 / ArduPilot の H7 系ボード)",
            "RAM は DTCM・AXI SRAM・SRAM1〜4 などに分かれる(ここでは AXI SRAM を主 RAM として描く)。480MHz はリビジョン V 以降(それ以前は 400MHz)。",
            "https://raw.githubusercontent.com/STMicroelectronics/cmsis_device_h7/master/Include/stm32h743xx.h"),
        new DeviceProfile("stm32f722", "STM32F722", "Cortex-M7", 216, 512, 256, "単精度", 8,
            0x08000000, 0x20000000, 50, 15, 5, true,
            "中級フライトコントローラー(Betaflight / INAV の F7 ボード)",
            "",
            "https://raw.githubusercontent.com/STMicroelectronics/cmsis_device_f7/master/Include/stm32f722xx.h"),
        new DeviceProfile("stm32f405", "STM32F405", "Cortex-M4", 168, 1024, 192, "単精度", 8,
            0x08000000, 0x20000000, 40, 12, 5, true,
            "定番の F4 フライトコントローラー、ラジコンの受信・制御基板",
            "RAM 192KB のうち 64KB は CPU からしか使えない CCM(0x10000000・DMA 不可)。",
            "https://raw.githubusercontent.com/STMicroelectronics/cmsis_device_f4/master/Include/stm32f405xx.h"),
        new DeviceProfile("rp2040", "RP2040", "Cortex-M0+ ×2", 133, 0, 264, "なし", 8,
            0x10000000, 0x20000000, 25, 6, 10, true,
            "ラジコンカーの自作制御・ホビー用(Raspberry Pi Pico)",
            "Flash は外付け(XIP で 0x10000000 から読む)。FPU なしのため浮動小数点はソフト演算で重い。",
            "https://www.raspberrypi.com/documentation/microcontrollers/microcontroller-chips.html"),
        new DeviceProfile("rp2350", "RP2350", "Cortex-M33 ×2", 150, 0, 520, "単精度", 8,
            0x10000000, 0x20000000, 25, 6, 10, true,
            "ラジコン・小型ロボット(Raspberry Pi Pico 2)",
            "Flash は外付け。Arm コアと RISC-V コアを切り替えられる。",
            "https://www.raspberrypi.com/documentation/microcontrollers/microcontroller-chips.html"),
        new DeviceProfile("nrf52840", "nRF52840", "Cortex-M4", 64, 1024, 256, "単精度", 8,
            0x00000000, 0x20000000, 3.3, 0.0015, 15, true,
            "電池で動く小型センサー端末(BLE / Thread / Zigbee)",
            "Zephyr の代表的な対象。動作 52µA/MHz・System ON アイドル 1.5µA(3V)は Nordic の公表値、起床 1 回 15µs は仮定。",
            "https://docs.nordicsemi.com/r/bundle/ps_nrf52840/page/keyfeatures_html5.html"),
    };

    public static DeviceProfile Get(string id) =>
        All.FirstOrDefault(d => d.Id == id) ?? All[0];
}
