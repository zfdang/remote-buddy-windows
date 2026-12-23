# Windows 原生键盘键拦截方案调研与评估

本文评估在 Windows 10 / 11 上将蓝牙遥控器的标准 HID 键盘按键（`0x01/0x06`，例如方向键 `↑↓←→`、`OK / Enter`、`Delete / Backspace`、`PageUp / PageDown`）完全接管并阻止系统原生响应的可行方案，对比纯用户态限制、内核键盘过滤驱动（`Interception` 与自研 KMDF UpperFilter）以及用户态驱动进程注入（Frida Hook `WUDFHost.exe`）的利弊与工程门槛。

---

## 1. 背景与问题边界

多款受支持的蓝牙遥控器（如 G10S Pro BT、小米 RC001 / RC003、T1-Remote）都会在 Windows 上枚举出一个标准的 HID Keyboard 集合（COL01，用途页 `0x01/0x06`），其按键翻译结果与电脑物理键盘完全一致：

| 遥控器按键 | HID Usage | Windows VKey | 影响面 |
| :--- | :--- | :--- | :--- |
| 上 / 下 / 左 / 右 | `0x52 / 0x51 / 0x50 / 0x4F` | `0x26 / 0x28 / 0x25 / 0x27` | 极高频（导航、光标、文档编辑） |
| 确认 `OK` | `0x28` | `0x0D` (`VK_RETURN`) | 极高频（回车、确认、换行） |
| 翻页 `PageUp / PageDown` | `0x4B / 0x4E` | `0x21 / 0x22` | 中高频（浏览、阅读、翻页） |
| 删除 `Delete` | `0x2A` | `0x08` (`VK_BACK`) | 极高频（退格删除） |
| 菜单 `Menu` | `0x65` | `0x5D` (`VK_APPS`) | 极低频（右键菜单键） |

需求目标是：**在不影响电脑自带/外接物理键盘的前提下，按物理设备区分并零延迟拦截遥控器的上述按键**。

---

## 2. 用户态方案的能力与局限

### 2.1 `WH_KEYBOARD_LL` 直接拦截（`DirectSuppress`）

- **机制**：通过低级键盘钩子直接阻断指定 VKey，并把按下/松开边沿转发给应用映射层。
- **局限**：`KBDLLHOOKSTRUCT` 结构体**不包含设备句柄 `hDevice`**，无法区分按键来自遥控器还是 PC 键盘。
- **适用边界**：仅适合极低频键（如 G10S Pro BT 的 `Menu / VK_APPS = 0x5D`）。若用于 `↑↓←→ / Enter / Backspace / PageUp / PageDown`，只要遥控器处于连接状态，**物理键盘的同名键也会被一起截胡**，严重影响日常输入。

### 2.2 Win32 Raw Input（`WM_INPUT`）

- **机制**：注册键盘（`0x01/0x06`）和消费控制（`0x0C/0x01`）原始输入，按 `header.hDevice` 精确区分物理设备。
- **局限**：Raw Input 是**只读监听流**，无法阻止按键继续投递给前台应用；且它在输入链中位于 `WH_KEYBOARD_LL` 之后——一旦低级钩子拦下按键，`WM_INPUT` 自己也会随之消失。

### 2.3 `BthPort ETW + MatchRemoteReport` 延迟匹配

- **机制**：低级钩子先将候选按键短暂扣留（例如 120 ms），等待异步到达的 `BthPort ETW` 原始报文确认是否来自目标遥控器；命中则丢弃，超时则补发带标记的按键给系统。
- **局限**：
  - 对 `VolumeUp / VolumeDown / Mute / Back / Home` 等低频键可接受；
  - 若扩展到高频键盘键，**物理键盘每次敲击回车、退格、方向键都会产生明显延迟**，且破坏长按连发与 `Ctrl/Shift + 方向键` 等组合键手感；
  - 在非管理员权限（无法开启 ETW）下完全失效。

---

## 3. 内核键盘过滤驱动方案（Keyboard UpperFilter Driver）

**内核键盘过滤驱动**是 Windows 架构下唯一能同时做到 **0 延迟、100% 区分物理设备、零误伤电脑键盘** 的正规方案。

### 3.1 输入栈位置与核心机制

```text
BLE 遥控器 (hidovergatt.dll)
  → hidclass.sys
  → kbdhid.sys
  → 【内核键盘过滤驱动 (UpperFilter)】  ← 在这里按物理设备精确拦截
  → kbdclass.sys
  → win32k (WH_KEYBOARD_LL / Raw Input / 前台应用)
```

