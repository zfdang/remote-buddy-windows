# G10S Pro BT 按键、HID 报告与 Windows 处理策略

本文记录 G10S Pro BT（`G10_REMOTE`）在 Windows 11 上的 HID 集合、按键报告、当前拦截/映射链路，以及「除电源键与飞鼠外全部由应用拦截」这一设计目标的现状与差距。2026-12-23 在真机（`961B5CF862EB`、`v26-12-23.402`，分支 `feat/g10s-pro-bt-remote`）完成逐键核对。

## 1. 设备识别

- VID `620A`、PID `0407`——与 T1 飞鼠遥控器**完全共用**，因此不能仅凭 VID/PID 推断型号。
- 应用按蓝牙名称（`G10_REMOTE`、`G10-REMOTE`、`G10 remote`、`G10S Pro BT`、`G10S Pro` 等）与 HID 路径关键字（`G10_REMOTE`、`G10-REMOTE`、`G10S`）识别，见 [G10SProBTProtocol.cs](../src/RemoteBuddy.Core/Protocols/G10SProBTProtocol.cs) 与 [G10SProBTDefinition.cs](../src/RemoteBuddy.Core/Remotes/G10SProBT/G10SProBTDefinition.cs)。
- 硬件 PnP 细化不会把已识别的 `G10SProBT` 覆盖回 `T1Remote`。

## 2. Windows HID 集合枚举

真机 PnP 枚举出 5 个集合（`HID\{00001812-...}_DEV_VID&01620A_PID&0407_REV&0000_961B5CF862EB&COL01..COL05`）：

| 集合    | Windows 设备                            | 用途页 / Usage   | 承载内容                                | 应用可见性                                  |
| ----- | ------------------------------------- | ------------- | ----------------------------------- | -------------------------------------- |
| COL01 | HID Keyboard Device                   | `0x01 / 0x06` | Report 1 键盘按键（方向、确认、菜单、翻页、删除、语音长按）  | Raw Input 键盘事件；blocked 后 WM_INPUT 随之消失 |
| COL02 | HID-compliant consumer control device | `0x0C / 0x01` | Report 2 消费控制（返回、主页、媒体、音量）          | Raw Input HID + HidDeviceReader + ETW  |
| COL03 | HID-compliant system controller       | `0x01 / 0x80` | Report 3 `0x81 SystemPowerDown`（电源） | **仅 Windows 内核电源管理器可见**                |
| COL04 | HID-compliant mouse                   | `0x01 / 0x02` | Report 4 飞鼠移动/左键                    | 系统鼠标；协议主动忽略                            |
| COL05 | HID-compliant vendor-defined device   | 厂商自定义         | Report `0x5A`                       | 协议主动忽略                                 |

Raw Input 只注册了 `0x0C/0x01`（Consumer）与 `0x01/0x06`（Keyboard），见 [RawInputReceiver.cs:417](../src/RemoteBuddy.Platform.Windows/Input/RawInputReceiver.cs)；`HidDeviceReader.FindBestDevice` 优先选 COL02（Consumer Control）直接读取，见 [HidDeviceReader.cs:328](../src/RemoteBuddy.Platform.Windows/Input/HidDeviceReader.cs)。

## 3. 按键与 HID 报告对照

### 3.1 COL01 键盘（Report ID `0x01`，8 字节裸包或 9 字节带 ID，第 2..7 字节为 6 键滚动槽）

| 按键                   | HID Keyboard Usage          | Windows VKey                | 当前拦截方式                     |
| -------------------- | --------------------------- | --------------------------- | -------------------------- |
| 上 / 下 / 左 / 右        | `0x52 / 0x51 / 0x50 / 0x4F` | `0x26 / 0x28 / 0x25 / 0x27` | 不拦截（原生直通）                  |
| 确认 OK                | `0x28`                      | `0x0D`                      | 不拦截（原生直通；飞鼠开启时为左键）         |
| 菜单 Menu              | `0x65`                      | `0x5D` (`VK_APPS`)          | **`DirectSuppress` 直接拦截**  |
| 翻页 PageUp / PageDown | `0x4B / 0x4E`               | `0x21 / 0x22`               | 不拦截（原生直通）                  |
| 删除 Delete            | `0x2A` (Backspace)          | `0x08`                      | 不拦截（原生直通）                  |
| 语音长按槽                | `0xAA`                      | —                           | 仅由协议识别为 `voiceHoldPressed` |

### 3.2 COL02 消费控制（Report ID `0x02`，2/3/5 字节，小端 Usage）

| 按键      | HID Consumer Usage   | Windows 注入 VKey            | 当前拦截方式                      |
| ------- | -------------------- | -------------------------- | --------------------------- |
| 返回 Back | `0x0224`             | `0xA6` (`VK_BROWSER_BACK`) | `MatchRemoteReport`         |
| 主页 Home | `0x0223`             | `0xAC` (`VK_BROWSER_HOME`) | `MatchRemoteReport`         |
| 静音 Mute | `0x00E2`             | `0xAD`                     | `MatchRemoteReport`         |
| 音量加 / 减 | `0x00E9 / 0x00EA`    | `0xAF / 0xAE`              | `MatchRemoteReport`         |
| 播放／暂停   | `0x00CD`             | `0xB3`                     | `MatchRemoteReport`         |
| 语音搜索    | `0x0221` (AC Search) | `0xAA`                     | 与 ATVV 并行，解码器主动忽略，避免清掉其他按住键 |

