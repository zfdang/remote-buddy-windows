# 小米 RC003 按键与 Windows 报告

本文记录 2026-11-23 在 Windows 11 上验证的小米蓝牙语音遥控器 RC003，VID `2717`、PID `32B8`，应用中也可能显示为 `MI RC`。其他型号、固件的 GATT 属性和报告格式需要另行实测。

## 普通键采集

RC003 的所有普通键由 `WUDFHost.exe` 内 Frida Gadget 按 `ContainerID` / `HostPid` / 蓝牙 MAC 认领，HOGP 回调对 8 字节键盘报告**整包清零并上报原始报文**，不向系统发送原生按键；Hook 生效时 Raw Input / 直接 HID 事件被忽略。报告头两字节为修饰位和保留位，后六字节为键盘 Usage 槽。

| 按键 | HID Keyboard Usage | 报告（十六进制，按下） |
| --- | --- | --- |
| 上 / 下 / 左 / 右 | `0x52 / 0x51 / 0x50 / 0x4F` | 对应 Usage 位于第 3 字节 |
| 确认 / 菜单 | `0x28` / `0x65` | `00 00 28 00 00 00 00 00` / `00 00 65 00 00 00 00 00` |
| 返回 | `0xF1`（厂商私有码） | `00 00 F1 00 00 00 00 00` |
| 音量加 / 音量减 | `0x80` / `0x81`（厂商私有码） | `00 00 80 00 00 00 00 00` / `00 00 81 00 00 00 00 00` |
| 语音 | HID Usage `0x3E`（F5） | ATVV 语音会话走独立 GATT 路径 |
| 松开 | — | `00 00 00 00 00 00 00 00` |

`0xF1` / `0x80` / `0x81` 曾被 Windows 内核键盘驱动直接吞掉、Raw Input 与旧键盘钩子都看不到；现在由 Hook 清零后送 App 按 v2 映射输出，物理 PC 键盘不受影响。已在 Windows 11 真机逐键验证。实现见 `HidKeyboardUsageMap.ComputeSuppressedKeyboardUsages`（协议键盘码枚举）与 `WudfGadgetScript` HOGP / `UMDF_COPY_IOCTL` 路径。

## 语音键

这只 RC003 按下时可在 ATVV Control 特征值直接发送 `AudioStart`（`0x04`），无需预先收到 HID 语音键或 `StartSearch`。连接就绪且语音空闲时，应用接纳这条流，记录该次 Session ID。松开时实测收到 `AudioStop`（`0x00`）。若另一只设备正在使用语音，应用会拒绝本次会话，保留原来的占用。

## 默认映射

全部普通键默认经 Hook 进入 App 映射：方向、确认、菜单、主页（`Win+Tab`）、返回（`Esc`）、电源（`Backspace`）、音量控制及电视键媒体播放／暂停均有默认动作；音量增减和电源默认长按连发。只有 `Up/Down/Left/Right/Ok` 五键可设为「按键直通」（由 App 按可配置键码发 `KeyDown/KeyUp`，Ok 默认 `Space`），其余键不允许直通。配置升 v2，旧映射不再读取。

参见 [Windows 遥控器输入实现](windows-remote-input.md)。实现见 [WudfGadgetScript](../src/RemoteBuddy.Platform.Windows/Input/WudfGadgetScript.cs)、[HidKeyboardUsageMap](../src/RemoteBuddy.Platform.Windows/Input/HidKeyboardUsageMap.cs) 和[映射默认值](../src/RemoteBuddy.Core/Models/RemoteDevice.cs)。
