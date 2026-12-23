# 按键监听与快捷键注入规范 (Input & Hotkeys)

本文档阐述 Windows 平台下遥控器按键的捕获层级限制、输入法端到端时序保证（首尾音防护）、SendInput 64位结构对齐与 UIPI 权限边界。

---

## 一、按键事件处理层级与系统限制

在 Windows 系统中，捕获和拦截外部 HID 设备的按键存在明确的系统级机制限制。必须清晰区分以下三个层级：

```text
┌─────────────────┐       ┌─────────────────┐       ┌─────────────────┐
│     Level 1     │       │     Level 2     │       │     Level 3     │
│   全局监听 (Sink)│  ──>  │   附加映射 (Add) │  ──>  │   替换屏蔽 (Block)│
└─────────────────┘       └─────────────────┘       └─────────────────┘
 Raw Input (RIDEV)        触发自定动作 + 原始动作   拦截原始系统动作
 (可区分遥控器设备)       (如音量键打字且调音量)     (低级钩子无法区分设备)
```

### 1. Level 1: 全局监听 (Passive Monitoring)
* **技术实现**：通过 Win32 [Raw Input API](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-rawinputdevice) 注册键盘（`0x01/0x06`）及 Consumer Control（`0x0C/0x01`），启用 `RIDEV_INPUTSINK` 标志。
* **特性**：窗口无焦点时也可接收 Windows 交付的报告。应用通过 `RAWINPUT.header.hDevice` 对应的设备标识匹配实体。参见 [Windows 遥控器输入实现](windows-remote-input.md)。
* **边界**：**Raw Input 纯粹作为监听者（Sink），绝不能阻止原始按键继续传递给系统！**

### 2. Level 2: 附加映射 (Additive Mapping)
* **行为**：捕获到遥控器按键后，触发用户配置的快捷键或文本注入，**但原始系统按键动作仍然会发生**。
* **示例**：若将遥控器“音量加”键映射为常用语，按下时会在屏幕上输入文字，**同时系统的音量条也会增加**。

### 3. Level 3: 替换原始动作 (Exclusive Replacement / Blocking)
* **驱动宿主进程拦截（WUDFHost.exe + Frida Gadget）**：
  * 传统 `SetWindowsHookEx(WH_KEYBOARD_LL)` 的 `KBDLLHOOKSTRUCT` 不包含设备句柄，无法可靠区分遥控器与物理键盘，且会给物理键盘引入延迟或误拦。Remote Buddy 已移除低级键盘钩子与 ETW 监听，改为在管理员权限下向蓝牙 HID 驱动宿主进程 `WUDFHost.exe` 注入内置的 Frida Gadget（`RemoteBuddyHidTap.dll`）。
  * 在 `WUDFHost.exe` 内，脚本按蓝牙 MAC 地址与设备句柄精确识别目标遥控器，并在 `HogpGattAdapter::OnReportValueChanged` 与 `UMDF_COPY_IOCTL` 路径上读取原始 HID 报告：对配置为自定义映射的按键，在向 Windows 上报之前**就地清零缓冲区**（阻止系统原生动作），同时将原始报文转发给 Remote Buddy；对配置为「按键直通」（`DirectPassthrough`）的按键，驱动宿主**不清零、直接透传**给 Windows 原生处理，且完全不影响电脑自带的物理键盘。
  * 详细设计、模块校验与安全边界参见 [Windows 按键拦截方案](windows-keyboard-interception-options.md)。
* **首选通道自动学习与回退**：
  * 同一次按键可能从多个通道到达。Remote Buddy 为每台遥控器的每个普通键自动学习首选通道（涵盖 WUDFHost 驱动宿主、直接 HID、Raw Input 与 GATT；配置兼容读取旧版 `Etw` 记录但不再生效）。只有同一通道上完整的按下和松开才会更新设备配置，重新连接时优先复用可用通道，型号、固件或 HID 版本发生已知变化时重新学习。
  * 若当前未以管理员权限运行或 `WUDFHost.exe` 注入不可用，应用会退回到只读通道（直接 HID / Raw Input / GATT）：仍可捕获大部分按键并触发映射，但无法在驱动层屏蔽原生系统动作（详见「权限与驱动」页诊断状态）。
  * 返回键、音量键、静音键以及支持自定义映射的导航键均按当前前台应用的有效映射处理；应用专属覆盖按差量保存，只作用于匹配的前台应用。

---

## 二、端到端时序保证：首音防截断与尾音防剪切

输入法与语音遥控器的联动绝非“按下发快捷键、松开立刻发结束”这么简单。由于蓝牙传输延迟与音频缓冲，时序必须严格编排：

```text
【语音启动流程 (Hold to Talk - Start)】
1. 用户按下遥控器语音键 (或遥控器上报 0x08 START_SEARCH)
2. 开启音频管线 Pre-roll 静音缓冲垫（50ms / 1600 字节 @ 16kHz 16-bit Mono）
3. 发送开始录音快捷键。豆包与 Chatterfly 使用已经准备好的 USB/IP 虚拟键盘，其他工具使用 Windows SendInput
4. 向遥控器下发 0x0C (MIC_OPEN) -> 接收 0x04 (AUDIO_START) 并提取 SessionID
5. 将 Pre-roll 缓冲与后续流数据无缝送入 WASAPI 输出

【语音结束流程 (Hold to Talk - Stop)】
1. 用户松开语音键
2. 【禁止立即停用输入法！】先向下发 0x0D (MIC_CLOSE, SessionID)
3. 持续接收 BLE 传输中的残余音频包，直到收到 0x00 (AUDIO_STOP) 或 250ms 尾包等待上限
4. 最后一批 PCM 数据送入 WASAPI 缓冲区
5. 异步等待虚拟音频队列排空 (Drain，上限 450ms + 45ms 收尾)
6. 【此时才向系统注入输入法结束录音快捷键】
```

