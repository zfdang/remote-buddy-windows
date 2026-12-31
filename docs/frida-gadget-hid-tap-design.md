# Frida Gadget 驱动宿主 HID 拦截设计（当前生产架构）

> **状态**：当前 Windows 生产输入架构（需管理员权限）。已取代早期的 Raw Input + 直接 HID + BthPort ETW 组合路线；生产代码中不再使用 `WH_KEYBOARD_LL` 与 BthPort ETW 采集。
> Frida 注入、Gadget 配置与 `Interceptor` Hook 的底层原理见 [Frida 工作原理与本项目实践](frida-internals.md)。

Remote Buddy 以 **Frida Gadget 注入 `WUDFHost.exe`** 的方式，在 Windows 蓝牙 HID 驱动宿主内部按物理遥控器精确接管 HID 报告。输入分为 **non-managed（非托管）** 与 **managed（托管）** 两类，判定内置在设备定义中：

- **non-managed**（G10S Pro BT 与 T1 Remote 的 COL04 飞鼠；T1 还包含 Vendor `0x5A` 与 `managed_keyboard_usages` 白名单之外的键盘 usage，如 OK、方向键与背面 QWERTY）：Hook 不拦截、不清零，原始报告直接交给 Windows 原生处理；
- **managed**：报告在宿主内就地清零并上报原始报告给 App，由 App 统一执行 **passthrough（按键直通）** 或其他 **按键映射**。

电脑自带和外接的物理键盘完全不受影响。

---

## 1. 为什么需要驱动宿主层拦截

| 层级 | 能否区分物理遥控器 | 能否阻止系统原生按键 | 结论 |
| :--- | :---: | :---: | :--- |
| `WH_KEYBOARD_LL` / `WM_KEYDOWN` | 否（`KBDLLHOOKSTRUCT` 无设备句柄） | 能，但误伤物理键盘 | 已移除 |
| Win32 Raw Input / 直接 HID | 能（VKey 与 `hDevice` 有来源） | 否（只读监听流） | Hook 生效时忽略 |
| BthPort ETW Event 402 | 需探针关联，载荷受系统版本影响 | 否（只读旁路） | 已移除 |
| **UMDF 驱动宿主 `WUDFHost.exe` Hook** | **能（PnP `ContainerID` + 蓝牙 MAC）** | **能（报告上抛前就地清零）** | **当前采用** |

相关调研与横向对比见 [Windows 原生键盘键拦截方案调研与评估](windows-keyboard-interception-options.md) 和 [Windows 蓝牙遥控器信号处理分层架构总结](windows-ble-input-layers.md)。

---

## 2. 宿主定位与设备归属

实现见 `WudfHostLocator.cs`：

1. 枚举 `HKLM\SYSTEM\CurrentControlSet\Enum\BTHLEDevice` 下 HID 服务节点，按 `ContainerID` 与已配对蓝牙 MAC 匹配目标遥控器。
2. 读取 `Device Parameters\WUDFDiagnosticInfo\HostPid` 得到承载该 HID 实例的 `WUDFHost.exe` PID。**同时兼容 `REG_DWORD` 与 Windows 11 24H2 的 `REG_QWORD`**。
3. 读取节点键名末尾 12 位蓝牙 MAC，计算 `SourceKey` 作为跨通道设备归属标识。
4. `IsHostExclusiveForDevice` 检查宿主是否独占该设备，用于 `UMDF_COPY_IOCTL` 路径的绑定置信度判定。

---

## 3. 单 Gadget 同宿主多设备复用

一个 `WUDFHost.exe` PID 只能加载一个 Frida Gadget，因此 `MainViewModel` 按 `HostPid` 分组复用同一个 `WudfHidTapReceiver`（`MainViewModel.WudfTap.cs`）：

