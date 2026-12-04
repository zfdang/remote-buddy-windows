// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.Platform.Windows.Audio;

public enum DriverReadinessStatus
{
    Ready,
    NotInstalled,
    Disabled,
    RebootRequired,
    InitializationFailed
}

public enum CableOutputReadiness
{
    Unknown,
    Active,
    Disabled,
    Missing
}

public static class VirtualAudioAuditor
{
    private static DriverReadinessStatus _cachedStatus = DriverReadinessStatus.NotInstalled;
    private static CableOutputReadiness _cableOutputStatus = CableOutputReadiness.Unknown;
    private static DateTime _lastAuditTime = DateTime.MinValue;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);
    private static readonly object _auditLock = new();
    private static readonly PropertyKey ContainerIdKey = new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);

    // Resolved render/recording pair, kept so a normal voice session does not have to
    // enumerate (and activate) every audio endpoint on the machine again.
    private static readonly object _pairLock = new();
    private static (string InputId, string OutputId)? _cachedPair;

    internal readonly record struct CableEndpoint(
        string Id, string AdapterName, Guid? ContainerId, DeviceState State, string FriendlyName = "");
    private static MMDeviceEnumerator? _notificationEnumerator;
    private static EndpointNotificationClient? _notificationClient;

    public static DriverReadinessStatus? StatusOverride { get; set; }
    public static CableOutputReadiness? CableOutputOverride { get; set; }
    public static bool IsCableOutputActive => GetCableOutputStatus() == CableOutputReadiness.Active;
    public static bool IsCableOutputDisabled => GetCableOutputStatus() == CableOutputReadiness.Disabled;
    public static bool IsCableOutputMissing => GetCableOutputStatus() == CableOutputReadiness.Missing;

    public static CableOutputReadiness GetCableOutputStatus()
    {
        lock (_auditLock)
        {
            if (CableOutputOverride.HasValue)
            {
                return CableOutputOverride.Value;
            }
            if (StatusOverride.HasValue)
            {
                return StatusOverride.Value == DriverReadinessStatus.Ready
                    ? CableOutputReadiness.Active
                    : CableOutputReadiness.Unknown;
            }
            return _cableOutputStatus;
        }
    }

    private sealed class EndpointNotificationClient : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => ResetDeviceCache();
        public void OnDeviceAdded(string pwstrDeviceId) => ResetDeviceCache();
        public void OnDeviceRemoved(string deviceId) => ResetDeviceCache();
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            if (key.Equals(ContainerIdKey) || key.Equals(PropertyKeys.PKEY_DeviceInterface_FriendlyName) ||
                key.Equals(PropertyKeys.PKEY_Device_FriendlyName))
                ResetDeviceCache();
        }
    }

    private static void EnsureEndpointNotificationRegistered()
    {
        if (_notificationEnumerator != null) return;
        try
        {
            var enumerator = new MMDeviceEnumerator();
            var client = new EndpointNotificationClient();
            if (enumerator.RegisterEndpointNotificationCallback(client) == 0)
            {
                _notificationEnumerator = enumerator;
                _notificationClient = client;
            }
            else
            {
                enumerator.Dispose();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Endpoint notification callback registration skipped: {ex.Message}", "VirtualAudioAuditor");
        }
    }

    public static void Shutdown()
    {
        lock (_auditLock)
        {
            if (_notificationEnumerator != null)
            {
                try
                {
                    if (_notificationClient != null)
                    {
                        _notificationEnumerator.UnregisterEndpointNotificationCallback(_notificationClient);
                    }
                }
                catch { }
                try { _notificationEnumerator.Dispose(); } catch { }
                _notificationEnumerator = null;
                _notificationClient = null;
            }
            _cableOutputStatus = CableOutputReadiness.Unknown;
            _lastAuditTime = DateTime.MinValue;
            ClearCachedPairLocked();
        }
    }

    public static void ResetDeviceCache()
    {
        lock (_auditLock)
        {
            _cableOutputStatus = CableOutputReadiness.Unknown;
            _lastAuditTime = DateTime.MinValue;
            ClearCachedPairLocked();
        }
    }

    private static void ClearCachedPairLocked()
    {
        lock (_pairLock) _cachedPair = null;
    }

    private static void StoreCachedPair(string inputId, string outputId)
    {
        lock (_pairLock) _cachedPair = (inputId, outputId);
    }

    /// <summary>
    /// Reopens the last resolved pair and verifies both ends are still active. Activating a
    /// single endpoint costs ~0.3 s on some machines, while re-opening a known endpoint by id
    /// costs about a millisecond, so this is the only path a normal voice session should take.
    /// </summary>
    private static bool TryOpenCachedPair(MMDeviceEnumerator enumerator, out MMDevice? input, out MMDevice? output)
    {
        input = null;
        output = null;

        (string InputId, string OutputId)? ids;
        lock (_pairLock) ids = _cachedPair;
        if (ids is not { } cached) return false;

        try
        {
            input = enumerator.GetDevice(cached.InputId);
            output = enumerator.GetDevice(cached.OutputId);
            if (input.State == DeviceState.Active && output.State == DeviceState.Active) return true;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Cached VB-CABLE endpoint pair could not be reopened: {ex.Message}", "VirtualAudioAuditor");
        }

        input?.Dispose();
        output?.Dispose();
        input = null;
        output = null;
        lock (_pairLock)
        {
            if (_cachedPair == ids) _cachedPair = null;
        }
        return false;
    }

    public static DriverReadinessStatus AuditCableInputDevice(bool forceRefresh = false)
    {
        lock (_auditLock)
        {
            EnsureEndpointNotificationRegistered();
            if (StatusOverride.HasValue)
            {
                return StatusOverride.Value;
            }

            if (!forceRefresh && DateTime.UtcNow - _lastAuditTime < CacheTtl)
            {
                return _cachedStatus;
            }

            _cachedStatus = RunAudit();
            _lastAuditTime = DateTime.UtcNow;
            return _cachedStatus;
        }
    }

    public static DriverReadinessStatus GetCachedStatus()
    {
        lock (_auditLock)
        {
            EnsureEndpointNotificationRegistered();
            if (StatusOverride.HasValue)
            {
                return StatusOverride.Value;
            }

            return _lastAuditTime == DateTime.MinValue ? AuditCableInputDevice(forceRefresh: false) : _cachedStatus;
        }
    }

    /// <summary>
    /// Returns the last audit result without touching any audio endpoint, so a UI thread can
    /// render immediately and refresh in the background instead of blocking on enumeration.
    /// </summary>
    public static bool TryGetCachedStatus(out DriverReadinessStatus status, out CableOutputReadiness cableOutput)
    {
        lock (_auditLock)
        {
            if (StatusOverride.HasValue)
            {
                status = StatusOverride.Value;
                cableOutput = GetCableOutputStatus();
                return true;
            }

            status = _cachedStatus;
            cableOutput = _cableOutputStatus;
            return _lastAuditTime != DateTime.MinValue;
        }
    }

    internal static string DescribeMixFormat(WaveFormat? mixFormat) => mixFormat == null
        ? "unknown"
        : $"{mixFormat.SampleRate}Hz {mixFormat.BitsPerSample}-bit {mixFormat.Channels}ch {mixFormat.Encoding}";

    private static DriverReadinessStatus RunAudit()
    {
        WaveFormat? mixFormat = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();

            // The pair is unchanged since the last audit: verifying the stream is enough and
            // avoids re-activating every endpoint (the slow part of this method).
            if (TryOpenCachedPair(enumerator, out MMDevice? cachedInput, out MMDevice? cachedOutput))
            {
                using (cachedOutput)
                {
                    _cableOutputStatus = CableOutputReadiness.Active;
                    return TestCableInput(cachedInput!, ref mixFormat);
                }
            }

            var inputs = ReadCableEndpoints(enumerator, DataFlow.Render, DeviceState.Active);
            var outputs = ReadCableEndpoints(enumerator, DataFlow.Capture, DeviceState.Active);
            var pair = SelectCableEndpoints(inputs, outputs);

            if (pair.Input == null || pair.Output == null)
            {
                // Nothing usable is active. Only now is the wider scan worth its cost, since it
                // is what tells a disabled endpoint apart from a missing driver.
                inputs = ReadCableEndpoints(enumerator, DataFlow.Render, DeviceState.All);
                outputs = ReadCableEndpoints(enumerator, DataFlow.Capture, DeviceState.All);
                pair = SelectCableEndpoints(inputs, outputs);
            }

            _cableOutputStatus = pair.Input == null ? CableOutputReadiness.Unknown : pair.Output?.State switch
            {
                DeviceState.Active => CableOutputReadiness.Active,
                DeviceState.Disabled => CableOutputReadiness.Disabled,
                _ => CableOutputReadiness.Missing
            };

            if (pair.Input is not { } input)
            {
                var renderCandidates = GetCableRenderCandidates(inputs);
                var status = renderCandidates.Any(device => device.State == DeviceState.Disabled)
                    ? DriverReadinessStatus.Disabled
                    : renderCandidates.Any(device => device.State is DeviceState.NotPresent or DeviceState.Unplugged)
                        ? DriverReadinessStatus.RebootRequired
                        : DriverReadinessStatus.NotInstalled;
                AppLogger.Warn($"VB-CABLE audit result: {status} (active render endpoint not found)", "VirtualAudioAuditor");
                return status;
            }

            if (_cableOutputStatus != CableOutputReadiness.Active)
            {
                AppLogger.Warn($"VB-CABLE paired recording endpoint: {_cableOutputStatus}", "VirtualAudioAuditor");
            }
            else if (pair.Output is { } activeOutput)
            {
                StoreCachedPair(input.Id, activeOutput.Id);
            }

            using var cableInput = enumerator.GetDevice(input.Id);
            return TestCableInput(cableInput, ref mixFormat);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"VB-CABLE audit failed (HResult=0x{ex.HResult:X8}, MixFormat={DescribeMixFormat(mixFormat)}): {ex.Message}", "VirtualAudioAuditor");
            return DriverReadinessStatus.InitializationFailed;
        }
    }

    private static DriverReadinessStatus TestCableInput(MMDevice cableInput, ref WaveFormat? mixFormat)
    {
        try { mixFormat = cableInput.AudioClient.MixFormat; } catch { }
        if (mixFormat != null && (mixFormat.SampleRate != 16000 || mixFormat.Channels != 1 || mixFormat.BitsPerSample != 16))
        {
            AppLogger.Debug($"VB-CABLE native MixFormat ({DescribeMixFormat(mixFormat)}) differs from 16kHz 16-bit Mono; relying on WASAPI shared-mode resampler", "VirtualAudioAuditor");
        }

        // Real WASAPI test open
        using var testOut = new WasapiOut(cableInput, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
        IWaveProvider dummyProvider = new BufferedWaveProvider(new WaveFormat(16000, 16, 1));
        testOut.Init(dummyProvider);
        AppLogger.Info($"VB-CABLE audit result: Ready (WASAPI test open succeeded, CableOutput={_cableOutputStatus}, MixFormat: {DescribeMixFormat(mixFormat)})", "VirtualAudioAuditor");
        return DriverReadinessStatus.Ready;
    }

    private static bool IsCableAdapter(string adapterName) =>
        adapterName.Equals("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase);

    private static List<CableEndpoint> ReadCableEndpoints(MMDeviceEnumerator enumerator, DataFlow flow, DeviceState state)
    {
        var result = new List<CableEndpoint>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(flow, state))
        {
            using (device)
            {
                try
                {
                    // FriendlyName comes from the endpoint's own property store; DeviceFriendlyName
                    // is a PnP query that costs ~0.3 s per endpoint on some machines. Filter on the
                    // cheap name first so only real cable candidates pay for the adapter lookup.
                    string friendlyName = device.FriendlyName;
                    if (!friendlyName.Contains("CABLE", StringComparison.OrdinalIgnoreCase)) continue;

                    string adapter = device.DeviceFriendlyName;
                    if (!IsCableAdapter(adapter)) continue;
                    Guid? containerId = null;
                    try
                    {
                        var properties = device.Properties;
                        if (properties.Contains(ContainerIdKey) &&
                            Guid.TryParse(properties[ContainerIdKey].Value?.ToString(), out Guid id) && id != Guid.Empty)
                            containerId = id;
                    }
                    catch (Exception ex) when (ex is COMException or NotSupportedException or NotImplementedException)
                    {
                        AppLogger.Debug($"Audio endpoint does not provide a container ID: {ex.Message}", "VirtualAudioAuditor");
                    }
                    result.Add(new(device.ID, adapter, containerId, device.State, friendlyName));
                }
                catch (COMException) { }
            }
        }
        return result;
    }

    private static bool HasEndpointName(CableEndpoint endpoint, string name) =>
        endpoint.FriendlyName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
        endpoint.FriendlyName.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase);

    private static CableEndpoint[] GetCableRenderCandidates(IReadOnlyList<CableEndpoint> renders)
    {
        // Pack 46 exposes a second render on the same adapter. Prefer a known
        // CABLE Input within its container, even if the auxiliary was renamed.
        // With no known primary, keep renamed candidates subject to the usual uniqueness checks.
        return renders
            .Where(endpoint => IsCableAdapter(endpoint.AdapterName) && !HasEndpointName(endpoint, "CABLE In 16ch"))
            .GroupBy(endpoint => endpoint.ContainerId)
            .SelectMany(group => group.Key.HasValue && group.Any(endpoint => HasEndpointName(endpoint, "CABLE Input"))
                ? group.Where(endpoint => HasEndpointName(endpoint, "CABLE Input"))
                : group)
            .ToArray();
    }

    internal static (CableEndpoint? Input, CableEndpoint? Output) SelectCableEndpoints(
        IReadOnlyList<CableEndpoint> renders, IReadOnlyList<CableEndpoint> captures)
    {
        var allInputs = GetCableRenderCandidates(renders);
        var allOutputs = captures.Where(endpoint => IsCableAdapter(endpoint.AdapterName)).ToArray();
        var candidates = new List<(CableEndpoint Input, CableEndpoint? Output)>();
        foreach (var input in allInputs.Where(endpoint => endpoint.State == DeviceState.Active))
        {
            CableEndpoint? output = null;
            if (input.ContainerId is { } containerId &&
                allInputs.Count(endpoint => endpoint.ContainerId == containerId) == 1)
            {
                var matches = allOutputs.Where(endpoint => endpoint.ContainerId == containerId).ToArray();
                if (matches.Length == 1) output = matches[0];
            }

            // Some releases of the driver lack container metadata. The adapter
            // identifies a pair only when both directions are unambiguous.
            if (output == null && allInputs.Length == 1 && allOutputs.Length == 1 &&
                (input.ContainerId == null || allOutputs[0].ContainerId == null))
            {
                output = allOutputs[0];
            }
            candidates.Add((input, output));
        }

        return candidates.Count == 0 ? (null, null) : candidates
            .OrderByDescending(candidate => candidate.Output?.State == DeviceState.Active)
            .ThenByDescending(candidate => candidate.Output?.State == DeviceState.Disabled)
            .ThenBy(candidate => candidate.Input.Id, StringComparer.Ordinal)
            .First();
    }

    internal static (MMDevice? Input, MMDevice? Output) GetActiveCableEndpoints()
    {
        EnsureEndpointNotificationRegistered();
        MMDevice? input = null;
        MMDevice? output = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (TryOpenCachedPair(enumerator, out input, out output)) return (input, output);

            var pair = SelectCableEndpoints(ReadCableEndpoints(enumerator, DataFlow.Render, DeviceState.Active),
                ReadCableEndpoints(enumerator, DataFlow.Capture, DeviceState.Active));
            if (pair.Input is not { } render || pair.Output is not { State: DeviceState.Active } capture)
                return (null, null);

            input = enumerator.GetDevice(render.Id);
            output = enumerator.GetDevice(capture.Id);
            if (input.State == DeviceState.Active && output.State == DeviceState.Active)
            {
                StoreCachedPair(render.Id, capture.Id);
                return (input, output);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Could not open the VB-CABLE endpoint pair: {ex.Message}", "VirtualAudioAuditor");
        }
        output?.Dispose();
        input?.Dispose();
        return (null, null);
    }

    public static MMDevice? GetCableInputDevice()
    {
        var (input, output) = GetActiveCableEndpoints();
        output?.Dispose();
        return input;
    }
}

