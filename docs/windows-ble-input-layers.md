# Windows 蓝牙遥控器信号处理分层架构总结

在 Windows 上接收蓝牙低功耗（BLE）遥控器的输入时，信号会从底层无线协议一路穿过系统蓝牙驱动、HID 子系统，最终到达桌面应用窗口。**不同层次看到的信号完整度、设备身份信息、独占拦截能力以及权限/侵入性代价完全不同**。

这也是为什么针对不同遥控器（如 Google Chromecast `G9N9N`、小米 `RC003`）和不同 Windows 版本（Windows 10 / 11），往往需要跨越多个层次做组合取舍，而不是靠单一 API 通吃所有按键与语音流。

---

## 一、从底层到应用层的五层信号模型

```text
[物理蓝牙遥控器]
   │
   ▼ (无线 BLE ATT / L2CAP)
┌─────────────────────────────────────────────────────────────────────────┐
│ 第 1 层：蓝牙核心传输层 (BthPort.sys / HCI / L2CAP / ATT)                │
│  · 可见：原始 ACL 包、连接句柄、ATT Opcode 与句柄                         │
│  · 早期 ETW Event 402 采集已从生产代码移除                               │
└─────────────────────────────────────────────────────────────────────────┘
   │
   ▼ (UMDF HidOverGatt 驱动解包 GATT Report)
┌─────────────────────────────────────────────────────────────────────────┐
│ 第 2 层：用户态 HID-over-GATT 驱动层 (WUDFHost.exe / hidovergatt.dll)   │
│  · 可见：完整 HID 报告、宿主 PID、ContainerID / 蓝牙 MAC                 │
│  · 方案：Frida Gadget Hook（当前生产主力，报告清零并上报原始报文）        │
└─────────────────────────────────────────────────────────────────────────┘
   │                                  │
   │ (私有服务直接交给 WinRT)         │ (标准 0x1812 HID 服务被系统接管)
   ▼                                  ▼
┌──────────────────────────────┐  ┌───────────────────────────────────────┐
│ 第 3 层：WinRT GATT API 层    │  │ 第 4 层：Windows HID 与原始输入层      │
│  · 私有服务(ATVV语音): 可直接 │  │  · 直接 HID 句柄 (HidDeviceReader)     │
│    读写与订阅，天然带蓝牙地址 │  │  · Win32 Raw Input (WM_INPUT / hDevice)│
│  · 标准 HID (0x1812):         │  │  · 系统会过滤/吞掉非常规 Usage 或保留 │
│    通常返回 AccessDenied      │  │    VKey=0xFF，仅监听无法直接拦截系统键 │
└──────────────────────────────┘  └───────────────────────────────────────┘
                                      │
                                      ▼ (OS 按键翻译与焦点分发)
                                  ┌───────────────────────────────────────┐
                                  │ 第 5 层：窗口与系统键盘消息层          │
                                  │  · WM_KEYDOWN / WM_APPCOMMAND / Hook   │
                                  │  · 已丢失物理设备来源，极易与本机键盘混 │
                                  └───────────────────────────────────────┘
```

---

## 二、各层次的能力边界与典型方案

### 第 1 层：蓝牙核心传输层（`BthPort.sys` / L2CAP / ATT）
- **能拿到什么信号**：蓝牙控制器与 `BthPort.sys` 交换的底层 HCI / ACL 包与 ATT 通知。
- **早期角色**：曾通过 BthPort ETW Event 402 补取被系统吞掉的键（小米 `0xF1`/`0x80`/`0x81`、G9N9N 全量按键），但存在连接句柄归属需探针关联、不同 Windows 版本裁剪载荷、只读无法阻断原生键等限制。
- **现状**：**生产代码与单元测试中均已移除 ETW 采集**（`WH_KEYBOARD_LL` 同时移除）；仅配置兼容测试保留旧 `Source: Etw` 取值，用于验证旧配置会被安全忽略。

---

### 第 2 层：用户态 HID-over-GATT 驱动层（`WUDFHost.exe`）
- **能拿到什么信号**：Windows 用户态驱动宿主进程 `WUDFHost.exe` 内的 `microsoft.bluetooth.profiles.hidovergatt.dll` 回调与 `UMDF_COPY_IOCTL` 复制缓冲区（详见 [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md)）。
- **核心优势**：
  - 处于 `BthPort` 与 Windows 键盘类翻译器之间的咽喉，可拿到未经系统吞键的完整原始报告，并从 PnP 注册表与驱动内存读取精确的 `ContainerID` 和蓝牙 MAC；
  - 可在报告上抛给系统前**整包就地清零**，只把原始报文上报 App，从而同时实现按设备精确阻断与映射／直通。
- **工程约束**：
  - 通过内置 104 个 `hidovergatt.dll` SHA-256 布局表定位私有回调 RVA 与地址偏移，不联网下载 PDB；
  - 需管理员权限加载 Frida Gadget，按 `HostPid` 单 Gadget 同宿主多设备复用，带令牌认证与 5 秒租约保活；
  - 注入系统进程可能被第三方安全软件拦截，界面统一以「Frida 注入」呈现状态。

---

### 第 3 层：系统 WinRT GATT API 层（`Windows.Devices.Bluetooth`）
- **能拿到什么信号**：
  通过公开 API `BluetoothLEDevice` 直接发现 GATT 服务、读写特征值与订阅通知。
- **核心优势与边界分化**：
  - **非系统独占的自定义服务（如 ATVV 语音服务）**：第 3 层是最佳选择——稳定、免提权、天然与目标设备蓝牙地址一对一绑定。Remote Buddy 支持的各型号遥控器语音键控制（`StartSearch`/`AudioStart`/`AudioStop`）与 IMA ADPCM 音频流全部走这一层。
  - **标准 HID over GATT 服务（UUID `0x1812`）**：在 Windows 上通常由系统 HID 驱动独占保护，应用层用 WinRT 枚举/打开 HID Report 特征通常会直接被拒（`AccessDenied`），无法作为通用的普通按键采集来源。

