// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Services;

/// <summary>
/// Coordinates debounced UI cache cleanup, compacting GC, and Windows working-set trimming
/// when Remote Buddy is sitting idle in the system tray with no main window open.
/// </summary>
internal sealed class TrayMemoryManager : IDisposable
{
    internal static readonly TimeSpan MinimizedStartupTrimDelay = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan WindowClosedTrimDelay = TimeSpan.FromMilliseconds(1500);
    internal static readonly TimeSpan TransientWindowClosedTrimDelay = TimeSpan.FromSeconds(4);
    internal static readonly TimeSpan[] DefaultRetryBackoffDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60)
    ];

    private readonly object _lock = new();
    private readonly Func<bool> _canReleaseCaches;
    private readonly Func<bool> _canTrimNow;
    private readonly Action _releaseUiCaches;
    private readonly Action _compactAndTrim;
    private readonly Dispatcher? _dispatcher;
    private readonly TimeSpan[] _retryDelays;
    private readonly bool _keepRetryingAfterBackoff;
    private readonly Timer _timer;

    private long _generation;
    private long _pendingGeneration;
    private int _retryIndex;
    private int _isTrimming;
    private bool _disposed;

    public TrayMemoryManager(
        Func<bool> canTrimNow,
        Action releaseUiCaches,
        Action? compactAndTrim = null,
        Dispatcher? dispatcher = null,
        IReadOnlyList<TimeSpan>? retryDelays = null,
        Func<bool>? canReleaseCaches = null,
        bool keepRetryingAfterBackoff = false)
    {
        _canTrimNow = canTrimNow ?? throw new ArgumentNullException(nameof(canTrimNow));
        _canReleaseCaches = canReleaseCaches ?? _canTrimNow;
        _releaseUiCaches = releaseUiCaches ?? throw new ArgumentNullException(nameof(releaseUiCaches));
        _compactAndTrim = compactAndTrim ?? CompactHeapAndTrimWorkingSet;
        _dispatcher = dispatcher;
        _retryDelays = retryDelays == null ? DefaultRetryBackoffDelays : [.. retryDelays];
        _keepRetryingAfterBackoff = keepRetryingAfterBackoff;
        _timer = new Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void ScheduleTrim(TimeSpan delay)
    {
        lock (_lock)
        {
            if (_disposed) return;
            long gen = Interlocked.Increment(ref _generation);
            Volatile.Write(ref _pendingGeneration, gen);
            _retryIndex = 0;
            ChangeTimerLocked(delay);
        }
    }

    public void CancelPendingTrim()
    {
        lock (_lock)
        {
            if (_disposed) return;
            Interlocked.Increment(ref _generation);
            _retryIndex = 0;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void ChangeTimerLocked(TimeSpan delay)
    {
        int dueMs = delay <= TimeSpan.Zero ? 0 : (int)Math.Min(delay.TotalMilliseconds, int.MaxValue);
        _timer.Change(dueMs, Timeout.Infinite);
    }

    private void TryScheduleRetry(long gen)
    {
        TimeSpan scheduledDelay = default;
        int attempt = 0;
        bool scheduled = false;
        bool exhausted = false;

        lock (_lock)
        {
            if (_disposed || gen != Volatile.Read(ref _generation)) return;
            if (_retryIndex >= _retryDelays.Length && _keepRetryingAfterBackoff && _retryDelays.Length > 0)
            {
                // Keep polling at the longest backoff while the tray stays idle-blocked
                // (e.g. during continuous voice use), so a later quiet moment still trims.
                scheduledDelay = _retryDelays[^1];
                attempt = _retryDelays.Length;
                Volatile.Write(ref _pendingGeneration, gen);
                ChangeTimerLocked(scheduledDelay);
                scheduled = true;
            }
            else if (_retryIndex >= _retryDelays.Length)
            {
                exhausted = true;
            }
            else
            {
                scheduledDelay = _retryDelays[_retryIndex];
                _retryIndex++;
                attempt = _retryIndex;
                Volatile.Write(ref _pendingGeneration, gen);
                ChangeTimerLocked(scheduledDelay);
                scheduled = true;
            }
        }

        if (scheduled)
        {
            AppLogger.Debug(
                $"Tray idle memory trim deferred (not idle); retry {attempt}/{_retryDelays.Length} in {scheduledDelay.TotalSeconds:0.##}s.",
                nameof(TrayMemoryManager));
        }
        else if (exhausted)
        {
            AppLogger.Debug(
                $"Tray idle memory trim stopped after {_retryDelays.Length} retries (still not idle).",
                nameof(TrayMemoryManager));
        }
    }

    private void OnTimerTick(object? state)
    {
        long gen = Volatile.Read(ref _pendingGeneration);
        if (_disposed || gen != Volatile.Read(ref _generation)) return;
        if (Interlocked.CompareExchange(ref _isTrimming, 1, 0) != 0)
        {
            TryScheduleRetry(gen);
            return;
        }

        int slotReleased = 0;
        void ReleaseTrimSlot()
        {
            if (Interlocked.Exchange(ref slotReleased, 1) == 0)
            {
                Interlocked.Exchange(ref _isTrimming, 0);
            }
        }

        bool handoffStarted = false;
        bool shouldRetry = false;
        try
        {
            if (_disposed || gen != Volatile.Read(ref _generation)) return;
            if (!_canReleaseCaches())
            {
                shouldRetry = true;
                return;
            }

            if (_dispatcher != null && !_dispatcher.CheckAccess())
            {
                if (_dispatcher.HasShutdownStarted) return;

                var operation = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    bool compactQueued = false;
                    bool retryAfterUiCheck = false;
                    try
                    {
                        if (_disposed || gen != Volatile.Read(ref _generation)) return;
                        if (!_canReleaseCaches())
                        {
                            retryAfterUiCheck = true;
                            return;
                        }

                        // UI caches can be released even while voice is active; only the
                        // blocking GC / working-set trim below needs the voice-idle gate.
                        _releaseUiCaches();

                        if (_disposed || gen != Volatile.Read(ref _generation)) return;
                        if (!_canTrimNow())
                        {
                            retryAfterUiCheck = true;
                            return;
                        }

                        _ = Task.Run(() => RunCompactAndTrim(gen, ReleaseTrimSlot));
                        compactQueued = true;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Debug($"Tray idle cache release skipped: {ex.Message}", nameof(TrayMemoryManager));
                    }
                    finally
                    {
                        if (!compactQueued)
                        {
                            ReleaseTrimSlot();
                            if (retryAfterUiCheck)
                            {
                                TryScheduleRetry(gen);
                            }
                        }
                    }
                });

                void OnOperationAborted(object? _, EventArgs __)
                {
                    ReleaseTrimSlot();
                    TryScheduleRetry(gen);
                }
                operation.Aborted += OnOperationAborted;
                if (operation.Status == DispatcherOperationStatus.Aborted)
                {
                    operation.Aborted -= OnOperationAborted;
                    OnOperationAborted(this, EventArgs.Empty);
                    return;
                }

                handoffStarted = true;
                return;
            }

            _releaseUiCaches();
            if (_disposed || gen != Volatile.Read(ref _generation)) return;
            if (!_canTrimNow())
            {
                shouldRetry = true;
                return;
            }

            _compactAndTrim();
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Tray idle memory trim skipped: {ex.Message}", nameof(TrayMemoryManager));
        }
        finally
        {
            if (!handoffStarted)
            {
                ReleaseTrimSlot();
                if (shouldRetry)
                {
                    TryScheduleRetry(gen);
                }
            }
        }
    }

    private void RunCompactAndTrim(long gen, Action releaseTrimSlot)
    {
        bool shouldRetry = false;
        try
        {
            if (_disposed || gen != Volatile.Read(ref _generation)) return;
            if (!_canTrimNow())
            {
                shouldRetry = true;
                return;
            }

            _compactAndTrim();
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Tray idle memory trim skipped: {ex.Message}", nameof(TrayMemoryManager));
        }
        finally
        {
            releaseTrimSlot();
            if (shouldRetry)
            {
                TryScheduleRetry(gen);
            }
        }
    }

    internal static void CompactHeapAndTrimWorkingSet()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        bool trimmed = SetProcessWorkingSetSize(GetCurrentProcess(), (nint)(-1), (nint)(-1));
        if (AppLogger.IsEnabled)
        {
            try
            {
                using var proc = Process.GetCurrentProcess();
                double wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                double privMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
                AppLogger.Info(
                    $"Tray idle memory trim complete: workingSetTrimmed={trimmed}, workingSetMB={wsMb:F1}, privateMB={privMb:F1}",
                    nameof(TrayMemoryManager));
            }
            catch
            {
                // Ignore diagnostic read failure.
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _generation);
            _timer.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
}
