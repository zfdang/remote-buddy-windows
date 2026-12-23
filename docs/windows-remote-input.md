# Windows 遥控器输入实现

所有已配置并就绪的遥控器默认经 **Frida Gadget 驱动宿主 `WUDFHost.exe` Hook** 采集普通按键。Hook 对目标遥控器的 HID 报告**一律就地清零并上报原始报告给 App**，由 App 按设备型号解码、执行映射或五键直通；系统原生 HID 不再产生按键，物理 PC 键盘完全不受影响。实现见 [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md)。

## 输入链路

```text
BLE HID 报告 → WUDFHost.exe 内单 Gadget Hook（HOGP 回调 / UMDF_COPY_IOCTL）
             → 按 MAC 归属到具体遥控器，整包清零（intercepted=True）
             → 原始报告 + source_key 经本地回环送 App
             → 按型号 DecodeHidReport / 键盘·Consumer usage 解码
             → 按蓝牙地址路由：直通五键发配置键码 KeyDown/KeyUp，其余执行映射动作
```

- 语音键与麦克风走独立的 WinRT GATT **ATVV** 路径，与 HID 报告无关，因此普通键 Hook 状态不影响语音握手。
- 管理员权限与内置 `hidovergatt.dll` 布局命中是完整拦截的前提；未满足时界面显示对应降级状态。
- Hook 生效期间 `MainViewModel` 忽略 Raw Input / `HidDeviceReader` 事件（`native HID disabled (hook-only)`），避免双重触发。

## 各型号覆盖

| 遥控器 | Hook 报告路径 | 解码实现 | 真机状态 |
| --- | --- | --- | --- |
| 小米 RC001 / RC003 | HOGP 8B 键盘报告（`0xF1` 返回、`0x80`/`0x81` 音量） | `XiaomiProtocol.TryParseReport` + `HidKeyboardUsageMap.MapKeyboardUsage` | RC003 Windows 11 已验证 |
| Google G9N9N | HOGP 8B 索引 / 1B 短包 / 2–3B Consumer Usage | `G9N9NProtocol.TryParseReport` | Windows 11 已验证 |
| Google GY3LE | 同 G9N9N，`0x0089`/`0x0189`/`0x0079`/`0x022A` 归 `Custom` | `GoogleGY3LERemote.DecodeHidReport` | 协议单测覆盖，Windows 真机待补 |
| ZTKA-IR57 | Report ID 1（6B 音量）/ Report ID 2（2B 紧凑键码） | `ZTKAIR57Protocol.TryDecodeReport` → G9N9N 回退 | 协议单测覆盖，Windows 真机待补 |
| G10S Pro BT | `UMDF_COPY_IOCTL` 9B 键盘 / 3B Consumer，或 HOGP | `G10SProBTProtocol` + `HidKeyboardUsageMap` | Windows 11 已验证（含添加向导） |
| T1-Remote | 9B 键盘、3/5B Consumer、2B System、4/5B Mouse/Vendor | `T1RemoteProtocol.TryParseReport` | 协议单测覆盖，Windows 真机待补 |

G9N9N 各硬件批次的报文编码与历史抓包见 [G9N9N 多版本兼容性与诊断日志指南](g9n9n-compatibility.md)，小米键码见 [小米 RC003 按键说明](xiaomi-rc003-buttons.md)，G10S 见 [G10S Pro BT 按键与 Windows 报告](g10s-pro-bt-buttons.md)。

## 连接、身份与按键路由

1. 每台遥控器按蓝牙地址维护独立的 BLE／ATVV 连接，映射页的设备选择决定正在编辑哪一份配置。
2. `WudfHostLocator` 按 `ContainerID` 与 MAC 定位承载该设备的 `WUDFHost.exe` PID（`HostPid` 兼容 DWORD/QWORD），多台同宿主设备共享一个 Gadget，通过 `source_key` / `mac_hex` 分发。
3. 相同 MAC 同时登记正序与反序，兼容不同固件字节序；心跳 `hogp_diag.mac_mismatches` 中的高计数多为同宿主其他蓝牙 HOGP 设备噪声，`mac_matches` 与 `reports_emitted` 才是目标设备指标。
4. 按下／松开按蓝牙地址交给映射层，去重、单击、双击、长按和连发状态都按实体维护；断开设备会取消挂起手势并释放 Hook 中按住的键。

入口文件：[WudfHostLocator.cs](../src/RemoteBuddy.Platform.Windows/Input/WudfHostLocator.cs)、[WudfGadgetScript.cs](../src/RemoteBuddy.Platform.Windows/Input/WudfGadgetScript.cs)、[WudfHidTapReceiver.cs](../src/RemoteBuddy.Platform.Windows/Input/WudfHidTapReceiver.cs)、[MainViewModel.WudfTap.cs](../src/RemoteBuddy.App/ViewModels/MainViewModel.WudfTap.cs)。

## 映射与直通语义

- 配置升为 **v2**，升级时忽略并重建旧按键映射；不再提供「恢复直通」按钮。
- **直通仅支持 `Up/Down/Left/Right/Ok` 五键**，可配置发送给系统的键码（Ok 默认 `Space`）。Hook 始终清零不发键；App 对直通键按配置键码发 `KeyDown`/`KeyUp`（500 ms 初始延迟 + 83 ms 连发），不执行映射。
- 其余按键均执行默认或自定义映射；双击／长按的「清除设置」只恢复该手势为未设置。
- 导航键、确认、音量加减与部分电源键默认启用长按连发；「恢复所有按键的默认映射」按当前型号重建单击／双击／长按配置。
- 详见 [按键监听与快捷键注入规范](input-and-hotkeys.md)。

## 多遥控器共用语音输出

麦克风空闲时，先取得语音占用权的遥控器开始会话，占用覆盖开麦、音频输出与收尾；另一只遥控器的语音键既不会开新会话，也不会结束当前会话，普通键仍按各自映射工作。ATVV 音频经 IMA ADPCM 解码为 16 kHz PCM，由 WASAPI 写入 VB-CABLE，目标输入法从虚拟麦克风采集。参见 [虚拟音频与驱动](virtual-audio-and-driver.md)。

## 诊断与验证

- 关键日志：`Matched built-in hidovergatt.dll layout`（确认布局命中）、`WUDFHost Gadget enable ack`、`WUDFHost HOGP report: len=..., intercepted=True, raw=...`、`WUDFHost keyboard/consumer event`、`Ordinary button decoded ... source=WudfTap`、`Gadget heartbeat hogpState=ready, bufferFailures=0`。
- 若出现「语音正常、普通键全无响应」，先检查管理员权限与 `hogpLayout=True` / `hogpState=ready`，再核对对应型号的 HOGP 原始 hex 是否被 `DecodeHidReport` 识别。
- 新硬件或未验证批次可用「新遥控器探测」的 WUDF Hook 采集导出原始 `hogp_report` 报文；探测期间主 App 自动暂停自身 Hook。
- 自动化回归：`WudfHidTapTests.cs`（脚本策略、copy 全清零、同宿主多目标）与 `MainViewModelTests.cs`（G9N9N / GY3LE / ZTKA-IR57 / T1 HOGP 端到端分派）。