---

### 第 4 层：Windows HID 类与原始输入层（直接 HID 读取 / Raw Input）
- **能拿到什么信号**：
  - **直接 HID 设备读写（`HidDeviceReader`）**：对未被键盘独占的 HID 集合（如部分消费控制集合）直接打开设备接口读报告；
  - **Win32 Raw Input（`WM_INPUT`）**：同时覆盖 `RIM_TYPEKEYBOARD`（系统已翻译的虚拟键码 VKey 和扫描码 MakeCode）与 `RIM_TYPEHID`（原始 HID 消费类报告），且每条消息附带物理设备句柄 `hDevice`，可通过设备路径中的 VID/PID、蓝牙地址或 `ContainerID` 做实体识别。
- **核心优势**：
  - **标准公开用户态接口**，无需管理员权限，无需驱动或系统敏感日志开关，延迟低、来源句柄清晰。
- **天然短板与挑战**：
  - **OS 翻译丢失**：对于键盘页非常规 HID Usage（如小米 RC003 的返回键 `0x00F1`、部分音量 Usage）或某些遥控器的全集报告（如测试环境下的 G9N9N），Windows 键盘类驱动可能不交付上层或返回 `VKey=0xFF`；
  - **无法拦截原生传递**：Raw Input 只是系统同时抄送给应用的只读事件流，无法阻止同一记按键继续被前台应用当成原生按键或触发系统功能（例如 `Win` / `Home` / `Sleep`）。

---

### 第 5 层：窗口输入消息与全局键盘钩子层（`WM_KEYDOWN` / `WM_APPCOMMAND` / Hook）
- **能拿到什么信号**：
  经过桌面窗口系统分发后的虚拟键码与多媒体命令（以及通过底层钩子做全局按键拦截/改键）。
- **核心边界**：
  - **无法直接分辨来自哪一台物理设备**（同一台电脑上本机键盘与多只蓝牙遥控器的按键会混在一起）；
  - 因此本项目的正式映射路由层**不从第 5 层识别遥控器来源**（物理归属必须留在第 1–4 层解决）。

---

## 三、五层能力对照总表

| 层次 | 代表技术 | 能拿到被系统吞掉的键吗？ | 如何绑定到指定物理遥控器 | 能否阻断原生按键传递 | 权限 / 系统风险 | 本项目采用定位 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **第 1 层：蓝牙核心/ETW** | BthPort ETW Event 402 | 能（原始 ATT 通知字节） | 出站探针 UUID / 入站应答关联 ACL 句柄 | 否 | 载荷受系统版本影响 | **生产已移除**（历史参考） |
| **第 2 层：UMDF 驱动内部** | Frida Gadget Hook `WUDFHost.exe` | **能**（最完整原始 HID 报告） | PnP 注册表 `HostPid` + 正/反序 MAC / `ContainerID` | **能**（一律清零并上报 App） | 需管理员权限与内置 DLL 布局表；可能被安全软件拦截 | **所有目标遥控器普通键主力** |
| **第 3 层：WinRT GATT API** | `BluetoothLEDevice` / GATT 订阅 | HID (`0x1812`) 通常受阻；**私有服务全可见** | 直接绑定目标蓝牙对象 | 否（私有服务不会被 OS 当按键） | 低：微软官方第一方公开 API | **ATVV 语音键与麦克风音频唯一主力路径** |
| **第 4 层：HID / Raw Input** | `HidDeviceReader`、`WM_INPUT` | **部分不能**（依赖 OS 翻译与独占策略） | `hDevice` / 设备路径 / `ContainerID` | 否（仅只读监听） | 低：标准公开 API，无需提权 | **Hook 生效时忽略；仅作非 Hook 设备与向导验证** |
| **第 5 层：窗口与快捷键层** | `WM_KEYDOWN`、`SendInput` | 不能（Hook 已清零） | **无物理来源身份** | 全局 Hook 已移除 | 低～中（受 UIPI 权限边界约束） | **仅由 App 输出映射与直通键，不作为输入来源** |

---

## 四、项目中的实际组合策略

1. **语音与麦克风（第 3 层）**：始终走公开的 WinRT ATVV 服务，稳定、不抢占、不依赖 HID Hook 状态。
2. **普通按键（第 2 层）**：所有已配置遥控器默认由 `WUDFHost.exe` 内单 Gadget 按 MAC 认领并**全清零**，原始报告送 App；App 按型号解码后执行映射，或对五键发送配置键码的 `KeyDown`/`KeyUp`。Hook 生效时忽略 Raw Input / 直接 HID，避免双重触发。
3. **输入与输出分离**：Hook 层永不向系统发键，系统原生 HID 不再产生按键；App 是唯一的按键输出方，因此常用语面板可以使用全部按键（包括方向键与 OK）。
4. **探测与新硬件验证**：「新遥控器探测」复用同一 `WudfHidTapReceiver` 采集 `hogp_report` / `keyboard_report` / `consumer_report` 原始 hex，主 App 在探测期间暂停自身 Hook。

---

## 相关文档

- [同类 Windows 蓝牙遥控器方案技术实现对比](remote-voice-implementations-comparison.md)
- [Windows 遥控器输入实现](windows-remote-input.md)
- [Remote Buddy 软件架构设计](architecture.md)
- [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md)
- [G9N9N 按键与 Windows 报告](g9n9n-buttons.md)
- [小米 RC003 按键说明](xiaomi-rc003-buttons.md)
