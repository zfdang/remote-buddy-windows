# 按键监听与快捷键注入规范 (Input & Hotkeys)

本文档阐述 Windows 平台下遥控器按键的捕获层级限制、输入法端到端时序保证（首尾音防护）、SendInput 64位结构对齐与 UIPI 权限边界。

---

## 一、按键事件处理层级与系统限制

传统 `WH_KEYBOARD_LL` 的 `KBDLLHOOKSTRUCT` 不包含设备句柄，无法区分遥控器与物理键盘；Raw Input / 直接 HID 虽有来源句柄，但只是只读监听流，不能阻止原生按键送达系统。因此 Remote Buddy 已移除低级键盘钩子与 BthPort ETW，改为在管理员权限下向蓝牙 HID 驱动宿主进程 `WUDFHost.exe` 注入内置 Frida Gadget（`RemoteBuddyHidTap.dll`）。

```text
目标遥控器 HID 报告 → WUDFHost.exe 内 Gadget Hook
   ├─ HOGP 回调 HogpGattAdapter::OnReportValueChanged（主力，按 6B MAC 归属）
   └─ UMDF_COPY_IOCTL 0x80018483（9B 键盘 / 3B Consumer 兜底）
        ↓ 整包就地清零（intercepted=True），原始报告上报 App
App 按型号解码 → 直通五键发配置键码 KeyDown/KeyUp，其余执行映射 → SendInput
```

* **Hook 一律清零**：目标遥控器的所有 HID 报告在驱动宿主内清零，不向系统发送任何按键；系统原生 HID 不再产生按键，物理 PC 键盘完全不受影响。
* **单 Gadget 同宿主多设备复用**：按 `HostPid` 分组，一个 `WUDFHost.exe` 只需注入一次，通过 `source_key` / 正序及反序 MAC 分发；本地回环令牌认证 + `<= 5000 ms` 租约保活，退出或过期即恢复系统原生输入。
* **Hook 生效时忽略 Raw Input / 直接 HID**（`native HID disabled (hook-only)`），避免双重触发；未以管理员权限运行或注入失败时界面显示「Frida 注入」不可用状态，退回到未接管模式。
* 返回键、音量键、静音键及导航键均按当前前台应用的有效映射处理；应用专属覆盖按差量保存，只作用于匹配的前台应用。

详细设计、内置 `hidovergatt.dll` SHA-256 布局表与安全边界参见 [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md) 与 [Windows 按键拦截方案](windows-keyboard-interception-options.md)。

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

## 四、按键直通（Direct Passthrough，仅五键）

直通与 macOS 版实现一致：**Hook 不向系统发送任何按键，由 App 发出指定的键状态**。

* **仅开放 `Up / Down / Left / Right / Ok` 五键**可在动作选择器中设为「按键直通」（`DirectPassthrough`），其余按键不允许设为直通，映射页也没有「恢复直通」按钮。
* **发送键码可配置**：直通键可指定发送给系统的虚拟键码，例如 Ok 默认发送 `Space`，方向键发送对应方向键；由 App 发出 `KeyDown` / `KeyUp`（500 ms 初始延迟 + 83 ms 连发），松开、设备断开或应用退出时释放，不执行映射动作。
* **清空语义**：「清除设置」仅对 `DoubleClick` / `LongPress` 开放，用于将该手势恢复为「未设置」，不影响其他手势。
* **配置版本 v2**：升级时丢弃旧 `Mappings` / `ApplicationButtonProfiles` / `PreferredButtonChannels` 并重建默认配置，不兼容旧版按键映射。
* 因为 Hook 一律清零、输出统一由 App 控制，常用语面板不再受原生按键占用限制，所有型号均启用圆形方向键 + OK 及型号额外按键。
