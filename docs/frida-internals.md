# Frida 工作原理与本项目实践

> **定位**：本文解释 Frida 本身的工作机制（Gadget 加载、Gum 引擎、Interceptor 函数 Hook、JS/Native 互操作），并逐项对应到 Remote Buddy Windows 的实现。
> 具体拦截策略、managed / non-managed 语义与协议字段见 [Frida Gadget 驱动宿主 HID 拦截设计](frida-gadget-hid-tap-design.md)；Windows 输入分层对比见 [Windows 蓝牙遥控器信号处理分层架构总结](windows-ble-input-layers.md)。

---

## 1. Frida 是什么

Frida 是一个**动态插桩（dynamic instrumentation）框架**：它能在目标进程运行时，把一段 JavaScript 注入进去，让这段脚本读写目标进程内存、调用原生函数、Hook 任意函数入口，并可把数据实时传回外部控制端。

它的关键特征是**不需要修改目标程序的可执行文件或 DLL 镜像，也不需要重新编译**：所有改动都发生在进程内存里，进程退出即全部消失。这正是 Remote Buddy 选择在 `WUDFHost.exe` 内拦截蓝牙 HID 报告的原因——既不改 Windows 系统驱动文件，也不用安装内核驱动。

---

## 2. 核心组件

| 组件 | 职责 | 在本项目中的对应物 |
| :--- | :--- | :--- |
| `frida-core` | 控制端库，负责进程发现、注入、会话管理、消息通道 | 本项目没有在 App 里链接 `frida-core`，而是用原生 Win32 API 自行注入 Gadget |
| `frida-agent` | 经典注入模式下被注入目标进程的运行时 DLL | 未使用 |
| `frida-gadget` | **自启动**的动态库形态运行时，被加载后自己初始化并读取同目录配置 | `RemoteBuddyHidTap.dll`（Frida Gadget 17.15.3 Windows x64，固定 SHA-256） |
| **Gum** | Frida 的底层原生运行时引擎，提供 CPU 架构抽象、代码补丁、内存扫描与调用栈等能力 | 随 Gadget 一并运行在 `WUDFHost.exe` 内 |
| `GumInterceptor` | Gum 的函数 Hook 引擎，实现 `Interceptor.attach` / `Interceptor.replace` | Hook `OnReportValueChanged`、`DeviceIoControl`、`NtDeviceIoControlFile` |
| `GumStalker` | 基于代码跟踪的指令级插桩引擎（用于细粒度跟踪，本项目未启用） | — |
| JS Runtime | 内嵌 JavaScript 引擎，通过 Frida 绑定暴露 `Interceptor` / `Memory` / `Module` / `Socket` 等 API | `runtime = "qjs"`（QuickJS），执行 `remote_buddy_hid_tap.js` |

---

## 3. 注入模式：Injected vs Gadget

Frida 有两种常见部署方式：

1. **Injected（主动注入）**：控制端用 `frida-core` 打开目标进程（`OpenProcess`），把 `frida-agent` 注入进去，再建立 Frida 会话并加载脚本。适合调试自己的进程或临时分析。
2. **Gadget（自加载）**：把 `frida-gadget.dll`（可任意重命名）放入目标进程会加载的位置，由外部机制触发一次 `LoadLibraryW`，之后 Gadget 自己读取旁边的 JSON 配置并启动脚本。适合随产品分发、由自家程序控制注入时机。

本项目采用**第二种 + 自家注入器**的混合方式：

- 注入动作由 `WudfHostInjector` 用纯 Win32 API 完成，不依赖 `frida-core`；
- 运行时控制走 Frida Gadget 的 `script` 交互模式，但 App 与脚本之间使用**自定义 loopback TCP JSON 行协议**，而不是 Frida 的 RPC 会话协议（见第 5 节）。

---

## 4. 先厘清两件事：「注入进程」与「Hook 函数」

这是理解本项目架构最关键的一点（见下图）：

```mermaid
flowchart LR
    APP["Remote Buddy App"]

    subgraph HOST["WUDFHost.exe 进程地址空间"]
        direction LR
        subgraph DRIVER["hidovergatt.dll（Windows 加载的 UMDF 驱动）"]
            TARGET["OnReportValueChanged<br/>函数入口被 Hook"]
        end
        subgraph GADGET["RemoteBuddyHidTap.dll（Frida Gadget）"]
            HOOK["Interceptor.attach<br/>HOGP + IOCTL 双路径"]
        end
        HOOK -->|Hook| TARGET
    end

    NOTE["磁盘上的系统 DLL 不被修改；宿主退出即失效"]

    APP -->|注入整个进程| HOST
    HOST -.- NOTE

    classDef driver fill:#dbeafe,stroke:#2563eb,color:#1e3a8a;
    classDef gadget fill:#ffedd5,stroke:#ea580c,color:#7c2d12;
    classDef note fill:#f3f4f6,stroke:#9ca3af,color:#374151;
    class TARGET driver;
    class HOOK gadget;
    class NOTE note;
```

