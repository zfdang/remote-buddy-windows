# 同类 Windows 蓝牙遥控器方案技术实现对比

本文对目前同类思路的四个 Windows 实现在核心链路上的异同进行系统梳理与对照，作为后续架构演进、兼容性排障与设计取舍参考：

1. **Remote Buddy (`remote-buddy-windows`)**：C# / .NET 10 LTS + WPF（本项目）
2. **`ZSTDJan/windows-remote-mic-app` (WRM)**：Python + Qt/PySide6（偏重深度适配豆包 / 微信输入法的分支）
3. **`HZDavy/MoteDeck`**：Python + Qt/PySide6（偏向通用按键宏与可配置快捷键的同源分支）
4. **`yizhixiaoheigou/10RemoteHub`**：Rust + Tauri（跨 macOS / Windows / Android，MIT；零进程注入，拆分系统服务处理特权能力）

---

## 一、整体技术栈与设计哲学差异

| 维度 | **Remote Buddy（本项目）** | **`ZSTDJan/windows-remote-mic-app`** | **`HZDavy/MoteDeck`** | **`yizhixiaoheigou/10RemoteHub`** |
| :--- | :--- | :--- | :--- | :--- |
| **开发语言与运行形态** | C# / .NET 10 LTS，原生 WPF，单文件自包含发布 | Python + Qt/PySide6 + 多子进程（BLE 扫描/诊断/提权采集/Frida 宿主） | Python + Qt/PySide6 + 多子进程 | Rust + Tauri，安装包内置 `10RemoteHubDriverService.exe` 与多个 LocalSystem 服务 |
| **核心工程取向** | **单 Gadget 驱动宿主全量拦截 + App 统一输出**：注入 `WUDFHost.exe` 但不 Hook 输入法，不加载内核驱动，所有按键由 App 映射或发直通键码 | **极致突破系统与输入法限制（高侵入）**：为了无视 Windows 吞键、ETW 裁剪和豆包过滤标记，广泛使用 Frida / Gadget Hook 驱动与输入法 | **去耦合输入法私有协议 + 通用硬件化注入**：剥离了对豆包/微信输入法的私有 Hook，保留 `WUDFHost` Frida 采集与多注入后端 | **零注入 + 特权能力服务化 + 外接蓝牙棒直连**：桌面主程序保持非提权，通过 `127.0.0.1` 通信调用 `10RemoteHubKeyTap`、`10RemoteHubWinUHid` 与 `WinUSB` 助手，支持拍照学键覆盖四类遥控器 |
| **核心取舍逻辑** | 用内置 DLL SHA-256 布局表避免 PDB 依赖，以全清零 + App 输出换取与 macOS 一致的直通/常用语语义 | 只要能通过 SHA-256 与机器码门控校验就敢 Hook，功能耦合最深 | 把“虚拟键盘”与“通用快捷键录制”抽象出来，减少输入法升级维护负担 | 用多组件/服务化与可选外接 USB 蓝牙棒绕开系统栈限制，代价是安装/服务面更重且第 4 类需额外硬件 |

---

## 二、核心环节横向对照总表

