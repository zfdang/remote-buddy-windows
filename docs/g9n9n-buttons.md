# G9N9N 按键与 Windows 报告

本文针对 VID `18D1`、PID `9450` 的 Chromecast Voice Remote（G9N9N）。同系列 GY3LE / ZTKA-IR57 的实机兼容性另行验证。

G9N9N 普通键属于 HID over GATT，由 `WUDFHost.exe` 内 Frida Gadget Hook `HogpGattAdapter::OnReportValueChanged` 按 6B 蓝牙 MAC（正/反序）认领：报告整包清零、不送达系统，原始字节上报 App 后按型号解码并执行映射或五键直通。详见 [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md)。

## 普通键采集

| 按键 | 索引（1 / 2 / 8 字节 Report 1） | Consumer Usage（Report 2 / `0x011B`） |
| --- | --- | --- |
| 电源 | `01` | `019E` |
| 播放／暂停 | `02` | `00CD` |
| 上、下、左、右 | `03 / 04 / 05 / 06` | `0042 / 0043 / 0044 / 0045` |
| 确认 | `07` | `0041` |
| 静音 | `08` | `00E2` |
| 菜单、主页、返回 | `09 / 0A / 0B` | `0221 / 0223 / 0224` |
| 音量加、音量减 | `0C / 0D` | `00E9 / 00EA` |
| YouTube、Netflix | `0E / 0F` | `0077 / 0078` |
| 自定义、输入源 | `10 / 11` | `0079 / 0089`（输入源还接受 `0189`） |

这张表列的是代码支持的键值。`G9N9NProtocol.TryParseReport` 支持 8 字节索引 `[idx, 0..0]`、1 字节短包 `[idx]`、2 字节索引 `[idx1, idx2]`、2/3 字节小端 Consumer Usage 及含 Report ID `1/2` 的 3 字节报告，并识别 `[0x00, 0x00, 0x00]` 等全零释放报告。2026-12 在 Windows 11 真机确认了当前批次 HOGP 报告全部 `intercepted=True`、按键与映射正常；其余批次（`0x0110 / 26.2`、`A0 / 26.6`、`A0 / 26.7`、`A3 / 26.0`、`HID 0x011B`、`ZTKA-IR57`）的报文编码见 [G9N9N 多版本兼容性与诊断日志指南](g9n9n-compatibility.md)，其中多数仅有协议单测或历史抓包证据，Windows Hook 真机验收待补。

Hook 命中需要 `hidovergatt.dll` SHA-256 位于内置 104 项布局表且 `hogpState=ready`；日志 `WUDFHost HOGP report: len=..., intercepted=True, raw=...` 可直接核对原始字节。未命中时仅剩 `UMDF_COPY_IOCTL` 9B 键盘 / 3B Consumer 兜底，短报告与 8B 索引批次会失效。语音键使用独立的 ATVV GATT 路径，不受 HID Hook 状态影响。

## 语音键

按下语音键时，设备可通过 ATVV Control 特征值发送 `StartSearch`（`0x08`）。应用取得语音占用后发送 `MIC_OPEN`，由 `AudioStart` 确认会话并提供 Session ID。普通按键报告缺失时，这条语音路径仍可工作。

默认智能模式以 700 毫秒区分短按与长按。短按松开触发的 `AudioStop` 会让应用尝试重开麦克风，进入免提，之后再按一次结束。长按松开则收尾并结束会话。设备设置也可选择按住说话模式。免提期间也会持续占用语音输出。实现见 [智能语音键状态机](../src/RemoteBuddy.Core/Protocols/G9N9NSmartToggleSession.cs)。

## 默认单击动作

| 实体键 | 默认动作 |
| --- | --- |
| 电源 | Backspace |
| 输入源 | 媒体播放／暂停 |
| 主页 | Win+Tab |
| 返回 | Esc |
| YouTube | Ctrl+R |
| Netflix | Ctrl+W |

默认长按仅为方向上、下、左、右、确认、音量加、音量减和电源键启用连发。连发重复该键的单击动作，确认键重复发送 Enter，电源键重复发送 Backspace。其他键默认没有长按动作。

新设备及「恢复所有按键的默认映射」使用这套配置（v2）。已保存的映射可在「按键映射」中单独编辑；只有 `Up/Down/Left/Right/Ok` 五键支持「按键直通」，由 App 按可配置键码发送 `KeyDown/KeyUp`。

参见 [G9N9N 多版本兼容性与诊断日志指南](g9n9n-compatibility.md) 和 [Windows 遥控器输入实现](windows-remote-input.md)。实现见 [G9N9N 协议](../src/RemoteBuddy.Core/Protocols/G9N9NProtocol.cs)、[WudfGadgetScript](../src/RemoteBuddy.Platform.Windows/Input/WudfGadgetScript.cs) 和 [蓝牙连接管理](../src/RemoteBuddy.Platform.Windows/Bluetooth/WinRtBluetoothManager.cs)。