- **注入的最小单位是进程，不是 DLL。** DLL 只是被映射进某个进程地址空间的模块镜像，它没有独立的地址空间、线程或句柄表，因此无法「把 DLL 注入到另一个 DLL」。Windows 上把模块加载进目标进程的标准做法是：在目标进程中分配内存、写入 DLL 路径、创建一个以 `LoadLibraryW` 为入口的远程线程。
- **Hook 的目标才是函数（进而落到某个 DLL 模块）。** 一旦 `RemoteBuddyHidTap.dll` 被加载进 `WUDFHost.exe`，它就与 Windows 已经加载的 `microsoft.bluetooth.profiles.hidovergatt.dll` 处在**同一个进程地址空间**中，Frida 才能直接定位并改写后者的函数入口。

对应的实际调用链（`WudfHostInjector.InjectLibrary`）：

```text
OpenProcess(PROCESS_CREATE_THREAD | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | ...)
  → VirtualAllocEx(remotePathBuffer)
  → WriteProcessMemory(remotePathBuffer, "<runtimeDir>\RemoteBuddyHidTap.dll\0")
  → CreateRemoteThread(hProcess, LoadLibraryW, remotePathBuffer)
  → WaitForSingleObject + GetExitCodeThread / 模块快照确认加载成功
```

注入前还会做三道校验：进程镜像必须是 `%SystemRoot%\System32\WUDFHost.exe`、App 处于管理员且已启用 `SeDebugPrivilege`、Gadget DLL 的 SHA-256 与内置固定值一致。

---

## 5. Gadget 启动与通信全流程

Windows 加载 `RemoteBuddyHidTap.dll` 时（由 `DllMain` 触发初始化），Gadget 会在**与 DLL 同目录**查找同名配置文件 `RemoteBuddyHidTap.config`。本项目实际写入的配置形状由 `WudfGadgetScript.BuildConfigJson` 生成：

```json
{
  "interaction": {
    "type": "script",
    "path": "remote_buddy_hid_tap.js",
    "parameters": {
      "host": "127.0.0.1",
      "port": 0,
      "token": "<随机会话令牌>",
      "reload_nonce": 0
    },
    "on_change": "reload"
  },
  "runtime": "qjs",
  "teardown": "minimal"
}
```

要点：

- `interaction.type = "script"`：Gadget 直接加载同目录的 `remote_buddy_hid_tap.js` 执行，不开启 Frida 自身的 listen/connect 控制服务；
- `parameters`：把回连地址、端口、会话令牌与重载随机数作为参数传给脚本；
- `on_change = "reload"`：Gadget 监视脚本/配置变化，App 只要原子替换（写临时文件 + `File.Move`）同目录下的脚本文件，Gadget 就会自动卸载旧脚本并加载新脚本，无需重新注入进程；
- `runtime = "qjs"`：使用 QuickJS 引擎，体积小、启动快；
- `teardown = "minimal"`：退出时做最小化清理，避免在 UMDF 宿主卸载阶段触发额外死锁。

完整时序：

```mermaid
sequenceDiagram
    participant App as Remote Buddy App
    participant Reg as 注册表 PnP / WUDFDiagnosticInfo
    participant Host as WUDFHost.exe
    participant Gadget as RemoteBuddyHidTap.dll (Gadget)
    participant JS as remote_buddy_hid_tap.js (QuickJS)

    App->>Reg: 按 ContainerID + MAC 查找 HID 节点，读 HostPid
    App->>App: 在 <AppDir>/HidRuntime/.../pid-<HostPid>/ 暂存 DLL、config、js
    App->>Host: CreateRemoteThread(LoadLibraryW, dllPath)
    Host->>Gadget: 映射到进程地址空间并初始化
    Gadget->>Gadget: 读同目录 RemoteBuddyHidTap.config
    Gadget->>JS: interaction.type=script，加载脚本并注入 parameters
    JS->>App: Socket.connect(127.0.0.1, listenPort) 并发送 token
    App-->>JS: 校验 token，认证通过
    JS->>JS: Interceptor.attach(HOGP / DeviceIoControl / NtDeviceIoControlFile)
    App->>JS: intercept_control / enable（targets[] + 租期）
    JS-->>App: hogp_report / keyboard_report / consumer_report / heartbeat
```

脚本与 App 之间的通信不是 Frida 的 RPC：脚本使用 Frida `Socket.connect` 建立一条 loopback TCP 连接，按行收发 JSON 消息（认证、`intercept_control`、`ack`、`hogp_report`、`heartbeat` 等）。这样即使在 Gadget 的 `script` 模式下，也能把宿主内的原始 HID 报告实时送到 App。