| 核心处理环节 | **Remote Buddy（本项目）** | **`ZSTDJan/windows-remote-mic-app` (WRM)** | **`HZDavy/MoteDeck`** | **`yizhixiaoheigou/10RemoteHub`** |
| :--- | :--- | :--- | :--- | :--- |
| **1. 小米 `RC003` 普通键与绑定** | **`WUDFHost.exe` 单 Gadget Hook（PnP `ContainerID` / `HostPid` + MAC）** 捕获 8B 键盘报告（含返回 `0xF1`、音量加减 `0x80`/`0x81`、语音 F5）并整包清零上报 App，App 按 v2 映射输出；Hook 生效时忽略 Raw Input | **Raw Input（`ContainerID` 过滤）+ Frida Gadget Hook `WUDFHost.exe`** 拦截 `UMDF_COPY_IOCTL` (`0x80018483`) 读取原始 9 字节报告并按需清零；通过调用栈 `NtQueryKey` / `ContainerID` 或独占进程确认实体 | 与 WRM 同源：**Raw Input + Frida 注入 `WUDFHost.exe`** 截取与抑制底层 HID 报告 | 归入第 4 类「外接蓝牙棒直连」：**微软 `WinUSB` 接管独立 USB 蓝牙棒 + 纯 Rust 用户态 BLE HCI 协议栈（`ble-hci-direct`）**，完全绕开 Windows 蓝牙/HID 栈（需额外蓝牙棒）；另注明 `RC001` ATV Voice 批次按第 2 类处理 |
| **2. Chromecast `G9N9N` / `GY3LE` / `ZTKA-IR57` 普通键与绑定** | **`WUDFHost.exe` 单 Gadget Hook `HogpGattAdapter::OnReportValueChanged`**：内置 104 个 `hidovergatt.dll` SHA-256 布局表（无 PDB），按 `this + address_offset` 的 6B MAC 正/反序认领，整包清零并上报原始报告；App 按型号解码。兜底为 `UMDF_COPY_IOCTL` 9B/3B 通道 | 主路径 **完全放弃 BthPort ETW**，改由 **Frida Attach / Gadget 注入 `WUDFHost.exe`** Hook `HogpGattAdapter::OnReportValueChanged`；<br>从 `BTHLEDevice` 注册表取 `HostPid` + MAC，在回调入口直接比对 `this + address_offset` 的 6 字节 MAC（内置 Win10/Win11 数十个 DLL SHA-256 偏移表 + 在线下载微软 PDB 兜底）；<br>旧版 `ButtonReceiver`（纯 ETW）要求双向探针严格匹配且无兜底，15 秒直接超时报 `source_timeout` | 同样切换至 **Frida Attach `WUDFHost.exe` Hook `OnReportValueChanged`** + MAC 归属（内置单个已知 SHA-256，其余依赖联网下载微软 PDB 解析符号）；<br>旧版 ETW 代码同样无出站丢失兜底 | 归入第 3 类「系统读不全蓝牙」：**BthPort ETW Event 402（`EtwLogSensitiveData=1`，需重启一次）托管于 LocalSystem 服务 `10RemoteHubKeyTap`**，经 `127.0.0.1` 回环将绑定后的短通知转交非提权主进程 |
| **3. 标准蓝牙 / 2.4G 遥控器与原键拦截** | 标准 BLE（`G10S` / `T1`）的 `managed` 按键纳入 `WUDFHost.exe` Hook（HOGP 或 `UMDF_COPY_IOCTL` 报告清零并转发给 App，仅 `Up`/`Down`/`Left`/`Right`/`Ok` 五键可设为可配置键码直通）；内置 `non-managed` 报告（`G10S`/`T1` 飞鼠、`T1` 背面全键盘及确定/方向键）保持原样由 Windows 原生处理 | 未重点覆盖 2.4G `WinUSB` 接收器直连 | 未重点覆盖 2.4G `WinUSB` 接收器直连 | 第 1 类 2.4G（`0416:0602` / `0416:0601`）用微软 `WinUSB` 独占接管（`1915:1025` 免驱 UAC 麦走共享 HID）；第 2 类标准 BLE（`620A:0407`）用 Raw Input + **fail-open 55 ms `WH_KEYBOARD_LL` ↔ `WM_INPUT` 关联过滤（`SuppressionFilter`）**，共享 HID 下方向/音量键仍会触发系统默认动作 |
| **4. 语音快捷键过 `LLKHF_INJECTED`（含豆包）** | **微软签名 `usbip-win2` (0.9.8.1) + `HIDMaestro` 公开 USB/IP 接口** 创建真实虚拟 USB 键盘；仅用于豆包等语音工具快捷键，保留左右修饰键，无 `LLKHF_INJECTED`；不修改受信任根证书 | **不建虚拟键盘**：继续 `keybd_event` 并附加 64 位秘密票据（`dwExtraInfo = 0x524D4943...`），由 **`DoubaoPhysicalizer` 用 Frida 注入豆包 `ImeService.exe`** 在回调内将 `flags & ~0x12` 与 `dwExtraInfo` 清零（支持 `0.9.0.0`–`1.0.0.23` 多版本 RVA/签名表） | **按按键可选三种注入后端**：默认 `SendInput`、**`WinUHid`**（基于 MIT 开源 `WinUHidDriver` / Microsoft VHF，需导自签名证书并建 `Root\WinUHid` 设备）、**`Interception`**（内核过滤驱动，需安装并重启） | 默认 `SendInput`；可选 **`WinUHid` UMDF 虚拟 USB 键盘**，由 LocalSystem 服务 **`10RemoteHubWinUHid`** 通过纯 Rust IOCTL（`\\.\WinUHid`）经 `127.0.0.1` 驱动，主进程保持非提权、无需重启、支持 Secure Boot |
| **5. 输入法控制策略** | 纯靠豆包公开的「全局唤起语音（持续模式/长按模式）」快捷键，**不 Hook 输入法、不调用私有 COM / 管道**，对输入法版本升级不敏感 | 深度绑定：<br>1. 调未公开 TSF COM 接口 `IAICProxy` 切换前台输入法到豆包 / 微信输入法；<br>2. 连豆包私有命名管道 `\\.\pipe\ObricIme\oime-server`（`rpc.dll`）发 `0x3E9` 停止语音；<br>3. 可在豆包 `CallNextHookEx` 处吞掉末尾快捷键防止漏字；另有 `WeTypeVoiceControl` | **彻底剥离输入法私有耦合**：删除豆包 RPC 与微信输入法专控，只重放用户录制的通用快捷键（使用 `WinUHid` 时自动禁用长按重复，避免状态报告反复触发误判松开） | **不 Hook 输入法**：通过快捷键唤起目标输入法，说话期间临时切换系统默认麦克风到虚拟麦克风（或标准 USB 麦克风）并在结束后恢复 |
| **6. 语音音频采集与传送至输入法** | WinRT GATT（ATVV）→ 纯 C# IMA ADPCM 解码为 16 kHz / 16-bit / Mono PCM → **`NAudio` 原生 WASAPI Render** → **`VB-CABLE` (`CABLE Input` → `CABLE Output`)** | WinRT GATT（ATVV）→ IMA ADPCM 解码 → **Python `sounddevice` (PortAudio)**（排除 WDM-KS，按 WASAPI > DirectSound > MME 选择）→ **`VB-CABLE` (`CABLE Input` → `CABLE Output`)** | 同 WRM（Python `sounddevice`/PortAudio → `VB-CABLE`；额外兼容 `CABLE In 16ch` 端点名，并支持直接呈现 `DJI Mic 2` 等系统真实录音输入状态） | 多编码解码（`ATV Voice` IMA-ADPCM、`G.722.1`、`HID mSBC` 或免驱 `usb_audio_mic`）→ **WASAPI** → **`VB-CABLE`**（说话期间临时切默认麦克风，结束后恢复） |
| **7. VB-CABLE 安装与就绪校验** | 应用内双源校验下载（优先固定版本 Pack 46 镜像，回退官网），调官方安装器交互授权；通过 WASAPI 真实打开 16kHz 流检测是就绪、未装还是待重启 | 构建期随包固化 `VBCABLE_Driver_Pack45.zip`（SHA-256 校验），点击按钮以 `runas` 拉起 `VBCABLE_Setup_x64.exe`；用 PortAudio + 独立子进程做探测与环回检查 | 同 WRM（打包固定 `Pack45` ZIP + `runas` 启动官方 `x64` 安装程序 + PortAudio 端点枚举验证） | 安装包内置并 SHA-256 校验 **`VBCABLE_Driver_Pack45.zip`**，通过 `10RemoteHubDriverService.exe --install-vbcable` 安装并保护/快照原有默认播放与录音设备 |
| **8. 音频通话特殊保护机制** | `BufferedWaveProvider`（500 ms 上限）+ 50 ms `PreRollWaveProvider` 首音预存、结束先发关麦再排空尾帧最后松键、`50 ms MuteGuard` 自动解除本进程会话静音、`VbCableLoopbackProbe` 声学环回自检（相关性阈值 0.75） | 1. **`LoopbackProbe`**：向 `CABLE Input` 播放测试信号并从 `CABLE Output` 录回做互相关（阈值 `0.60`）验证通道真实导通；<br>2. **`MuteGuard`**：按住语音期间每 `50ms` 轮询检查自身播放会话，防微信输入法把虚拟声卡静音 | 同样保留了 **`MuteGuard`（50ms 防静音轮询）** 与独立音频后端线程控制 | 说话期间**临时将系统默认麦克风切到虚拟麦克风（说完恢复）**，并暂时静音其他向虚拟麦克风输出声音的程序、解除输入法静音（持久化状态以便意外退出后下次启动恢复） |