/// <summary>
/// Holds output in silence until enough PCM bytes accumulate (~50ms) so WASAPI shared-mode
/// playback starts with a jitter cushion instead of underrunning on initial BLE intervals.
/// </summary>
internal sealed class PreRollWaveProvider : IWaveProvider
{
    private readonly BufferedWaveProvider _inner;
    private readonly int _preRollBytes;
    private readonly object _gateLock = new();
    private bool _released;
    private bool _dispatchAllowed;

    public PreRollWaveProvider(BufferedWaveProvider inner, int preRollBytes = 1600, bool dispatchAllowed = true)
    {
        _inner = inner;
        _preRollBytes = Math.Max(0, preRollBytes);
        _released = _preRollBytes == 0;
        _dispatchAllowed = dispatchAllowed;
    }

    public WaveFormat WaveFormat => _inner.WaveFormat;

    public bool IsReleased
    {
        get { lock (_gateLock) return _released; }
    }

    public void AllowDispatch()
    {
        lock (_gateLock) _dispatchAllowed = true;
    }

    public void ReleasePreRoll()
    {
        lock (_gateLock) _released = true;
    }

    public void Reset(bool dispatchAllowed = true)
    {
        lock (_gateLock)
        {
            _dispatchAllowed = dispatchAllowed;
            _inner.ClearBuffer();
            _released = _preRollBytes == 0;
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        bool allowRead;
        lock (_gateLock)
        {
            if (!_released && _inner.BufferedBytes >= _preRollBytes)
            {
                _released = true;
            }
            allowRead = _dispatchAllowed && _released;
        }

        if (!allowRead)
        {
            Array.Clear(buffer, offset, count);
            return count;
        }

        return _inner.Read(buffer, offset, count);
    }
}

public sealed class WasapiAudioPlayer : IDisposable
{
    private const int DefaultPreRollBytes = 1600; // 50ms at 16kHz 16-bit mono (32,000 bytes/sec)
    private const int MaxRecoveryAttempts = 2;