---

## 三、`SendInput` 64 位结构对齐与 UIPI 权限边界

在 64 位 Windows 操作系统下，Win32 `INPUT` 结构体的大小与内存布局受 C++ `union` 最大成员制约。

### 1. 结构体大小对齐（x64 下严格为 40 字节）
在 64 位平台下，`MOUSEINPUT` 由于包含 64 位指针 `ULONG_PTR dwExtraInfo`，尺寸为 28 字节，向上 8 字节对齐后占据 32 字节。加上 `DWORD type`（4 字节 + 4 字节填充），整个 `INPUT` 结构体在 x64 下严格为 **40 字节**（32 位下为 28 字节）。
* 若 union 仅定义 16 字节的 `KEYBDINPUT`，会导致计算出的结构体尺寸错误，直接导致 `SendInput` 调用失败并报 `ERROR_INVALID_PARAMETER (87)`。

### 2. 正确完整的 C# P/Invoke 声明
```csharp
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential)]
public struct INPUT
{
    public uint type;
    public InputUnion u;
}

[StructLayout(LayoutKind.Explicit)]
public struct InputUnion
{
    [FieldOffset(0)] public MOUSEINPUT mi;
    [FieldOffset(0)] public KEYBDINPUT ki;
    [FieldOffset(0)] public HARDWAREINPUT hi;
}

[StructLayout(LayoutKind.Sequential)]
public struct KEYBDINPUT
{
    public ushort wVk;
    public ushort wScan;
    public uint dwFlags;
    public uint time;
    public UIntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct MOUSEINPUT
{
    public int dx;
    public int dy;
    public uint mouseData;
    public uint dwFlags;
    public uint time;
    public UIntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct HARDWAREINPUT
{
    public uint uMsg;
    public ushort wParamL;
    public ushort wParamH;
}

public static class NativeInputSender
{
    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    public static bool SendModifiedKey(ushort modifierVk, ushort keyVk)
    {
        var inputs = new INPUT[4];
        inputs[0] = CreateKey(modifierVk, false);
        inputs[1] = CreateKey(keyVk, false);
        inputs[2] = CreateKey(keyVk, true);
        inputs[3] = CreateKey(modifierVk, true);

        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent == inputs.Length;
    }

    private static INPUT CreateKey(ushort vk, bool isKeyUp) => new INPUT
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = isKeyUp ? KEYEVENTF_KEYUP : 0
            }
        }
    };
}
```

### 3. UIPI (User Interface Privilege Isolation) 权限约束
* **系统限制**：根据 Windows 安全架构，低完整性级别（普通权限）的进程向高完整性级别（以“管理员身份运行”）的窗口发送按键注入时，将被系统 UIPI 静默丢弃，`SendInput` 会返回 0 且失败；
* **应用设计说明**：
  * 本应用在普通权限下运行时，无法向以管理员身份运行的命令提示符、任务管理器或特权游戏注入快捷键；
  * 向导中应明确告知用户此项系统限制，或在需要时支持以提升权限重启。

---

## 四、按键直通（Direct Passthrough）

在「按键映射」中，所有可自定义映射的按键均可在 `SingleClick` 上设置为**「按键直通」（`DirectPassthrough`）**。启用后，驱动宿主（`WUDFHost.exe`）不再清零该按键的 HID 报告，而是将其**原样透传给 Windows 原生处理**，不再经过软件 `SendInput` 模拟。

### 1. 行为特性与手势约束
* **原生零延迟与原生连发**：按下、按住连发与松开完全由 Windows 原生 HID/键盘管线处理，不经过双击/长按判定窗口，适用于视频倍速播放、快进快退及原生方向键导航。
* **次级手势暂停与保留**：当某按键的 `SingleClick`（在当前全局或应用专属作用域中）设为「按键直通」时，同一按键的 `DoubleClick` 与 `LongPress` 手势会被暂时停用并锁定，但原有配置会保留在配置中；将该按键的 `SingleClick` 重新切换回自定义映射后，原 `DoubleClick` 与 `LongPress` 配置会自动恢复生效。
* **清空语义**：在映射编辑器中，对 `SingleClick` 点击「恢复直通」会将该按键交还 Windows 原生处理（`DirectPassthrough`）；对 `DoubleClick` 或 `LongPress` 点击「清除设置」则仅清除当前手势的自定义动作，不影响其他手势。

### 2. 各型号默认直通键与可重映射性
* **小米 RC001 / RC003**：方向键、OK 与菜单键默认设为「按键直通」，均可在映射页面按需重映射。
* **G10S Pro BT**：方向键、OK、翻页与删除键默认设为「按键直通」，可按需重映射；电源键由 Windows 内核系统控制报告直接处理（睡眠/关机），无法拦截或重映射。
* **T1 飞鼠遥控器**：背面键盘、OK 与方向键由系统原生输入处理；正面 7 颗功能键（电源、返回、主页、菜单、音量加、音量减、静音）均可自定义映射，其中菜单键默认按键直通并可按需重映射。
* **Google Chromecast G9N9N / GY3LE**：全部可映射按键均可在自定义映射与「按键直通」之间自由切换。