### 3.3 COL03 系统控制、COL04 飞鼠、COL05 厂商

| 来源    | 报告                | 含义                                            | 当前处理                                     |
| ----- | ----------------- | --------------------------------------------- | ---------------------------------------- |
| COL03 | `03 81` 或单字节 `81` | `SystemPowerDownUsage` → `RemoteButton.Power` | 协议可解码、ETW 可见，但**用户态不可拦截**；系统默认睡眠/关机      |
| COL04 | Report 4          | 飞鼠移动与左键                                       | 系统鼠标，协议主动忽略（`TryParseReport` 返回 `false`） |
| COL05 | Report `0x5A`     | 厂商自定义                                         | 协议主动忽略                                   |

### 3.4 语音键

G10S Pro BT 语音走独立 ATVV GATT 路径，点按免提（再按一次停止），同时并行上报 `0x0221` AC Search 与键盘槽 `0xAA`；应用通过 `OnRawVoiceKey` / ATVV 管理会话，不把语音键当作普通映射键。

## 4. 当前拦截与派发链路

1. **消费控制（COL02）**：Windows 将 HID 报告翻译成带 `LLKHF_INJECTED` 且无扫描码的 VK 注入。`RemoteVoiceKeyGuard.OnKeyboard` 先 `HeldOrBlocked`，120 ms 内等待 `RawInputReceiver` / `HidDeviceReader` / ETW 的对应报告边沿调用 `MatchNativePress → ObserveRemotePress`，命中则输出 `Native key matched: action=Blocked`，超时则 `Native key unmatched: action=Replayed` 放行。详见 [RemoteVoiceKeyGuard.NativePresses.cs](../src/RemoteBuddy.Platform.Windows/Input/RemoteVoiceKeyGuard.NativePresses.cs)。
2. **VK_APPS（COL01 Menu）**：原生非注入按键 `flags=0x01`、`scan=0x5D`。WH_KEYBOARD_LL 阻断它之后，Windows 不再向应用投递该键盘的 `WM_INPUT`，因此不可能再收到用于 120 ms 匹配遥控器报告边沿——旧实现必然超时重放。现已改为 `NativeKeyPolicy.SuppressDirect` / `NativeKeyMethod.DirectSuppress`：hook 直接阻断 down/up，同时通过 `DirectNativeKeyEvent` 把边沿交给 `MainViewModel.OnDirectNativeKey`，异步投递到 UI 调度队列后执行 `HandleDeviceButton(..., RemoteButton.Menu, ...)`，从而打开常用语。
3. **电源（COL03）**：内核电源管理器直接处理 `0x81 SystemPowerDown`，用户态 hook（包括 `WH_KEYBOARD_LL`）与 Raw Input 都收不到；应用无法重映射。
4. **飞鼠（COL04）**：不拦截，保持系统鼠标指针与点击。
5. **映射锁定**：`IsSystemOwnedPowerButton(G10SProBT, Power)` 为 `true`，映射编辑器锁定电源键并展示 `Mapping_SystemPowerLockedNotice`，默认映射为 `Disabled`；`IsNativeKeyboardPassthroughButton` 覆盖其余 8 个 COL01 原生直通键。

### 当前默认映射（`CreateDefaultMappings`）

| 按键                           | 单击                 | 长按       | 说明                         |
| ---------------------------- | ------------------ | -------- | -------------------------- |
| Power                        | Disabled           | Disabled | 系统电源键，锁定不可编辑               |
| PlayPause                    | 播放／暂停              | Disabled | 消费控制拦截                     |
| Back                         | Esc                | Disabled | 与 Home 共用物理键，长按由固件发 Home   |
| Home                         | TaskView (Win+Tab) | Disabled | 消费控制拦截                     |
| Menu                         | 常用语                | Disabled | `DirectSuppress`；长按由硬件切换背光 |
| VolumeUp / VolumeDown / Mute | 音量加 / 减 / 静音       | 音量键连发    | 消费控制拦截                     |
| ↑↓←→、OK、PageUp/Down、Delete   | Disabled           | Disabled | Windows 原生键盘输入，锁定          |
| Voice                        | —                  | —        | 固定用于遥控器麦克风                 |

## 5. 2026-12-23 实测问题与修复

| 问题                 | 日志/系统证据                                                                                                                                                        | 根因                                           | 已实施修复                                |
| ------------------ | -------------------------------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------- | ------------------------------------ |
| 电源键触发系统睡眠          | `Microsoft-Windows-Kernel-Power` ID 42 `Sleep Reason: Button or Lid`；`powercfg /q` 电源按钮动作未设置（默认睡眠）                                                             | COL03 `03 81` 由内核直接处理，原默认 `CloseWindow` 从未生效 | 默认改 `Disabled`、编辑器锁定并在中英文提示中说明内核归属   |
| 菜单键打开系统右键菜单、常用语不触发 | `10:43:45.083 HeldOrBlocked vk=0x5D` → `10:43:45.209 Native key unmatched: action=Replayed vk=0x5D count=1 sent=True`；全程无 `RawInput Keyboard event: Menu Down` | 键盘 LL hook 阻断了 `WM_INPUT`，120 ms 报告匹配不可达     | `DirectSuppress` 直接阻断并派发 Menu 边沿给映射层 |