---

## 三、关键技术差异的深层原因分析

### 1. 蓝牙普通键与设备归属：ETW 路线 vs 驱动 Hook 路线 vs 外接蓝牙棒直连
- **Frida Hook `WUDFHost.exe`（Remote Buddy / WRM / MoteDeck 采用）** 彻底脱离 BthPort ETW，直接从 UMDF HID 驱动入口按 MAC / `ContainerID` 认领报文，并在驱动向上提交前整包清零、只把原始报告送 App。Remote Buddy 进一步采用**内置 104 个 `hidovergatt.dll` SHA-256 布局表（不联网拉 PDB）**、单 Gadget 同宿主多设备复用与 App 统一输出（五键可配置键码直通），降低 Windows 更新维护面（详见 [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md)）。代价仍是需管理员权限注入系统进程，可能被第三方安全软件拦截。
- **ETW 路线（10RemoteHub 第 3 类采用）** 无需注入系统驱动进程，10RemoteHub 把 ETW 采集拆进 LocalSystem 服务 `10RemoteHubKeyTap` 保持主界面非提权；实际效果取决于系统交付的报文及候选设备是否唯一。Remote Buddy 的 ETW 采集已移除。
- **外接蓝牙棒 WinUSB 直连（10RemoteHub 第 4 类采用）** 是另一条零注入思路：用微软自带 `WinUSB` 接管一只独立 USB 蓝牙适配器，直接跑纯 Rust 用户态 BLE HCI 协议栈（`ble-hci-direct`），完全绕过 Windows 蓝牙/HID 栈对 `0416:0300` 的拒绝以及内置蓝牙对 `2717:32B8` 过长连接间隔的丢包限制。代价是用户必须**额外准备并独占一只 USB 蓝牙棒**。