- 内置基于上游源码自建的 QuickJS-only `Frida Gadget 17.32.3`（Windows x64 / ARM64，`RemoteBuddyHidTap.dll`，与 `RemoteBuddy.App.exe` 同目录），随发布包分发，固定 SHA-256 校验；
- 通过本地回环 TCP 建立控制通道，使用会话令牌认证，命令行参数含 `selected_key`；
- `intercept_control / enable` 携带目标列表 `targets[]`（`selected_key`、`mac_hex`、`exclusive_source_verified`、`observe_only`、`non_managed_report_ids`、`non_managed_hogp_lengths`、`non_managed_hogp_excluded_first_bytes`、`managed_keyboard_usages`）与 `hogp_layout`；
- 租约 `<= 5000 ms` 定期续期，应用退出、断开或租约过期时释放拦截状态与按住状态，恢复系统原生输入（`disable` 清空目标但不就地 detach HOGP 拦截器，避免回调永久失效）；
- 目标列表变化通过重新发送 `enable` / `disable` 热更新，无需重新注入。

脚本构建标识 `ScriptBuildId = rb-wudf-tap-7`，协议版本 `InterceptProtocolVersion = 2`。

---

## 4. 两条拦截路径

### 4.1 HOGP 回调路径（主力）

目标模块 `%SystemRoot%\System32\drivers\umdf\microsoft.bluetooth.profiles.hidovergatt.dll`，Hook `HogpGattAdapter::OnReportValueChanged`：

- `HidOverGattLayouts.cs` 内置 **104 个** Windows 10/11 构建版本的 `(SHA-256 → OnReportValueChanged RVA, this + AddressOffset)` 映射，**不联网下载 PDB**；
- 在回调入口读取 `adapter + hogpAddressOffset` 的 6 字节蓝牙 MAC，与 `hogpTargetMacs` 比对。**同时存正序与反序 MAC**，兼容不同固件/驱动的字节序；
- `processHogpBuffer(args[2], target)` 通过 WinRT `IBuffer` 虚表读出原始 `len` 字节（1–64 B）。命中 `non_managed_hogp_lengths` 且首字节不在 `non_managed_hogp_excluded_first_bytes`（如 5B Consumer Control 的 `0x02`），或 `classifyKeyboardNonManaged` 判定 8/9B 键盘报告不含 `managed_keyboard_usages` 中的 usage 时，保持原样并仅累加 `non_managed_reports`（不经 TCP 上报，避免高频飞鼠刷爆通道与日志）；其余报告**整包就地清零**（按 `shouldPreserveReportId` 保留带 ID 帧的 Report ID），发出 `hogp_report`（`raw`、`len`、`intercepted=true`、`non_managed=false`、`source_key`、`mac`）；
- 心跳 `hogp_diag` 记录 `calls / mac_matches / mac_mismatches / buffer_failures / reports_emitted / non_managed_reports / first_mac / first_raw / first_error`。`macMismatches` 高通常来自同宿主其他蓝牙 HOGP 设备，属噪声。

这条路径与遥控器型号无关，覆盖 G9N9N / GY3LE / ZTKA-IR57 的 1B/2B/3B/8B 报告、小米 RC003 的 8B 键盘报告、G10S Pro BT、T1 的各 HID 报告。原始报告交给 `MainViewModel.OnWudfHogpReport` → `definition.DecodeHidReport(report)` 按型号解码。

### 4.2 `UMDF_COPY_IOCTL` 路径（兜底）

Hook `WUDFHost.exe` 的 `DeviceIoControl` / `NtDeviceIoControlFile`，关注 `UMDF_COPY_IOCTL = 0x80018483`：

