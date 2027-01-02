# Remote Buddy (Windows)

**简体中文** | [English](README.en.md)

Remote Buddy（遥控搭子）Windows 版把蓝牙电视遥控器变成 Windows 10 / 11 上的全局语音输入与快捷控制工具。拿起遥控器说话、松开结束，把语音直接送入微信输入法、豆包输入法、腾讯 Chatterfly、Typeless、Windows 系统听写或其他自定义全局快捷键语音工具，同时支持自定义普通按键快捷键、媒体控制与常用文本。

[产品官网](https://remote.zfdang.com) · [官网下载](https://remote.zfdang.com/downloads/index.html#platform-windows) · [GitHub Releases](https://github.com/zfdang/remote-buddy-windows/releases/latest) · [设备选购指南](https://remote.zfdang.com/device.html) · [Windows 使用指南 (FAQ)](https://remote.zfdang.com/faq.html#windows-guide)

> 🍎 **macOS 原生版**：如果你正在寻找 macOS 版本，请移步原创项目 **[remote-buddy (macOS 版)](https://github.com/zfdang/remote-buddy)**（基于原生 Swift / AppKit 与自研 `Remote Buddy Mic` CoreAudio 驱动）。本项目为 **remote-buddy 的同源 Windows 10/11 原生移植版本**，纯软件直连电脑内置蓝牙，无需额外 USB 硬件接收器。

---

## 界面预览

> 截图使用日间模式、示例设备与虚拟驱动就绪状态展示界面布局。

### 通用

<img src="docs/screenshots/readme-general.png" alt="Remote Buddy Windows 通用界面" width="680">

---

### 遥控器连接

<img src="docs/screenshots/readme-devices.png" alt="Remote Buddy Windows 遥控器连接界面" width="680">

---

### 输入法集成

<img src="docs/screenshots/readme-integrations.png" alt="Remote Buddy Windows 输入法集成界面" width="680">

---

### 按键映射

<img src="docs/screenshots/readme-mapping.png" alt="Remote Buddy Windows 按键映射界面" width="680">

---

## 核心特性

- **零额外硬件，内置蓝牙直连**：直接通过 Windows 10/11 原生 WinRT 低功耗蓝牙（BLE GATT）连接小米遥控器、Google Chromecast 遥控器等设备，无需购买或插拔 2.4G 接收器。
- **低延迟音频管线与防吞字保护**：完整实现 ATVV 语音协议状态机（含 `AUDIO_SYNC` 校准与动态 `SessionID` 管理），纯 C# 内存级解码 16 kHz / 16-bit 单声道 IMA ADPCM 音频，配合 WASAPI Pre-roll（首音预存）与 Drain（尾音排空）保护，避免输入法吞掉首字或截断尾句。
- **适配主流中文与系统输入工具**：支持微信输入法、豆包输入法 / 客户端、腾讯 Chatterfly、Typeless、Windows 自带语音听写（`Win + H`）及其他自定义全局快捷键语音工具。语音快捷键统一通过 USB/IP 虚拟键盘发送。
- **多遥控器共存与按键自定义**：支持多只遥控器同时连接并按物理实体隔离配置（各自维护单击、双击、长按映射，可发送快捷键、媒体键或常用文本；语音通道按先行占用原则使用）。每只遥控器还可按前台应用覆盖按键行为，从已安装应用列表中选择目标程序（含 Microsoft Store 应用），为它单独设置动作。
- **日间 / 夜间 / 跟随系统颜色模式**：在「通用 → 外观」切换，界面立即生效，无需重启。
- **双语界面与即切即生效**：支持「跟随系统」「简体中文」与「English」，可在设置向导第 1 步或「通用 → 语言」随时切换，界面实时更新，无需重启。
- **设备详情与实时电量**：显示蓝牙地址、VID / PID、HID 版本、硬件型号、固件与硬件版本、音频格式，并读取遥控器标准 GATT 电池服务显示实时电量（断开后回到未读取）。
- **动作结果提示可配置**：按键动作执行后的成功或失败提示可整体关闭，也可只关闭成功提示；动作本身和诊断日志不受影响。
- **8 步式新手向导与驱动辅助**：覆盖 VB-CABLE 驱动检测与一键安装、蓝牙扫描配对、按键实测、收音波形测试、输入工具选择及真实转写验收，减少初次排查成本。
- **核心处理纯本地、零隐私采集**：语音解码与按键处理全部在本地完成，不保存任何录音文件或识别文本历史，不包含遥测或第三方统计 SDK（仅在开启更新检查或主动下载 VB-CABLE 驱动时访问官方 HTTPS 地址；诊断日志仅保留于本地，除非你主动复制分享）。

---

## 快速上手

1. **下载并完整解压**：在「设置 → 系统 → 系统信息」查看系统类型。Windows 10/11 x64 请选择 `_x64.zip`，Windows 11 ARM 请选择 `_arm64.zip`。仿真运行的 x64 版会继续更新到 x64 版，切换到 ARM64 需手动下载原生版。前往 [官网下载页](https://remote.zfdang.com/downloads/index.html#platform-windows) 或 [GitHub Releases](https://github.com/zfdang/remote-buddy-windows/releases/latest) 下载对应的 ZIP（自包含单文件绿色版，基于 .NET 10 LTS 发布，无需另装运行库），将其**完整解压**到固定目录（例如 `D:\Tools\RemoteBuddy`）。如果启用了管理员权限开机自启，应用会通过 Windows 任务计划程序在登录时免 UAC 以管理员身份启动；为降低同用户下其他进程替换可执行文件的风险，建议将程序放在仅管理员可写的受控目录（例如用管理员权限复制到 `C:\Program Files\RemoteBuddy`）。
2. **以管理员身份运行 Remote Buddy**：请以管理员身份打开 `RemoteBuddy.App.exe`（仅在管理员模式下可获得完整功能，普通用户模式下无法保证程序正常工作）。
   > **关于管理员权限与按键处理**
   >
   > 以管理员身份运行是 Remote Buddy 完整工作的前提，主要涉及以下能力：
   > - 应用会自动将 Frida Gadget 加载到 Windows 驱动宿主进程 `WUDFHost.exe`，按遥控器设备精确读取普通按键与消费类按键，**对所有报告一律就地清零并只上报 App**，由 App 统一执行映射或五键直通（Hook 不向系统发送任何按键，不影响 PC 物理键盘）；
   > - 启动时自动检查 USB/IP 驱动，按需安装并连接虚拟键盘。可在「权限与驱动」查看状态并重试。
   > - 跨越 Windows **UIPI** 权限隔离，向管理员终端或提权应用窗口正常注入快捷键；
   > - 支持在向导内安装驱动或重启异常的蓝牙适配器。
3. **安装 VB-CABLE 虚拟麦克风并重启 Windows**：在向导第 2 步或主界面「权限与驱动」中点击**「安装 VB-CABLE」**（应用会优先从官网镜像下载固定校验的 `VBCABLE_Driver_Pack46.zip` 并支持 VB-Audio 官网回退），在安装器中选择 `Install Driver` 后**重启电脑**。
   > 若安装后系统扬声器无声，只需点击任务栏音量图标，将 Windows 默认**播放输出设备**从 `CABLE Input` 切回你的物理扬声器或耳机即可。
4. **配对并在应用内连接遥控器**：先在 Windows 蓝牙设置中配对遥控器（或通过向导扫描），随后**务必在向导或「遥控器连接」页面点击对应设备的「连接」**以建立 ATVV 语音服务。
5. **设置麦克风并验收**：在目标工具中可先试用「自动检测」或「自动选择」麦克风。也可以手动选择虚拟麦克风 `CABLE Output (VB-Audio Virtual Cable)`。保持语音快捷键与向导一致，用遥控器完成「语音转写验收」。

更详细的故障排查（如配对无响应、输入法设置、按键附加映射机制等）请参阅 **[Windows 平台安装与使用指南 (FAQ)](https://remote.zfdang.com/faq.html#windows-guide)**。

---

## 遥控器支持与 Windows 验证范围

| 型号 | 普通键在 Windows 上的采集方式 | 语音与实机状态 |
| :--- | :--- | :--- |
| **Google Chromecast 遥控器（G9N9N）** | `WUDFHost.exe` 驱动宿主 Hook 按 MAC 清零 HOGP 报告并上报原始报文，App 按型号解码 | ATVV（默认智能切换，默认在语音会话开始后 5 分钟自动停止，可在「通用」调整）。Windows 11 已验证语音与全部普通键 |
| **小米蓝牙遥控器 2 Pro（RC003）** | `WUDFHost.exe` Hook 按设备统一接管方向键、确认、主页、返回、音量加减及语音 F5（不影响 PC 物理键盘） | ATVV（按住说话，受固件约 60 秒上限约束）。Windows 11 已验证语音与全部普通按键 |
| **Google TV G10 遥控器（B21）** | 兼容 onn.、MECOOL 等 Google G10 公版方案（`0957:0006`），支持 21 个可映射按键。TV 键打开常用语，频道键上下滚动。 | ATVV v1.0（按住说话与智能切换）。Windows 实机待验证 |
| **G10S Pro BT（G10_REMOTE）** | 电源键默认未配置（已拦截以防误触睡眠，可重新映射为睡眠等动作）；OK 键单击回车、长按发送（`Ctrl+Enter`）。飞鼠由 Windows 处理，开启后确定键作为鼠标左键。 | ATVV（点按模式）。Windows 11 已验证添加向导与全部普通按键 |
| **小米蓝牙遥控器 2（RC001）** | 具备小米设备处理路径，具体键位报告待独立验证 | ATVV。Windows 真机验收待补 |
| **Google TV Streamer 遥控器（GY3LE）** | 代码包含型号解码与 Hook 采集路径，覆盖范围待独立验证 | ATVV 兼容。Windows 真机验收待补 |
| **T1 飞鼠键盘语音遥控器（T1-Remote）** | 具备 `T1RemoteProtocol` 报告解码与 Hook 采集路径，飞鼠仍由系统处理 | ATVV（点按模式）。Windows 真机验收待补 |

Windows 11 已实机验证 RC003、G9N9N、G10S Pro BT 同宿主共存：三只遥控器的普通键各自使用独立映射，语音通道按先行占用原则工作。详细实测记录与排查顺序见 [Windows 遥控器输入实现](docs/windows-remote-input.md)。

---

## 支持的输入法与语音工具

> 如果输入工具支持自动选择麦克风，可先用该模式测试遥控器语音，也方便平时继续用电脑麦克风。自动模式无法收到遥控器语音时，可手动选 **`CABLE Output (VB-Audio Virtual Cable)`**。如果工具的自动模式跟随 Windows 默认输入设备，遥控器听写时需要让它读到 `CABLE Output`。请始终以管理员身份运行 Remote Buddy 以确保所有功能正常工作（包括按键捕获、跨提权窗口快捷键注入，以及USB/IP 虚拟键盘驱动）。

| 工具 | 推荐的快捷键激活方式 | 集成说明 |
| :--- | :--- | :--- |
| **微信输入法（WeType）** | 按住说话 · 默认 `Ctrl + F5` | 在微信输入法「语音输入」设置中开启「快捷键全局生效」和「按住说话」 |
| **豆包输入法 / 客户端** | 按住说话 · 默认右 Alt (`RAlt`) | 在豆包中将「全局唤起语音」设为「持续模式」并保持左右修饰键完全一致（原理与细节见 [豆包配置指南](docs/doubao-voice-hotkeys.md)） |
| **腾讯 Chatterfly** | 按住说话 · 默认 `Ctrl + Shift + V` | Chatterfly 的「语音输入」同时支持「短按 或 按住 说话」两种触发；在「设置 → 语音设置」中保持快捷键一致（左 Ctrl + 左 Shift + V）并开启「快捷键全局可用」。Chatterfly 会忽略 `SendInput` 模拟按键，需以管理员身份运行 Remote Buddy，由应用自动准备驱动并激活虚拟键盘 |
| **Typeless 智能转写** | 单击切换 · Remote Buddy 预设 `Ctrl + Alt + V` | 在 Typeless 的快捷键设置中，让听写快捷键与 Remote Buddy 一致 |
| **Wispr Flow** | 按住说话 · 默认 `Ctrl + Win` | 在 Flow「设置 → General → Microphone」选择麦克风，再通过向导验证转写 |
| **Windows 语音听写** | 单击切换 · `Win + H` | Windows 10/11 原生内置免安装，将系统默认输入设备设为 `CABLE Output` |
| **其他语音工具** | 自定义快捷键 | 不限定具体工具；设定触发方式与快捷键后，通过向导检测框实测语音识别文本即可适配 |

按键映射支持按前台应用覆盖：在「应用范围」中选择已添加的应用后，该应用使用独立的单击、双击、长按动作，其余应用继续使用全局映射。点「选择已安装应用」可从桌面程序和 Microsoft Store 应用中直接添加，也可以用「浏览」手动指定 EXE。

在「输入法集成」中最多可保存五个通过向导验证的语音集成模式。完成页可修改名称，清空后恢复为「输入工具 · 快捷键」。在「按键映射 → 语音控制」中，可以循环切换，也可以选择「切换到指定语音集成模式」，在下方的「目标模式」中选择已有模式并点击「应用」。直达按键按列表序号生效，删除模式后，后续序号会前移。目标序号不存在时，当前模式保持不变。录音期间的切换会在本次录音结束后生效，重启后仍保留选择。

Windows 版已移除按键映射总开关。连接遥控器后，当前映射始终生效，包括旧配置里曾关闭映射的情况。要停用某项动作，请在「按键映射」中清除对应的单击、双击或长按设置。

**「按键直通」仅支持 `Up / Down / Left / Right / Ok` 五键**，与 macOS 版语义一致：Hook 始终清零、不向系统发送按键；设为直通后由 App 按可配置的发送键码发出 `KeyDown`/`KeyUp` 与连发（Ok 默认 `Space`），不执行映射动作。其余按键不允许直通，映射页也没有「恢复直通」按钮；「清除设置」仅对双击／长按开放。常用语面板因此可使用全部按键。更多细节见 [按键监听与快捷键注入规范](docs/input-and-hotkeys.md)。

---

## 架构与技术栈

```text
普通键 → `WUDFHost.exe` 单 Gadget Hook（按 MAC 归属，一律清零并上报原始报告）
       → App 按型号解码并按蓝牙地址路由
       → 五键直通按配置键码发 KeyDown/KeyUp，其余执行单击 / 长按 / 双击映射（快捷键优先使用 USB/IP）
语音键 → BLE GATT 的 ATVV 控制通知 → 取得语音占用 → USB/IP 虚拟键盘
麦克风 → ATVV 音频通知 → IMA ADPCM 解码 → WASAPI → VB-CABLE 虚拟麦克风 → 输入法
```

| 模块 | 实现方案 |
| :--- | :--- |
| **运行时与语言** | **.NET 10 LTS** (C# 13) |
| **桌面界面** | **WPF** + [WPF-UI](https://github.com/lepoco/wpfui)，使用自包含单文件绿色 `.zip` 发布 |
| **蓝牙通信** | Windows 10/11 原生 WinRT BLE API (`Windows.Devices.Bluetooth`) |
| **音频解码与推流** | 纯 C# IMA ADPCM 解码器（含 `AUDIO_SYNC` 校准）+ [NAudio](https://github.com/naudio/NAudio) WASAPI Render 推流 |
| **虚拟麦克风** | [VB-CABLE](https://vb-audio.com/Cable/)（WHQL 认证虚拟声卡；应用内支持下载校验与引导安装） |
| **按键拦截与注入** | `WUDFHost.exe` + Frida Gadget 单宿主多设备按 MAC 清零并上报原始报告、`HIDMaestro` / `usbip-win2` USB/IP 虚拟键盘发送语音和映射快捷键，部分非语音操作可使用 Win32 `SendInput` |

---

## 项目文档

- [Windows 遥控器输入实现](docs/windows-remote-input.md) · 各型号经 `WUDFHost.exe` Hook 的报告路径、解码与多遥控器并发规则
- [G9N9N 兼容性与诊断日志](docs/g9n9n-compatibility.md) · 各批次报文编码、历史抓包留档及当前 Hook 日志核对方式
- 本地日志和「复制诊断」保留设备和版本、遥控功能键、快捷键、已识别的 HID 与 ATT 控制报文、路径及错误上下文。采集时排除音频、转写、键入正文和剪贴板。复制会附带近期日志，并从磁盘上当前及轮转文件补齐可用记录。排查更早的问题可从「打开日志文件夹」获取相关文件。
- [Windows 蓝牙遥控器输入分层](docs/windows-ble-input-layers.md) · 对照蓝牙核心、UMDF Hook、WinRT GATT 与 Raw Input 各层可见的信号
- [Frida Gadget 驱动宿主 HID 拦截设计](docs/frida-gadget-hid-tap-design.md) · 单 Gadget 多设备复用、HOGP / `UMDF_COPY_IOCTL` 全清零策略与直通语义
- [Windows 原生键盘键拦截方案调研与评估](docs/windows-keyboard-interception-options.md) · 评估用户态 Hook、内核键盘过滤驱动（Interception / 自研 KMDF）与 UMDF 注入方案的边界与签名门槛
- [豆包语音快捷键与 USB/IP 虚拟键盘](docs/doubao-voice-hotkeys.md) · 说明豆包对 `LLKHF_INJECTED` 的过滤机制、USB/IP 虚拟键盘路径与验收步骤
- [虚拟音频与驱动集成方案](docs/virtual-audio-and-driver.md) · Windows DSE 驱动签名约束、VB-CABLE 状态检测流转与 WASAPI 推流设计
- [按键监听与快捷键注入规范](docs/input-and-hotkeys.md) · 五键直通、Pre-roll / Drain 时序保证及 UIPI 权限说明
- [小米 RC003 按键与 Windows 报告](docs/xiaomi-rc003-buttons.md) · 键盘 Usage（含 `0xF1`/`0x80`/`0x81`）与默认映射
- [G9N9N 按键与 Windows 报告](docs/g9n9n-buttons.md) · HID 索引、Consumer Usage、智能切换模式及默认映射
- [G10S Pro BT 按键与 Windows 报告](docs/g10s-pro-bt-buttons.md) · 5 个 HID 集合、Report 1/2/3 映射与 Hook 全量拦截链路
- [ATVV 协议参考](docs/device-protocols.md) · [软件架构](docs/architecture.md)

---

## 外部依赖、参考项目与致谢

### 外部依赖与运行组件

| 组件 | 版本 | 许可协议 | 用途与分发说明 |
| :--- | :--- | :--- | :--- |
| **[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)** | `8.4.0` | MIT | MVVM 源生成与命令绑定基础设施 |
| **[WPF-UI](https://github.com/lepoco/wpfui)** | `4.0.3` | MIT | 现代 Fluent 风格 WPF 控件与主题样式 |
| **[NAudio](https://github.com/naudio/NAudio)**（`NAudio.Wasapi` / `NAudio.Core`） | `22.0.0` / `2.2.1` | MIT | WASAPI 虚拟音频设备枚举、状态审计与低延迟音频推流 |
| **[Frida Gadget](https://github.com/frida/frida/releases/tag/17.32.3)** | `17.32.3` | wxWindows Library Licence | 基于上游源码通过 `.github/workflows/build-frida-gadget.yml` 自建 QuickJS-only 二进制（x64 / ARM64，发布于 [`frida-gadget-17.32.3-qjs`](https://github.com/zfdang/remote-buddy-windows/releases/tag/frida-gadget-17.32.3-qjs)），构建期下载并校验 SHA-256，作为 `RemoteBuddyHidTap.dll` 随包分发，用于在 `WUDFHost.exe` 内 Hook HID 报告 |
| **[HIDMaestro](https://github.com/hifihedgehog/HIDMaestro/releases/tag/v2.3.0)** | `2.3.0` | MIT | 构建期自动下载并校验 SHA-256，用于通过 USB/IP 接口创建发送全局语音快捷键所需的硬件级虚拟键盘 |
| **[usbip-win2](https://github.com/vadimgrn/usbip-win2/releases/tag/v.0.9.8.1)** | `0.9.8.1` | BSD-2-Clause | 经微软签名的 Windows USB/IP 主机控制器驱动（随 HIDMaestro 配合发送硬件级语音快捷键） |
| **[VB-CABLE Virtual Audio Device](https://vb-audio.com/Cable/)** | Pack 46 | Donationware（VB-Audio Software） | 微软 WHQL 认证虚拟音频线驱动；**本仓库及安装包不打包或二次分发 VB-CABLE**，由用户按其自身许可独立安装 |

完整的第三方版权声明、许可证全文及对应源码归档链接请参阅 **[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)**。

### 参考项目与致谢

本项目在 Windows 平台实现蓝牙电视遥控器低延迟语音输入与按键捕获的过程中，参考并汲取了以下开源项目的经验与设计：

1. **[remote-buddy (macOS 原生版)](https://github.com/zfdang/remote-buddy)**：Remote Buddy 原创 macOS 项目，定义了完整的 ATVV 协议状态机、防吞字时序、交互向导与产品界面设计；
2. **[MoteDeck](https://github.com/HZDavy/MoteDeck)**：启发了 Windows 下蓝牙遥控器系统消息交互与按键映射的探索；
3. **[windows-remote-mic-app](https://github.com/BenjmSek/windows-remote-mic-app)**：为 Windows 下 BthPort ETW Event 402 内核事件捕获、HID GATT 分析及豆包注入机制研究提供了重要参考；
4. **[10RemoteHub](https://github.com/yizhixiaoheigou/10RemoteHub)**：启发了零注入 + 特权能力服务化（`127.0.0.1` 通信）、外接蓝牙棒 WinUSB 直连以及 `WinUHid` / VB-CABLE 安装保护等 Windows 侧实现方案的对比与取舍。
5. **[RcHarness](https://github.com/tokenzz-vip/RcHarness)** 为跨应用共享按键方案、组合动作和键位速查浮窗提供了设计参考。

---

## 从源码构建与测试

开发环境需要 **Windows 10 / 11** 与 `global.json` 指定的 **.NET 10 SDK 10.0.404**（构建 `RemoteBuddy.Platform.Windows` 时会通过 MSBuild 自动下载并校验 `HIDMaestro-v2.3.0.zip`）：

```powershell
# 还原、编译并运行全部单元测试
dotnet test RemoteBuddy.sln -c Release

# 或使用构建/测试脚本
.\scripts\build.ps1
.\scripts\test.ps1
```

更新检查以官网清单为准，Windows 仓库的公开 Release 仅在官网清单不可用时作为兜底。当新版本提供可校验的下载直链、SHA-256 与 ECDSA 更新签名时，可在「关于」页点击**「一键更新」**：优先从官网镜像下载，若官网下载或校验失败则自动回退到同版本的 GitHub Release；校验通过后优雅退出、替换 `RemoteBuddy.App.exe` 与 `RemoteBuddyHidTap.dll`，再按原启动参数重启；程序目录需要管理员写入权限时会请求一次 UAC 提权，校验或替换失败则回滚到旧版本并提示手动下载。发布完成后，Windows 发布工作流在最后一步通过 `workflow_dispatch` 触发 `zfdang/remote-buddy` 的 `static.yml`（Deploy static content to Pages），把最新 Release 的 Windows 包与 `windows-latest.json` 镜像到官网。维护者需在 Windows 仓库的 Actions secrets 中配置 `TOKEN_TO_CALL_REMOTE_BUDDY`，使用限定到 `zfdang/remote-buddy` 且具有 Actions 写权限的凭据；未配置时工作流记录警告并跳过官网刷新，触发失败则报错，应用仍可通过 GitHub 检查更新。

发布包通过 GitHub Actions 工作流分别针对 `win-x64` 和 `win-arm64` 使用 `dotnet publish -c Release -r <rid> --self-contained true -p:PublishSingleFile=true` 生成免安装 `.zip` 压缩包（附带 `LICENSE` 与 `THIRD_PARTY_NOTICES.md`）。同一 Release 的 `_source.zip` 包含应用、HIDMaestro SDK、usbip-win2 驱动及其固定 vcpkg 子模块的对应源码。包内清单记录对应提交、源码与二进制包的 SHA-256。发布工作流固定 .NET SDK 补丁版本，解压最终 ZIP 并验证 EXE 可启动和退出。同一标签只接受提交及附件摘要均一致的重跑。Windows 10 验收可在支持的实体机或虚拟机上运行 `scripts/Test-WindowsReleasePackage.ps1 -Package <ZIP> -ExtractTo <新目录>`。

当前公开 Release 中的 `RemoteBuddy.App.exe` 仍未进行商业 Authenticode 签名。为防止更新包在分发链路中被篡改，发布工作流使用 ECDSA P-256 私钥对发布 ZIP 及其中的 `RemoteBuddy.App.exe`、`RemoteBuddyHidTap.dll` 摘要生成 `Remote_Buddy_Windows_<tag>_<arch>.sig.json` 签名清单，并在构建期将对应公钥写入客户端；应用内「一键更新」在下载与提权替换阶段均会强制校验该签名，验证失败则拒绝升级。维护者需在 GitHub Actions 配置仓库 Secret `WINDOWS_UPDATE_SIGNING_PRIVATE_KEY` 和变量 `WINDOWS_UPDATE_SIGNING_PUBLIC_KEY`（同时在 `zfdang/remote-buddy` 配置同名公钥变量供官网镜像校验）。

---

升级 .NET SDK 时，如果 Windows Desktop 运行时版本跟着改变，请将对应上游 WPF 版本的 `THIRD-PARTY-NOTICES.TXT` 添加到 `licenses/dotnet-wpf/<运行时版本>/`，并更新第三方声明中的来源。缺少对应版本的声明时，自包含发布会停止并提示路径。

要锁定未来 Release 的标签和附件，请在 GitHub 仓库的 **Settings → General → Releases** 中启用 **Enable release immutability**。发布流程验证标签与附件摘要。如果 GitHub 报告 Release 可变，工作流会记录警告。 [GitHub 设置说明](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/establish-provenance-and-integrity/prevent-release-changes)

## 开源许可

本项目以 **[GPL-3.0-only](LICENSE)** 开源发布。