### 2. 豆包快捷键与 `LLKHF_INJECTED`：Hook 输入法 vs 虚拟键盘驱动
- **WRM** 为了零驱动安装，选择了 **“软件发键 + Frida 钩进豆包 `ImeService.exe` 洗白标记 + 私有管道/COM 控制”**。优点是不装虚拟键盘；代价是高度脆弱——豆包每次发版都可能更换 `ImeService.exe` 哈希和汇编结构（代码已不得不维护 5 个版本的签名表）。
- **MoteDeck** 转向通用化，直接把虚拟键盘后端做成了 **`WinUHid`（自签名 UMDF + VHF）与 `Interception`（需重启的内核过滤驱动）**。缺点是用户需要接受导入自签名证书或重启安装内核驱动。
- **10RemoteHub** 同样使用 **`WinUHid`**，但将其封装进可选的 LocalSystem 服务 **`10RemoteHubWinUHid`** 并以纯 Rust 直接走 IOCTL，保持主程序非提权运行。
- **Remote Buddy** 选取了中间最稳妥的点：借助**已自带微软签名的 `usbip-win2`（0.9.8.1）+ `HIDMaestro` USB/IP 接口**模拟真实 USB HID 键盘，既不向豆包进程打补丁，也不篡改系统根证书库或要求用户重启装过滤驱动，详见 [豆包语音快捷键与 USB/IP 虚拟键盘](doubao-voice-hotkeys.md)。

### 3. 音频到输入法链路：共同的终点（`VB-CABLE`），不同的护航细节
- 因为 Windows DSE 内核驱动签名限制，**四个项目最终全部依托 VB-Audio 官方签名的 `VB-CABLE` 建立用户态 `CABLE Input -> CABLE Output` 音频桥梁**，技术收敛度极高（10RemoteHub 额外支持自带标准 UAC 麦克风的 2.4G 遥控器免虚拟声卡直通）。
- WRM 和 MoteDeck 为规避 Python `sounddevice`/PortAudio 在部分机器上的句柄清理卡死、以及微信输入法自动静音其他播放会话的现象，衍生出了**独立环回检测子进程（`LoopbackProbe`）**和 **`50ms MuteGuard`**；而 Remote Buddy 直接以 C# 调用原生 `WASAPI` Render，音频栈更短更可控。

---

## 四、可借鉴的演进参考（按优先级）

1. **已落地的借鉴项**：
   - **播放防静音守卫（MuteGuard）**：`WasapiAudioPlayer` 在播放期间每 50 ms 检查自身在 `CABLE Input` 的 `SimpleAudioVolume.Mute`，被系统或输入法静音时自动恢复（`CheckPlaybackSessionMute`）。
   - **声学环回自检（LoopbackProbe）**：`VbCableLoopbackProbe` 向 `CABLE Input` 播放测试信号并从 `CABLE Output` 采集，计算互相关（阈值 0.75）验证音频通道真实导通；语音播放开始时自动让出测试通道。
2. **长期演进参考**：
   - 若后续具备 EV 代码签名与微软 Hardware Dev Center 认证预算，可评估以 KMDF Device-level UpperFilter 替代 `WUDFHost.exe` 注入，进一步降低安全软件冲突（详见 [Windows 原生键盘键拦截方案调研与评估](windows-keyboard-interception-options.md)）。

---

## 相关文档

- [Windows 蓝牙遥控器信号处理分层架构总结](windows-ble-input-layers.md)
- [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md)
- [Windows 遥控器输入实现](windows-remote-input.md)
- [豆包语音快捷键与 USB/IP 虚拟键盘](doubao-voice-hotkeys.md)
- [虚拟音频与驱动集成方案](virtual-audio-and-driver.md)