- **9 字节键盘报告** `[0x01, mod, reserved, k1..k6]`、**3 字节 Consumer 报告** `[0x02, lo, hi]`，以及 **1–64 字节通用报告**（`raw_copy_report`）；
- `bind_copy_handle` 绑定后即视为 `interceptionReady=true`，不再要求 neutral 报告握手；
- `processKeyboardCopy` / `processConsumerCopy` / `processRawCopy` 与 HOGP 路径统一策略：**managed 的目标设备报告全清零并上报原始报告**（`keyboard_report` / `consumer_report` / `raw_copy_report`，`intercepted=true`），不再按 usage 白名单选择性抑制；命中 `non_managed_report_ids`（G10S / T1 Report 4 飞鼠、T1 Vendor `0x5A`）或 `classifyKeyboardNonManaged`（T1 非托管键盘 usage）的报告**不拦截、不清零且不逐帧上报**，仅累加 `copyHealth.non_managed_reports` 并在心跳中输出为 `copyNonManaged`；接收器对旧版脚本可能上报的 `non_managed=true` 帧仍仅记录诊断、不解码、不派发；
- 当 HOGP 路径已对该目标生效（`target.hogpActive=true` 且非 `observeOnly`）时，抑制 `raw_copy_report` 上报（仍更新看门狗时间戳），防止清零后的二次读取被误判为按键释放；当 `hidovergatt.dll` 未命中内置偏移表时，`raw_copy_report` 作为兜底路径直接交给协议解码器；
- `WudfHidTapReceiver.HandleKeyboardReport` 对 `non_managed=true` 仅记录诊断、不解码不派发；对 managed 报告将解码出的所有键盘 usage 派发给 App，由 App 决定执行映射还是直通。

---

## 5. 拦截语义与直通（与 macOS 对齐）

**Hook 永远不向系统发送任何按键**，输出全部由 App 负责。non-managed 规则内置在设备定义中（`IRemoteDefinition.HookNonManaged`），不可在按键映射中修改；managed 按键也不能改为 non-managed：

| 类别 | Hook 行为 | App 行为 |
| :--- | :--- | :--- |
| **non-managed**（内置，G10S Pro BT / T1 Remote 的 COL04 飞鼠；T1 另含 Vendor `0x5A` 与非白名单键盘 usage） | **不拦截、不清零**，原始报告直接交给 Windows 原生处理（HOGP 与 copy 路径均仅累加心跳计数，不逐帧上报） | 不解码、不派发、不发键 |
| **managed** | 在驱动宿主内整包清零，清零前的原始报告只上报 Remote Buddy App；系统收不到有效输入 | 分为**直通（DirectPassthrough）**与**映射（Mapped）**两种状态 |

对 managed 按键，App 的两种状态规则如下：

| managed 状态 | App 行为 |
| :--- | :--- |
| **直通（DirectPassthrough）**（仅支持 `Up/Down/Left/Right/Ok` 五键） | 单击、双击、长按统一处于直通状态（锁定双击/长按）；按配置的发送键码调用 `KeyDown` / `KeyUp`（500 ms 初始延迟 + 83 ms 连发），Ok 默认发送 `Space` |
| **映射（Mapped）** | 单击、双击、长按（及前台应用专属覆盖）各自独立配置为**具体映射动作**（通过 `SendInput` 等输出）或 **`Disabled`（无操作/未设置）** |

配置升为 **v2**：加载旧配置时丢弃旧 `Mappings`、`ApplicationButtonProfiles` 与 `PreferredButtonChannels` 并重建保存，不兼容旧按键映射。

实现见 `MainViewModel.DirectPassthrough.cs`、`ButtonActionCatalog.cs`、`HidKeyboardUsageMap.cs`。

---

## 6. 诊断、隐私与验证

- 本地日志：`%APPDATA%\RemoteBuddy\logs\app.log`，保留事件顺序、PID、来源、MAC、原始报文十六进制与长度、Hook 状态和映射决策；麦克风音频、波形、语音转写与剪贴板内容在采集阶段即排除。
- 界面统一显示「Frida 注入」状态，不直接暴露 `WUDFHost.exe` 字样；「复制诊断信息」保留完整技术细节。
- 「新遥控器探测」使用同一 `WudfHidTapReceiver` 采集 `hogp_report` / `keyboard_report` / `consumer_report` 原始 hex，探测期间主 App 暂停自身 Hook，避免争用宿主（见 `WindowsNewRemoteProbeBackend.cs`）。
- 端到端测试见 `WudfHidTapTests.cs`（脚本策略、多目标路由、copy 全清零）与 `MainViewModelTests.cs`（G9N9N / GY3LE / ZTKA-IR57 / T1 各 HOGP 报告形状 → 映射动作）。