租约机制（`MaxInterceptLeaseMs = 5000`）是fail-open 的关键：App 必须周期性续期；一旦 App 崩溃、断开或租约过期，脚本自动清空拦截目标并让系统原生输入恢复，避免「按键全部失灵」。

---

## 6. GumInterceptor 如何在原生层挂钩函数

`Interceptor.attach(address, { onEnter, onLeave })` 背后是典型的**入口重定向 + 跳板（trampoline）**技术。以 x64 为例：

```text
改写前：
  target+0: 原始指令 A (例如 mov rax, [rcx+8])   ← 执行流直接进原函数
  target+n: 原始指令 B
  ...

改写后：
  target+0: jmp <gum_closure>                    ← 14 字节绝对跳转（FF 25 00000000 + 8 字节地址）
  target+14: 原始指令 B ...
                    │
                    ├─> gum_closure:
                    │     保存现场（寄存器上下文）
                    │     执行 JS onEnter(args, context)   ← 可读写参数 / this
                    │     跳到 trampoline
                    └─> trampoline:
                          原始指令 A（已修正 RIP 相对寻址）
                          jmp target+14                   ← 继续原函数其余部分
```

几个必须处理的细节：

1. **指令边界**：不能直接按固定字节数覆盖，必须用反汇编器解析入口指令，保证不把一条指令「腰斩」。
2. **RIP 相对寻址修正**：原指令如果被搬到 trampoline，其相对地址需要按新位置重算，否则会跳错地方。
3. **返回拦截**：`onLeave` 通过临时接管返回地址实现，能读取甚至改写 `retval`。
4. **线程安全**：补丁必须以线程安全的方式原子应用，避免另一条线程恰好正在执行被覆盖的入口指令；Gum 内部对代码补丁加锁并协调受影响的线程。
5. **参数访问**：`args[0]`、`args[1]`、`args[2]` 对应 Windows x64 调用约定的 `RCX`、`RDX`、`R8`；脚本可直接对参数指向的内存做 `Memory.readByteArray` / `Memory.writeByteArray`，这就是「就地清零 HID 报告」能成立的基础。
6. **其他常用 API**：
   - `Module.findExportByName` / `Process.findModuleByName`：结合 ASLR 动态解析模块基址与导出函数；
   - `NativeFunction`：从 JS 直接调用原生函数；
   - `Memory.read*` / `Memory.write*`：读写目标进程内存（本项目用它读 WinRT `IBuffer` 的虚表与长度、写回清零后的报告内容）。

---

## 7. 本项目具体挂了哪些 Hook

### 7.1 主力路径：HOGP 回调

Hook 目标是 `%SystemRoot%\System32\drivers\umdf\microsoft.bluetooth.profiles.hidovergatt.dll` 内的 `HogpGattAdapter::OnReportValueChanged`。

由于该函数不是导出符号，且不同 Windows 10/11 构建的偏移不同，项目内置了 `HidOverGattLayouts.cs`：**104 个**系统文件 SHA-256 → `(OnReportValueChanged RVA, adapter 的 MAC 字段偏移)` 映射表。加载时：

1. 由 C# 端 `HidOverGattLayouts.TryResolveFromFile` 读取系统磁盘上的 `microsoft.bluetooth.profiles.hidovergatt.dll`，计算 SHA-256 并在内置表中精确查表；
2. 命中后，App 在 loopback 控制消息 `intercept_control / enable` 中把 `(rva, address_offset)` 作为 `hogp_layout` 下发给脚本；
3. 脚本通过 `Process.findModuleByName("microsoft.bluetooth.profiles.hidovergatt.dll")` 获取模块基址，仅在命中布局时用 `mod.base.add(rva)` 计算绝对地址并 `Interceptor.attach`；
4. 在回调入口读取 `adapter + AddressOffset` 的 6 字节蓝牙 MAC，与目标列表 `targets[]` 比对；
5. 通过 `args[2]` 的 WinRT `IBuffer` 虚表拿到原始报告字节；
6. 按 managed / non-managed 策略决定**就地清零并上报原始报告给 App**，或原样放行并仅累加 `non_managed_reports` 计数。

**查表而不是猜测偏移**，是这套方案稳定性的核心：Windows Update 后系统 DLL 变化，SHA-256 随之变化，宁可不装 HOGP Hook 并退到兜底路径，也绝不能把 Hook 装到错误地址上导致宿主崩溃。

### 7.2 兜底路径：UMDF IOCTL

同时 Hook `kernel32!DeviceIoControl` 与 `ntdll!NtDeviceIoControlFile`，关注 `UMDF_COPY_IOCTL = 0x80018483`，处理 9 字节键盘报告、3 字节 Consumer 报告与 1–64 字节通用报告。当 HOGP 路径尚未生效或偏移表未命中时，这条路径作为兜底。