    private WasapiOut? _wasapiOut;
    private MMDevice? _ownedDevice;
    private Timer? _muteGuard;
    private bool _reportedSessionUnmute;
    private bool _reportedMuteGuardFailure;
    private BufferedWaveProvider? _waveProvider;
    private PreRollWaveProvider? _preRollProvider;
    private readonly WaveFormat _format = new(16000, 16, 1);
    private byte[] _sampleByteBuffer = new byte[4096];
    private readonly object _lock = new();
    private volatile bool _stopRequested;
    private volatile bool _disposed;
    private int _recoveryAttempts;
    private long _playbackGeneration;
    private bool _dispatchAllowed = true;
    internal long PlaybackGeneration => Volatile.Read(ref _playbackGeneration);

    internal Func<MMDevice?> ResolveDeviceForTest { get; set; } = VirtualAudioAuditor.GetCableInputDevice;

    public event Action<long, string>? PlaybackRecoveryFailed;

    public bool IsActive
    {
        get
        {
            lock (_lock)
            {
                return _wasapiOut != null && _wasapiOut.PlaybackState == PlaybackState.Playing;
            }
        }
    }

    public bool Start(MMDevice? device = null, bool waitForShortcut = false)
    {
        return StartInternal(device, resetRecoveryCount: true, waitForShortcut);
    }