- 在进入 `kbdclass.sys` 之前，每台键盘（笔记本自带键盘、USB 键盘、蓝牙遥控器）都是**独立的内核设备对象（`DEVICE_OBJECT`）**，携带完整的硬件 ID（VID/PID、蓝牙地址、`ContainerID`）。
- 过滤驱动挂载 `kbdclass` 的 `KeyboardClassServiceCallback` 回调，在收到 `KEYBOARD_INPUT_DATA` 扫描码包时：
  - **电脑物理键盘**：原样放行，0 延迟，系统自动连发与组合键完全不受影响；
  - **目标遥控器**：通过 IOCTL / 共享队列将按键事件上报用户态 Remote Buddy，同时**不向 `kbdclass` 继续转发**，Windows 根本看不到该次按键。
- 应实现 **Fail-Open** 策略：仅当应用运行并主动开启接管时才执行拦截；应用退出或崩溃时驱动立即恢复直通，避免设备失灵。

### 3.2 路线 A：集成现成 `Interception` 驱动

`oblitum/Interception` 是一套现成的已签名内核键鼠过滤驱动（`keyboard.sys` / `mouse.sys`）及用户态 `interception.dll`，被 `MoteDeck`、`AutoHotInterception` 等项目用作可选后端。

- **优点**：无需自行编写 C/C++ 内核驱动，也无需独立申请微软内核驱动签名。
- **主要限制与风险**：
  1. **授权限制**：预编译好的签名二进制驱动免费版仅限非商业使用（商业用途需另购授权）；源码虽采用 GPLv3，但自行重新编译后会失去原有签名，无法在普通 Windows 上加载。
  2. **安装与设备上限**：需要管理员权限安装并**重启电脑**才能生效；驱动本身最多支持监控 10 个键盘设备。
  3. **反作弊与安全软件冲突**：由于属于全局拦截所有键盘的 `kbdclass` UpperFilter，部分游戏反作弊系统（如 Valorant Vanguard、FACEIT 等）会拒绝启动或拦截。
  4. **维护与 HVCI 兼容性**：驱动已多年未更新，在启用 Windows 11 **内核隔离 / HVCI（内存完整性）** 的部分机器上存在兼容风险。
- **若采用时的建议形态**：不要把驱动打包进默认安装包，而是做成**“可选高级后端”**——检测到用户自行安装了 `Interception` 时自动启用按设备全键接管，未安装时保持现有原生直通模式。

### 3.3 路线 B：自研最小化 KMDF 过滤驱动（基于微软 `kbfiltr`）

基于 Windows Driver Kit (WDK) 官方 `kbfiltr` 示例编写数百行 C 代码的极简 KMDF UpperFilter 驱动。

- **挂载方式对比**：
  - **Device-level UpperFilter（推荐）**：仅挂载到目标蓝牙遥控器（G10S / 小米 / T1）对应的 HID 键盘设备节点上，**完全不进入笔记本或外接 USB 键盘的驱动栈**，对系统键盘和游戏反作弊影响最小。
  - **Class-level UpperFilter**：挂在全局 `kbdclass` 上，覆盖所有键盘（与 `Interception` 类似），侵入面和反作弊风险更高。
- **优点**：代码极简可控、兼容 Win11 HVCI、无第三方授权限制、可原生支持 Fail-Open 与精准设备匹配。
- **核心门槛——微软内核驱动签名**：
  - Windows 10 / 11 64 位默认强制执行驱动签名强制（DSE）与 Secure Boot，内核 `.sys` 必须具备 **企业级 EV 代码签名证书** 并通过 **Microsoft Hardware Dev Center**（Attestation 签名或 HLK 认证签名）才能在普通用户电脑上直接加载；
  - 若无微软签名，只能开启 Test Signing 测试模式，普通用户难以接受。

### 3.4 近期社区替代方案核查（2026-12）

针对原版 `oblitum/Interception` 年久失修、授权受限及 HVCI 兼容性顾虑，核查了以下 GitHub 项目（截至 2026-12）：

