# G10S Pro BT 按键、HID 报告与 Windows 处理策略

本文记录 G10S Pro BT（`G10_REMOTE`）在 Windows 11 上的 HID 集合、按键报告、Hook 拦截/映射链路与系统级边界。2026-12-24 在真机（`961B5CF862EB`、`v26-12-24.432`）完成添加向导与全键链路验证；同日真机探测（[#202](https://github.com/zfdang/remote-buddy-windows/issues/202)，`v26-12-24.443`）证实 COL03 电源报告与 COL04 飞鼠报告均可被 WUDFHost Hook 捕获。据此**电源键由应用接管并默认 `Disabled`（未配置，防止误触睡眠，可自由重映射为系统电源等动作）；飞鼠（COL04）为内置 non-managed（非托管）报告类，Hook 不拦截不清零，保留 Windows 原生鼠标行为**。

## 1. 设备识别

- VID `620A`、PID `0407`——与 T1 飞鼠遥控器**完全共用**，因此不能仅凭 VID/PID 推断型号。
- 应用按蓝牙名称（`G10_REMOTE`、`G10-REMOTE`、`G10 remote`、`G10S Pro BT`、`G10S Pro` 等）与 HID 路径关键字（`G10_REMOTE`、`G10-REMOTE`、`G10S`）识别，见 [G10SProBTProtocol.cs](../src/RemoteBuddy.Core/Protocols/G10SProBTProtocol.cs) 与 [G10SProBTDefinition.cs](../src/RemoteBuddy.Core/Remotes/G10SProBT/G10SProBTDefinition.cs)。
- 硬件 PnP 细化不会把已识别的 `G10SProBT` 覆盖回 `T1Remote`。

## 2. Windows HID 集合枚举

真机 PnP 枚举出 5 个集合（`HID\{00001812-...}_DEV_VID&01620A_PID&0407_REV&0000_961B5CF862EB&COL01..COL05`）：

| 集合 | Windows 设备 | 用途页 / Usage | 承载内容 | 当前处理 |
| --- | --- | --- | --- | --- |
| COL01 | HID Keyboard Device | `0x01 / 0x06` | Report 1 键盘（方向、确认、菜单、翻页、删除、语音长按） | `WUDFHost.exe` Hook 9B 键盘 / HOGP 全清零并上报 App |
| COL02 | HID-compliant consumer control device | `0x0C / 0x01` | Report 2 消费控制（返回、主页、媒体、音量） | `WUDFHost.exe` Hook 3B Consumer / HOGP 全清零并上报 App |
| COL03 | HID-compliant system controller | `0x01 / 0x80` | Report 3 `0x81 SystemPowerDown`（电源） | HOGP 1B 与 `UMDF_COPY_IOCTL` 2B 全清零并上报 App，默认 `Disabled`（未配置，不触发睡眠） |
| COL04 | HID-compliant mouse | `0x01 / 0x02` | Report 4 飞鼠移动/左键 | **non-managed（Hook 不处理）**（`non_managed_report_ids=[0x04]`、`non_managed_hogp_lengths=[5]`）；协议忽略，不解码为 `RemoteButton`，Windows 原生鼠标可用 |
| COL05 | HID-compliant vendor-defined device | 厂商自定义 | Report `0x5A` | 协议主动忽略 |

## 3. 按键与 HID 报告对照

### 3.1 COL01 键盘（Report ID `0x01`，8 字节裸包或 9 字节带 ID，第 2..7 字节为 6 键滚动槽）

| 按键 | HID Keyboard Usage | Windows VKey（清零前） | 当前处理 |
| --- | --- | --- | --- |
| 上 / 下 / 左 / 右 | `0x52 / 0x51 / 0x50 / 0x4F` | `0x26 / 0x28 / 0x25 / 0x27` | Hook 清零，App 按默认映射输出；可设为五键直通 |
| 确认 OK | `0x28` | `0x0D` | 同上（Ok 直通默认发 `Space`；开启飞鼠时左键由硬件 Report 4 处理） |
| 菜单 Menu | `0x65` | `0x5D` (`VK_APPS`) | Hook 清零，App 打开常用语面板 |
| 翻页 PageUp / PageDown | `0x4B / 0x4E` | `0x21 / 0x22` | Hook 清零，App 执行映射 |
| 删除 Delete | `0x2A` (Backspace) | `0x08` | Hook 清零，App 执行映射 |
| 语音长按槽 | `0xAA` | — | 仅由协议识别为 `voiceHoldPressed` |

### 3.2 COL02 消费控制（Report ID `0x02`，2/3/5 字节，小端 Usage）

| 按键 | HID Consumer Usage | Windows 注入 VKey（清零前） | 当前处理 |
| --- | --- | --- | --- |
| 返回 Back | `0x0224` | `0xA6` (`VK_BROWSER_BACK`) | Hook 清零，App 执行映射 |
| 主页 Home | `0x0223` | `0xAC` (`VK_BROWSER_HOME`) | Hook 清零，App 执行映射 |
| 静音 Mute | `0x00E2` | `0xAD` | Hook 清零，App 执行映射 |
| 音量加 / 减 | `0x00E9 / 0x00EA` | `0xAF / 0xAE` | Hook 清零，App 执行映射 |
| 播放／暂停 | `0x00CD` | `0xB3` | Hook 清零，App 执行映射 |
| 语音搜索 | `0x0221` (AC Search) | `0xAA` | 与 ATVV 并行，解码器主动忽略，避免清掉其他按住键 |

### 3.3 COL03 系统控制、COL04 飞鼠、COL05 厂商

| 来源 | 报告 | 含义 | 当前处理 |
| --- | --- | --- | --- |
| COL03 | `03 81` 或单字节 `81` | `SystemPowerDownUsage` → `RemoteButton.Power` | Hook 清零（`hogp_report 1B` + `raw_copy_report 2B`），App 解码，默认 `Disabled`（未配置）；映射编辑器可自由重映射 |
| COL04 | Report 4 | 飞鼠移动与左键 | **non-managed**（`non_managed_report_ids=[0x04]`、`non_managed_hogp_lengths=[5]`）；协议忽略移动流，Windows 原生鼠标可用 |
| COL05 | Report `0x5A` | 厂商自定义 | 协议主动忽略 |

### 3.4 语音键

G10S Pro BT 语音走独立 ATVV GATT 路径，点按免提（再按一次停止），同时并行上报 `0x0221` AC Search 与键盘槽 `0xAA`；应用通过 ATVV 管理会话，不把语音键当作普通映射键。

## 4. 当前拦截与派发链路

`WUDFHost.exe` 内单 Frida Gadget 按 PnP `HostPid` / `ContainerID` / 蓝牙 MAC 认领该设备。内置区分 **non-managed（非托管）** 与 **managed（托管）**，规则预置在设备定义中，不随映射配置变化：

- **non-managed 报告类**（本设备当前只有 COL04 飞鼠：`UMDF_COPY_IOCTL` Report ID `0x04`、`HOGP` 5B 移动流）：Hook 完全不改动原始缓冲区（`intercepted=False, non_managed=True`），直接交给 Windows 原生处理，App 也不解码。
- **managed 报告**（COL01/02/03）：在 HOGP 回调与 `UMDF_COPY_IOCTL` 两条路径上**整包清零并上报清零前的原始报文**（`intercepted=True`），系统收不到有效输入；Hook 不向系统发送按键，App 是唯一输出方，managed 内部再分为 **passthrough（按键直通）** 与 **其他映射**：

1. `WudfHidTapReceiver.HandleKeyboardReport` / `HandleConsumerReport` 将清零前的 usage 解码为 `RemoteButton`（不再按 usage 白名单过滤）；HOGP 报告则交给 `G10SProBTProtocol.TryParseReport`。
2. `MainViewModel.HandleDeviceButton` 按蓝牙地址分发：非直通键执行 v2 默认/自定义映射；仅 `Up/Down/Left/Right/Ok` 五键可设为直通，由 App 按可配置键码发送 `KeyDown`/`KeyUp` 与连发。
3. Hook 生效时 Raw Input / 直接 HID 事件被忽略，避免双重触发；物理 PC 键盘完全不受影响。
4. 电源（COL03）由 Hook 清零后交给 App，默认 `Disabled`（未配置），不自动触发睡眠；若需在映射中启用睡眠，可选 `SystemPower` 动作（通过 `powrprof!SetSuspendState(false, false, false)` 实现）；飞鼠（COL04）因协议未定义对应 `RemoteButton` 而属于 non-managed，Hook 不处理，保留 Windows 原生鼠标与「飞鼠开启时 OK 作左键」行为。

### 当前默认映射（`CreateDefaultMappings`）

| 按键 | 单击 | 长按 | 说明 |
| --- | --- | --- | --- |
| Power | Disabled（未配置） | Disabled | Hook 清零后由 App 接管，默认不触发睡眠、可自由重映射；飞鼠（COL04）为 non-managed，Hook 不处理 |
| PlayPause | 播放／暂停 | Disabled | Hook 清零后由 App 输出 |
| Back | Esc | Disabled | 与 Home 共用物理键，长按由固件发 Home |
| Home | TaskView (Win+Tab) | Disabled | Hook 清零后由 App 输出 |
| Menu | 常用语 | Disabled | Hook 清零；长按由硬件切换背光 |
| VolumeUp / VolumeDown / Mute | 音量加 / 减 / 静音 | 音量键连发 | Hook 清零后由 App 输出 |
| ↑↓←→、PageUp/Down、Delete | 对应方向键 / 翻页 / 退格 | 方向键、PageUp/Down 与 Delete 长按连发 | Hook 清零后由 App 输出；其中方向键与 OK 可设为可配置键码直通 |
| OK | 回车 | 发送（Ctrl+Enter / `CommandReturn`） | Hook 清零后由 App 输出 |
| Voice | — | — | 固定用于遥控器麦克风 |

## 5. 真机验证记录

- **2026-12-23**：核对 5 个 HID 集合与报告码表，确认电源键由内核直接处理，默认改 `Disabled` 并在映射编辑器锁定；菜单键曾因旧 `WH_KEYBOARD_LL` 阻断 `WM_INPUT` 导致常用语不触发。
- **2026-12-24**：该问题已随新架构消除。添加向导阶段 9B 键盘报告经 `UMDF_COPY_IOCTL` 全清零并上报（此前该通道仅按 usage 白名单选择性抑制，导致方向键/OK 在向导中无响应）；修复后 `Ordinary button decoded ... source=WudfTap, button=Ok` → `routed to wizard`，向导 Step2→3→4 与保存 v2 配置全部通过，35 条 HOGP 报告均为 `intercepted=True`，无 `native HID disabled (hook-only)` 丢弃。
- **2026-12-24（[#202](https://github.com/zfdang/remote-buddy-windows/issues/202) 探测验收）**：`probe_schema=2` 真机记录 17 键 `captured=17, no_response=0`。电源键 `hogp_report 1B hex=01` 与 `raw_copy_report 2B hex=03 00` 均 `intercepted=true`，释放 `1B hex=00`，`hid_events=0 win_key_events=0`，系统未睡眠；飞鼠键 `hogp_report 5B` / `raw_copy_report 6B` 同样全清零，`hid_events=0 win_key_events=0`。据此推翻 12-23 关于「电源由内核独占、用户态不可拦截」的假设，电源键改为可配置并默认映射 `SystemPower`；飞鼠键属于内置 non-managed 报告类，Hook 不再清零其报告（`non_managed=True`），恢复 Windows 原生鼠标行为。同日后续按用户要求把电源键默认改为 `Disabled`（未配置，仍由 Hook 拦截以防误触睡眠），并将 OK 长按默认设为发送（`CommandReturn` / Ctrl+Enter）。

详见 [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md) 与 [Windows 遥控器输入实现](windows-remote-input.md)。

## 6. 参考实现

- 协议与报告解析：[G10SProBTProtocol.cs](../src/RemoteBuddy.Core/Protocols/G10SProBTProtocol.cs)
- 设备定义与默认映射：[G10SProBTDefinition.cs](../src/RemoteBuddy.Core/Remotes/G10SProBT/G10SProBTDefinition.cs)
- Hook 脚本与接收器：[WudfGadgetScript.cs](../src/RemoteBuddy.Platform.Windows/Input/WudfGadgetScript.cs)、[WudfHidTapReceiver.cs](../src/RemoteBuddy.Platform.Windows/Input/WudfHidTapReceiver.cs)
- 电源动作派发与系统睡眠：[MainViewModel.cs](../src/RemoteBuddy.App/ViewModels/MainViewModel.cs)、[NativeInputSender.cs](../src/RemoteBuddy.Platform.Windows/Input/NativeInputSender.cs)
- 输入分层背景：[Windows 蓝牙遥控器输入分层](windows-ble-input-layers.md)、[按键监听与快捷键注入规范](input-and-hotkeys.md)
- 原生键盘键拦截方案评估：[Windows 原生键盘键拦截方案调研与评估](windows-keyboard-interception-options.md)