    internal void AllowDispatch(long generation)
    {
        lock (_lock)
        {
            if (generation != PlaybackGeneration || _stopRequested || _disposed) return;
            _dispatchAllowed = true;
            _preRollProvider?.AllowDispatch();
        }
    }

    private bool StartInternal(MMDevice? device, bool resetRecoveryCount, bool waitForShortcut = false)
    {
        lock (_lock)
        {
            if (_disposed) return false;
            if (resetRecoveryCount)
            {
                Interlocked.Increment(ref _playbackGeneration);
                _stopRequested = false;
                _dispatchAllowed = !waitForShortcut;
                _recoveryAttempts = 0;
            }
            else if (_stopRequested)
            {
                return false;
            }

            bool ownsDevice = device == null;
            device ??= ResolveDeviceForTest();
            if (device == null)
            {
                AppLogger.Warn("WasapiAudioPlayer.Start failed: active VB-CABLE playback and recording pair not found", "WasapiAudioPlayer");
                CleanupStreamLocked();
                return false;
            }

            if (_wasapiOut != null && _waveProvider != null && _wasapiOut.PlaybackState == PlaybackState.Playing)
            {
                if (ownsDevice) device.Dispose();
                _preRollProvider?.Reset(_dispatchAllowed);
                return true;
            }

            CleanupStreamLocked();
            if (ownsDevice) _ownedDevice = device;

            WaveFormat? mixFormat = null;
            try { mixFormat = device.AudioClient.MixFormat; } catch { }

            try
            {
                var wasapiOut = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
                var waveProvider = new BufferedWaveProvider(_format)
                {
                    // Keep extra headroom for focus and shortcut dispatch. The read
                    // provider still releases playback at its usual pre-roll threshold.
                    BufferDuration = TimeSpan.FromMilliseconds(_dispatchAllowed ? 500 : 750),
                    DiscardOnBufferOverflow = true
                };
                var preRollProvider = new PreRollWaveProvider(waveProvider, DefaultPreRollBytes, _dispatchAllowed);

                VbCableLoopbackProbe.BeginVoicePlayback();
                _wasapiOut = wasapiOut;
                wasapiOut.PlaybackStopped += OnPlaybackStopped;
                wasapiOut.Init(preRollProvider);
                wasapiOut.Play();

                _waveProvider = waveProvider;
                _preRollProvider = preRollProvider;
                _muteGuard = new Timer(_ => CheckPlaybackSessionMute(wasapiOut, device), null, 0, 50);
                AppLogger.Info($"WasapiAudioPlayer started playback to CABLE Input (Source: 16kHz 16-bit Mono, Native: {VirtualAudioAuditor.DescribeMixFormat(mixFormat)})", "WasapiAudioPlayer");
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"WasapiAudioPlayer failed to initialize WASAPI stream (HResult=0x{ex.HResult:X8}, MixFormat={VirtualAudioAuditor.DescribeMixFormat(mixFormat)})", ex, "WasapiAudioPlayer");
                CleanupStreamLocked();
                return false;
            }
        }
    }