| 项目 | 许可 / 形态 | 微软签名安装包 | 关键特点与限制 | 对 Remote Buddy 的定位 |
| :--- | :--- | :---: | :--- | :--- |
| **[Applet-LLC/OpenInputBridge](https://github.com/Applet-LLC/OpenInputBridge)** | MIT 开源源码 + 付费 WHQL 二进制（Open-Core；协议兼容 Interception LGPL API） | 有（付费：Win11 x64/ARM64 WHQL 签名，Win10 x64 1607+ Attestation 签名） | 基于 WDK 干净室重写的双驱动 KMDF 过滤驱动（`oib_kbd.sys` / `oib_mou.sys`），100% 兼容原版 Interception IOCTL 协议，附带 `tools/oib-whql` HLK 自动化流水线、安全审计日志与 `OibCtl`（可临时隐藏 `\\.\interceptionNN` 缓解反作弊冲突）；但微软签名版需在 Gumroad 付费（6 天试用、USD 5/季、USD 40 买断，Embedded OEM USD 1,000/年限 100 台），自编译无签名需开启 `TESTSIGNING` 且永久关闭 Smart App Control；仍继承原版需重启、20 槽上限与非管理员可访问控制设备的限制 | **工程完成度最高的现代 Interception 替代**：不能随免费开源版内置（OEM 成本限制）；但若未来做可选 Interception 后端，已自购用户可无缝复用；若未来自行申请 WHCP/HLK 签名，其 MIT 双驱动拆分与 HLK 流程是最强的参考基线 |
| **[TitanCSA/Interceptor-Keyboard-Mouse](https://github.com/TitanCSA/Interceptor-Keyboard-Mouse)** & **[Interception-V2](https://github.com/TitanCSA/Interception-V2)** | 闭源商业（C++17 SDK / 兼容旧 Interception C API） | 有（Win10 1709+ / Win11 x64） | 替换兼容设备 HID 功能驱动，可按物理设备捕获/屏蔽/转发；**Demo 版有 1 小时运行上限**，完整版需联系作者（Discord）私购商业授权 | **不适合内置或作为默认依赖**（与 GPL-3.0 免费分发不兼容）；仅当未来支持可选 Interception API 后端时，已自行付费的用户可自动复用 `Interception-V2` |
| **[OmniSoundsLab/HandtaK](https://github.com/OmniSoundsLab/HandtaK)** | MIT 开源（Class Filter Driver，0 release） | 无 | 架构最贴合需求：支持硬件 ID 识别（最多 10 键鼠）、**每设备独立 `off / observe / suppress` 模式**、句柄关闭/崩溃自动 Fail-Open 恢复直通、鼠标移动留在内核过滤不增加延迟；但属全局 Class Filter 且无预编译签名包 | **将来若走自研微软签名路线的首选开源代码参考/起点**（建议改造时收窄为目标遥控器 Device-level UpperFilter） |
| **[jantache-microsoft/userspace-wdk-kb-mouse](https://github.com/jantache-microsoft/userspace-wdk-kb-mouse)**（KeyMouseFilter） | MIT 开源（KMDF + Rust，0 release） | 无 | 同步拦截 + **1 秒超时自动放行**、无客户端连接时零开销、支持 x64/ARM64；但同步拦截模型对主键盘延迟较敏感，且无预编译签名包 | 辅助工程参考（同步拦截与超时保护机制不如 HandtaK 的按设备独立 `off / observe / suppress` 干净） |
| **[Lafnaps/KbdRAlt](https://github.com/Lafnaps/KbdRAlt)** / **[Devilasa/Moufiltr](https://github.com/Devilasa/Moufiltr)** | 开源 KMDF | 无 | 前者不提供按设备通用用户态事件 API；后者仅支持鼠标 | 不作为备选 |

**核查结论**：社区确实已出现工程完成度和设计都比原版 `Interception` 更现代的开源驱动——尤其是 **`OpenInputBridge`**（干净室 MIT 重写且已跑通 Win11 WHQL）和 **`HandtaK`**（现代按设备独立策略设计），能显著降低路线 B 的 C/WDK 编码与认证成本；但**核心瓶颈依然没有消失**——要么接受付费签名二进制（`OpenInputBridge` WHQL / `TitanCSA`，不适合随免费 GPL-3.0 项目内置分发），要么自己解决 **EV 代码签名 + Microsoft Hardware Dev Center（WHCP / HLK）驱动签名**。

---

## 4. 用户态驱动进程 Hook 方案（Frida 注入 `WUDFHost.exe`）

同源项目 `ZSTDJan/windows-remote-mic-app` 与 `HZDavy/MoteDeck` 采用了向 Windows UMDF 驱动宿主进程 `WUDFHost.exe` 注入 **Frida / Frida Gadget DLL** 的方式：

- **原理**：在 `WUDFHost.exe` 内 Hook `DeviceIoControl` / `NtDeviceIoControlFile`（拦截 `UMDF_COPY_IOCTL = 0x80018483`）或 `microsoft.bluetooth.profiles.hidovergatt.dll` 的 `HogpGattAdapter::OnReportValueChanged`；在报告上抛给 `kbdhid.sys` 前按 `ContainerID` 或蓝牙 MAC 确认设备归属并就地清零缓冲区。
- **效果**：无需内核签名和重启，也能做到 0 延迟、按物理设备精确阻断。
- **代价**：向系统驱动宿主进程注入代码**极易触发 Windows Defender / 杀毒软件 / EDR 告警拦截**，一旦异常可能导致蓝牙驱动宿主崩溃；且依赖未公开的私有 C++ 符号偏移与 PDB 下载，Windows 更新可能随时破坏兼容性。详见 [Frida / Frida Gadget 驱动层采集方案调研](frida-gadget-hid-tap-design.md)。

---

## 5. 全方案横向对比与选型结论

| 方案 | 物理设备区分 | 按键延迟 | 杀软 / 反作弊风险 | 安装 / 重启要求 | 维护与分发门槛 |
| :--- | :---: | :---: | :---: | :---: | :--- |
| **`WH_KEYBOARD_LL` 直接拦截** | 否（会误伤 PC 键盘） | 0 ms | 低 | 无 | 仅适合 `Menu` 等极低频键 |
| **ETW + 120 ms 延迟匹配** | 是 | **高（拖慢 PC 键盘）** | 低 | 需管理员开启 ETW | 不适合高频键盘键 |
| **Frida Hook `WUDFHost.exe`** | 是 | ~0 ms | **高（Defender/EDR）** | 无 | 依赖私有 DLL 偏移 / PDB，怕系统更新 |
| **可选集成 `Interception`** | 是 | ~0 ms | **中～高（部分反作弊）** | 需另装驱动并重启 | 授权限制、年久失修、HVCI 风险 |
| **自研 KMDF 设备级过滤驱动** | 是 | **0 ms** | **最低** | 需安装驱动（无需全局重启） | **需 EV 证书 + 微软官方签名** |

### Remote Buddy 选型策略

1. **当前采用的用户态驱动进程 Hook 路线（`WUDFHost.exe` + Frida Gadget）**：
   - 使用构建期校验下载的官方 `Frida Gadget 17.15.3`（Windows x64，`native/RemoteBuddyHidTap.dll`），在管理员权限下按 PnP `ContainerID` / 蓝牙 MAC 精确注入目标 `WUDFHost.exe`；
   - **内置 `microsoft.bluetooth.profiles.hidovergatt.dll` SHA-256 布局表（无 PDB）**：内置 104 个 Windows 10/11 版本的 `(OnReportValueChanged RVA, AddressOffset)` 映射，**不联网下载也不解析 PDB**；未命中内置表时明确记录 DLL SHA-256 并保持回退路径；
   - **选择性原地清零 + Fail-Open 租约**：在 `UMDF_COPY_IOCTL (0x80018483)`（9B 键盘 / 3B Consumer 报告）以及 `HogpGattAdapter::OnReportValueChanged`（G9N9N/GY3LE 的 8B 索引报告与短包 Consumer 报告）处，仅就地清零当前遥控器已接管/映射的 HID Usage（保留未映射/直通键原生送达 Windows），通过本地回环令牌认证与 `<= 5000 ms` 租约保活，应用退出或断开立即恢复系统原生直通；
   - **统一单设备按键归属（Unified Per-Device Key Ownership）**：管理员权限为完整功能的必要运行形态，已彻底移除全局 `WH_KEYBOARD_LL` 钩子与 BthPort ETW 捕获。所有可拦截按键默认设为 `DirectPassthrough`（不拦截，原样交由 Windows 处理），一旦映射为任意动作即在 `WUDFHost.exe` 中仅针对该遥控器就地清零（含小米语音 F5），物理 PC 键盘完全不受影响。
2. **长期正式产品路线**：若后续具备企业资质与预算申请 EV 证书及微软 Hardware Dev Center 签名，可评估以 **KMDF Device-level UpperFilter 驱动**替代用户态注入，参考 `Applet-LLC/OpenInputBridge` 与 `OmniSoundsLab/HandtaK` 的设计。

---

## 相关文档

- [G10S Pro BT 按键、HID 报告与 Windows 处理策略](g10s-pro-bt-buttons.md)
- [Windows 蓝牙遥控器信号处理分层架构总结](windows-ble-input-layers.md)
- [Frida / Frida Gadget 驱动层 HID 采集方案调研（暂不采用）](frida-gadget-hid-tap-design.md)
- [按键监听与快捷键注入规范](input-and-hotkeys.md)
- [同类 Windows 蓝牙遥控器方案技术实现对比](remote-voice-implementations-comparison.md)
