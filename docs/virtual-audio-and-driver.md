# 虚拟音频与驱动集成方案 (Virtual Audio & Driver)

本文档阐述 Windows 平台下虚拟音频驱动的合规决策、VB-CABLE 的集成模式、安装状态流转以及基于 WASAPI 的低延迟推流实现。

---

## 一、Windows 驱动约束与分发许可决策

### 1. Windows 内核驱动强制签名 (DSE)
在 64 位 Windows 10/11 操作系统中，系统音频端点必须由底层驱动（基于 WDM / SysVAD 规范的 `.sys` 文件）创建。
* **微软 DSE 机制**：Windows 内核强制要求音频驱动必须具有微软官方硬件认证（WHQL 签名）；
* **自签名完全无效**：未经微软签名的内核驱动直接报错 Code 52 拒绝加载；开启“测试模式（Test Mode）”会产生桌面水印并破坏反作弊游戏环境，无法面向普通用户。

### 2. 在应用里安装 VB-CABLE

首次设置向导和「权限与驱动」检测到缺少 VB-CABLE 时，会显示「安装 VB-CABLE」。Buddy 优先从 Remote Buddy 网站下载固定的 Pack 46，下载失败或校验失败时回退到 VB-Audio 官网。两处下载使用相同的 SHA-256。用户确认管理员授权后，在官方安装程序中选择「Install Driver」。Buddy 会在安装程序退出后重新检测设备。

VB-CABLE 由 VB-Audio Software 提供，采用 Donationware 模式。 [VB-CABLE 官网与支持入口](https://vb-audio.com/Cable/)

---

## 二、驱动状态检测与生命周期管理

VB-CABLE 的官方参考手册明确指出：**驱动安装或更新后，需要重启系统以完成 Windows 音频服务的端点注册**。不能简单假设“等待 1~2 秒即可直接就绪”。

### 1. 状态流转机设计

```mermaid
stateDiagram-v2
    [*] --> Detecting
    Detecting --> Ready: WASAPI 以 16 kHz / 16-bit / Mono 打开 CABLE Input 成功
    Detecting --> NotInstalled: 系统中不存在 CABLE Input 端点
    Detecting --> Disabled: 端点存在但被禁用
    Detecting --> RebootRequired: 端点未激活（NotPresent / Unplugged）
    Detecting --> InitializationFailed: 端点解析或初始化异常

    NotInstalled --> Installing: 用户确认管理员授权，下载校验 Pack 46 并运行官方安装器
    Installing --> Ready: 安装后重新探测直接就绪
    Installing --> RebootRequired: 已安装但端点尚未激活
    Installing --> NotInstalled: 安装器退出后仍未发现端点

    RebootRequired --> Detecting: 用户重启电脑后重新探测
    Disabled --> Detecting: 启用端点后重新探测

    Ready --> Streaming: 语音会话激活
    Streaming --> Ready: 语音会话结束
```

### 2. 真实可用性验证（非单纯匹配设备名称）
仅仅检查设备管理器或注册表中的名字字符串并不能证明端点真正可用（可能处于“挂起等待重启”状态）。必须通过 **实际调用 WASAPI 初始化接口** 进行验证（以下为简化示意，实际实现按端点 `ContainerId` 配对并缓存探测结果）：

```csharp
using NAudio.CoreAudioApi;
using NAudio.Wave;

public enum DriverReadinessStatus
{
    Ready,
    NotInstalled,
    Disabled,
    RebootRequired,
    InitializationFailed
}

public static class VirtualAudioAuditor
{
    public static DriverReadinessStatus AuditCableInputDevice()
    {
        using var enumerator = new MMDeviceEnumerator();
        var renderDevices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        
        var cableInput = renderDevices.FirstOrDefault(d => 
            d.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));

        if (cableInput == null)
        {
            // 进一步检查非 Active 端点，区分已禁用、待重启与未安装
            var allDevices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.All)
                .Where(d => d.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (allDevices.Any(d => d.State == DeviceState.Disabled))
                return DriverReadinessStatus.Disabled;
            if (allDevices.Any(d => d.State is DeviceState.NotPresent or DeviceState.Unplugged))
                return DriverReadinessStatus.RebootRequired;
            return DriverReadinessStatus.NotInstalled;
        }

        // 核心：尝试以 16kHz 16-bit 单声道真实打开音频客户端，确保音频栈真正就绪
        try
        {
            var waveFormat = new WaveFormat(16000, 16, 1);
            using var testOut = new WasapiOut(cableInput, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
            var dummyProvider = new BufferedWaveProvider(waveFormat);
            testOut.Init(dummyProvider);
            return DriverReadinessStatus.Ready;
        }
        catch (Exception)
        {
            // 端点存在但 WASAPI 初始化失败时标记为初始化异常
            return DriverReadinessStatus.InitializationFailed;
        }
    }
}
```

---

## 三、WASAPI 低延迟推流引擎实现

当遥控器麦克风激活时，解码出的 PCM 数据流必须连续、平滑、低延迟地泵入虚拟声卡。

### 1. 音频格式规格
* **采样率**：`16,000 Hz` (16kHz)
* **声道数**：`1` (Mono 单声道)
* **采样位深**：`16-bit Signed Integer (short)`
* **波形格式**：标准 PCM (`WaveFormat(16000, 16, 1)`)

### 2. 环形缓冲队列 (Jitter Buffer) 与首尾音防护
* **Pre-roll 预加载（首音保护）**：会话刚建立时，缓冲前 50ms（1600 字节 @ 16kHz 16-bit Mono）的静音缓冲垫后再释放读出，防止输入法冷启动与初始 BLE 间隔抖动导致欠载；
* **Drain 尾音排空（尾音保护）**：按键释放后，先等待 `AUDIO_STOP`（上限 250ms）并排空残留通道与 WASAPI 缓冲区（排空上限 450ms + 45ms 收尾），最后才向输入法发送停止信号。

### 3. C# NAudio WASAPI 推流核心逻辑
```csharp
using NAudio.Wave;
using NAudio.CoreAudioApi;

public sealed class VirtualAudioStreamer : IDisposable
{
    private WasapiOut? _wasapiOut;
    private BufferedWaveProvider? _waveProvider;
    private readonly WaveFormat _format = new WaveFormat(16000, 16, 1);

    public void Initialize(MMDevice cableInputDevice)
    {
        _wasapiOut = new WasapiOut(cableInputDevice, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
        
        _waveProvider = new BufferedWaveProvider(_format)
        {
            BufferDuration = TimeSpan.FromMilliseconds(500),
            DiscardOnBufferOverflow = true
        };

        _wasapiOut.Init(_waveProvider);
        _wasapiOut.Play();
    }

    public void WritePcmData(ReadOnlySpan<short> samples)
    {
        if (_waveProvider == null) return;
        
        // 转换 short span 为字节写入
        byte[] bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples.ToArray(), 0, bytes, 0, bytes.Length);
        _waveProvider.AddSamples(bytes, 0, bytes.Length);
    }

    public void DrainAndStop()
    {
        // 等待缓冲区残余数据播放完毕 (约 30~50ms)
        Thread.Sleep(50);
        _wasapiOut?.Stop();
    }

    public void Dispose()
    {
        _wasapiOut?.Stop();
        _wasapiOut?.Dispose();
        _wasapiOut = null;
    }
}
```