次要日志问题：`G9N9N` 断连后的 `HidDeviceReader read loop exception: 设备没有连接`、`Timed out negotiating Bluetooth connection`、`ETW GATT probe Unreachable`；电池 `raw=111` 已钳位到 100%。

## 6. 目标态：除电源键与飞鼠外全部拦截

设计目标：**电源键（COL03，系统内核）与飞鼠（COL04，系统鼠标）保持系统处理，其余全部按键由应用拦截并按映射执行**。

| 类别           | 按键                             | 当前                       | 目标态差距                                                                                          |
| ------------ | ------------------------------ | ------------------------ | ---------------------------------------------------------------------------------------------- |
| COL03 电源     | Power                          | 系统处理、已锁定                 | 无（保持系统处理；若用户想改变睡眠/关机行为，只能通过 `powercfg` 修改系统电源按钮动作，且会同时影响物理电源键）                                 |
| COL04 飞鼠     | 移动 / 左键                        | 系统处理                     | 无（保持系统处理）                                                                                      |
| COL02 消费控制   | Back、Home、音量×3、PlayPause       | 已拦截（`MatchRemoteReport`） | 已完成                                                                                            |
| COL01 菜单     | Menu                           | 已拦截（`DirectSuppress`）    | 已完成                                                                                            |
| COL01 其余 8 键 | ↑↓←→、OK、PageUp、PageDown、Delete | **原生直通，未拦截**             | **待切换**：迁出 `IsNativeKeyboardPassthroughButton`，为每键配置 `NativeKeyPolicy.SuppressDirect` 与默认映射/手势 |

### 切换剩余 8 键的实现要点

- `DirectSuppress` 的边沿派发已通过 `RawInputReceiver.MapVirtualKeyToRemoteButton(vk)` 反查 `RemoteButton`，天然覆盖上述 8 个 VKey（`0x26/0x28/0x25/0x27/0x0D/0x21/0x22/0x08`），无需为每键新增 hook 分支；只需从 `IsNativeKeyboardPassthroughButton` 移除 G10S 对这些键的锁定，并在 `NativeKeys` 中加入对应 `SuppressDirect` 策略。
- 注意与硬件行为的边界：长按 Menu 切换背光、开启飞鼠后 OK 作为左键、Back 短按与 Home 长按共用物理键——这些由固件处理，软件拦截后需确认是否仍符合预期。
- Trade-off：`WH_KEYBOARD_LL` 无法区分键盘事件来自 G10S 还是普通 PC 键盘；全量拦截这些常用 VKey 期间，物理键盘的同名键也会被吞掉（当前 Menu 的 `DirectSuppress` 已有此特性，且刻意放行 Alt 组合键与注入事件）。若需避免，必须在更深层的 HID/ETW 驱动侧处理，或把拦截范围缩到仅菜单/媒体等低频键。
- 默认映射需重新设计：目前这 8 键默认均为 `Disabled`（依赖原生键盘输入）；切换为拦截后应给出合理的默认动作（例如方向键/确认/翻页/退格），否则会出现「拦了系统输入但应用没有动作」的回归。

## 7. 参考实现

- 协议与报告解析：[G10SProBTProtocol.cs](../src/RemoteBuddy.Core/Protocols/G10SProBTProtocol.cs)
- 设备定义与默认映射：[G10SProBTDefinition.cs](../src/RemoteBuddy.Core/Remotes/G10SProBT/G10SProBTDefinition.cs)
- 原生按键策略：[NativeKeyPolicy.cs](../src/RemoteBuddy.Core/Remotes/NativeKeyPolicy.cs)
- 键盘 LL hook 与直接抑制：[RemoteVoiceKeyGuard.cs](../src/RemoteBuddy.Platform.Windows/Input/RemoteVoiceKeyGuard.cs)、[RemoteVoiceKeyGuard.NativePresses.cs](../src/RemoteBuddy.Platform.Windows/Input/RemoteVoiceKeyGuard.NativePresses.cs)
- Raw Input 与 VK 映射：[RawInputReceiver.cs](../src/RemoteBuddy.Platform.Windows/Input/RawInputReceiver.cs)
- ETW 报告解析：[ChromecastEtwReceiver.cs](../src/RemoteBuddy.Platform.Windows/Input/ChromecastEtwReceiver.cs)
- 输入分层背景：[Windows 蓝牙遥控器输入分层](windows-ble-input-layers.md)、[按键监听与快捷键注入规范](input-and-hotkeys.md)
- 原生键盘键拦截方案评估：[Windows 原生键盘键拦截方案调研与评估](windows-keyboard-interception-options.md)