    private void CheckPlaybackSessionMute(WasapiOut playback, MMDevice device)
    {
        lock (_lock)
        {
            if (_stopRequested || _disposed || !ReferenceEquals(playback, _wasapiOut) ||
                playback.PlaybackState != PlaybackState.Playing)
            {
                return;
            }

            try
            {
                // WasapiOut uses the process-specific default session on this render endpoint.
                var volume = device.AudioSessionManager.SimpleAudioVolume;
                if (!volume.Mute) return;
                volume.Mute = false;
                if (!_reportedSessionUnmute)
                {
                    _reportedSessionUnmute = true;
                    AppLogger.Info("Unmuted Remote Buddy's CABLE Input playback session", "WasapiAudioPlayer");
                }
            }
            catch (Exception ex)
            {
                if (!_reportedMuteGuardFailure)
                {
                    _reportedMuteGuardFailure = true;
                    AppLogger.Debug($"CABLE Input session mute check failed (HResult=0x{ex.HResult:X8}): {ex.Message}", "WasapiAudioPlayer");
                }
            }
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_stopRequested || _disposed) return;

        bool shouldRecover;
        long generation;
        lock (_lock)
        {
            if (_stopRequested || _disposed || !ReferenceEquals(sender, _wasapiOut)) return;
            generation = PlaybackGeneration;
            if (_recoveryAttempts >= MaxRecoveryAttempts)
            {
                shouldRecover = false;
            }
            else
            {
                _recoveryAttempts++;
                shouldRecover = true;
            }
        }

        if (e.Exception != null)
        {
            AppLogger.Warn($"WASAPI playback stopped unexpectedly (HResult=0x{e.Exception.HResult:X8}): {e.Exception.Message}", "WasapiAudioPlayer");
        }
        else
        {
            AppLogger.Warn("WASAPI playback stopped unexpectedly without exception", "WasapiAudioPlayer");
        }

        // Recover off the playback callback thread to avoid Dispose() self-join deadlocks.
        _ = Task.Run(() => RunRecoveryAttempt(generation, sender, shouldRecover));
    }