两条路径都遵循同一规则：**Hook 从不替系统发送任何按键**；managed 报告被清零后只把原始报告发给 App，由 App 决定执行映射还是直通（passthrough），输出统一由 App 负责。

---

## 8. 实践中的限制与踩过的坑

| 现象 | 原因 | 应对 |
| :--- | :--- | :--- |
| 一个 `WUDFHost.exe` 只能加载一份 Gadget | Windows 加载器按模块名去重 | 按 `HostPid` 复用同一个接收器，用 `targets[]` 热更新多设备目标 |
| 原地 `detach()` 再 `attach()` 会导致 HOGP 回调永久停止 | UMDF 驱动宿主内 Interceptor 卸载/重挂存在状态残留 | 保持 Hook 在位，清空目标即可；需要重建时通过 `on_change=reload` 让 Gadget 重新加载脚本 |
| 宿主重启 / 设备重枚举后拦截失效 | Gadget 只存在于进程内存 | 监听 `no_matching_host`，用 `pnputil /restart-device` 重启 HID 节点，等 `HostPid` 重新出现后再注入 |
| 注册表里没有 Gadget 配置项 | WUDFHost 只读注册表加载 Windows 自己的 UMDF 驱动并写 `HostPid` | 注册表仅用于**定位宿主 PID**；Gadget 由 App 主动注入，config / js 从 App 目录的 `HidRuntime` 同目录加载 |
| 系统 DLL 文件 Hash 不在内置表中 | Windows Update 更新了 `hidovergatt.dll` | 不盲目 Hook；上报未知 DLL 以补充偏移表（见第 9 节），期间退到兜底路径 |

此外，Frida 注入依赖管理员权限 + `SeDebugPrivilege`，并与进程架构（x64 对 x64）绑定；在启用 PPL/CIG、VBS/HVCI 或第三方反作弊的环境里可能被系统策略拦截。「权限与驱动」页把 Frida 注入作为核心权限状态显示，注入异常时不再显示绿色。

---

## 9. 未识别的新版 `hidovergatt.dll` 如何上报

当 `HidOverGattLayouts` 的 SHA-256 表未命中当前系统的 `microsoft.bluetooth.profiles.hidovergatt.dll` 时，HOGP 主力路径无法启用。为了让新 Windows 构建尽快获得支持，App 在「权限与驱动」页提供**上报未知 DLL**入口：

1. 显示当前系统 DLL 的完整路径、SHA-256、文件版本与构建号；
2. 应用**不会自动上传文件**：点击按钮后由用户在本地选择该 DLL，应用校验其 SHA-256 与当前系统模块一致后，在本地 `%APPDATA%\RemoteBuddy\hogp-dll-uploads\<sha12>\` 准备核验副本，并打开预填哈希、版本与构建号的 GitHub Issue 页面，由用户自行决定是否拖入附件；
3. 开发者据此分析 `HogpGattAdapter::OnReportValueChanged` 的新 RVA 与 MAC 偏移，加入 `HidOverGattLayouts.cs` 并发布新版本。

> 注意：系统 DLL 属于 Microsoft 受版权保护的二进制文件，用户提交时应仅按 issue 模板提供必要的哈希、版本与偏移分析所需信息，并遵守相关许可与隐私要求；操作前界面会给出明确提示。

---

## 10. 诊断与验证

- 心跳消息 `heartbeat`（每 5 秒）包含 `hogp_hook_state`、`hogp_diag`（`calls / mac_matches / mac_mismatches / buffer_failures / reports_emitted / non_managed_reports`）、`copy_health` 与 `target_count`，可用于区分「Hook 未装」「MAC 未命中」「报告已清零」；
- 脚本构建标识 `ScriptBuildId = rb-wudf-tap-7`、协议版本 `InterceptProtocolVersion = 2`，升级脚本时用于确认宿主内运行的是新版本；
- 运行时目录 `<AppContext.BaseDirectory>/HidRuntime/<GadgetVersion>-x64-<DllHash12>/pid-<HostPid>/` 存放每个宿主独立的 DLL、config 与 js；
- 本地日志在 `%APPDATA%\RemoteBuddy\logs\app.log`，「复制诊断信息」会附带近期日志，但排除音频、转写、键入正文与剪贴板内容。

---

## 11. 参考资料

- Frida 官方文档：<https://frida.re/docs/>
- Frida Gadget 配置与交互模式：<https://frida.re/docs/gadget/>
- Frida JavaScript API（`Interceptor`、`Memory`、`Module`、`Socket`）：<https://frida.re/docs/javascript-api/>
- Gum 运行时与 Interceptor 设计：<https://frida.re/docs/gum/>