    internal void RunRecoveryAttempt(long generation, object? stoppedPlayback, bool shouldRecover = true)
    {
        string reason;
        lock (_lock)
        {
            if (_disposed || _stopRequested || generation != PlaybackGeneration ||
                !ReferenceEquals(stoppedPlayback, _wasapiOut)) return;

            if (shouldRecover)
            {
                VirtualAudioAuditor.ResetDeviceCache();
                AppLogger.Info("Attempting automatic WASAPI stream recovery...", "WasapiAudioPlayer");
                if (StartInternal(device: null, resetRecoveryCount: false)) return;
                reason = "虚拟音频输出流自动恢复失败，请检查 VB-CABLE 设备状态";
            }
            else
            {
                reason = "虚拟音频输出流连续中断且恢复次数已耗尽";
            }
        }

        // The caller also validates the generation against its current voice session.
        if (!_disposed && !_stopRequested && generation == PlaybackGeneration)
            PlaybackRecoveryFailed?.Invoke(generation, reason);
    }

    internal bool TryWriteSamples(long generation, ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            if (generation != PlaybackGeneration || _disposed) return false;
            if (samples.IsEmpty || _waveProvider == null) return true;

            int byteCount = samples.Length * 2;
            if (_sampleByteBuffer.Length < byteCount)
            {
                Array.Resize(ref _sampleByteBuffer, Math.Max(byteCount, _sampleByteBuffer.Length * 2));
            }

            MemoryMarshal.AsBytes(samples).CopyTo(_sampleByteBuffer);
            _waveProvider.AddSamples(_sampleByteBuffer, 0, byteCount);
            return true;
        }
    }

    public Task DrainAsync(int maxTimeoutMs = 450, CancellationToken ct = default) =>
        DrainAsync(PlaybackGeneration, maxTimeoutMs, ct);

    internal async Task DrainAsync(long generation, int maxTimeoutMs, CancellationToken ct)
    {
        lock (_lock)
        {
            if (generation != PlaybackGeneration || ct.IsCancellationRequested || !_dispatchAllowed) return;
            _preRollProvider?.ReleasePreRoll();
        }

        int timeoutMs = Math.Max(maxTimeoutMs, 20);
        var sw = Stopwatch.StartNew();

        while (sw.ElapsedMilliseconds < timeoutMs && !ct.IsCancellationRequested)
        {
            int bytesLeft;
            bool playing;
            lock (_lock)
            {
                if (generation != PlaybackGeneration) return;
                playing = _wasapiOut != null && _wasapiOut.PlaybackState == PlaybackState.Playing;
                bytesLeft = _waveProvider?.BufferedBytes ?? 0;
            }

            if (!playing) return;
            if (bytesLeft == 0) break;

            int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0) break;

            try
            {
                await Task.Delay(Math.Min(12, remaining), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        bool stillPlaying;
        lock (_lock)
        {
            stillPlaying = generation == PlaybackGeneration &&
                _wasapiOut != null && _wasapiOut.PlaybackState == PlaybackState.Playing;
        }
        if (stillPlaying && !ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(45, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }
    }

    public void Stop() => StopInternal(resetRecoveryCount: true);

    private void StopInternal(bool resetRecoveryCount)
    {
        _stopRequested = true;
        lock (_lock)
        {
            Interlocked.Increment(ref _playbackGeneration);
            _stopRequested = true;
            if (resetRecoveryCount)
            {
                _recoveryAttempts = 0;
            }
            CleanupStreamLocked();
        }
    }

    private void CleanupStreamLocked()
    {
        _muteGuard?.Dispose();
        _muteGuard = null;
        _reportedSessionUnmute = false;
        _reportedMuteGuardFailure = false;
        if (_wasapiOut != null)
        {
            var playback = _wasapiOut;
            _wasapiOut = null;
            playback.PlaybackStopped -= OnPlaybackStopped;
            try { playback.Stop(); }
            catch { }
            try { playback.Dispose(); }
            finally { VbCableLoopbackProbe.EndVoicePlayback(); }
        }
        _ownedDevice?.Dispose();
        _ownedDevice = null;
        _waveProvider = null;
        _preRollProvider = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
