// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.InputTools;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Services;

internal enum VoiceToolLaunchOutcome
{
    Available,
    Missing,
    Failed
}

/// <summary>
/// Launches standalone voice tools in the background on startup and mode switches,
/// coalescing concurrent requests for the same tool so only the latest selection receives feedback.
/// </summary>
internal sealed class VoiceToolLauncher
{
    private readonly object _sync = new();
    private readonly Dictionary<TargetInputTool, Action<VoiceToolLaunchOutcome>> _pending = new();

    internal Func<IReadOnlyList<string>, bool> IsRunning { get; set; } = WindowsApplicationLauncher.IsAnyProcessRunning;
    internal Func<AppLaunchTarget, string?> LookupTarget { get; set; } = static target => WindowsApplicationLauncher.ResolveStandaloneTarget(target);
    internal Action<string, Action<bool, Exception?>> LaunchTarget { get; set; } = DefaultLaunchBackground;
    internal Action<string> Log { get; set; } = static line => AppLogger.Info(line, nameof(VoiceToolLauncher));
    internal Func<long> GetTickCount64 { get; set; } = static () => Environment.TickCount64;

    public void Prepare(TargetInputTool tool, string reason, Action<VoiceToolLaunchOutcome> completion)
    {
        var target = VoiceInputToolCatalog.Get(tool).ApplicationLaunchTarget;
        string appName = target?.ExecutableNames.FirstOrDefault() ?? "none";
        string context = $"reason={reason} tool={tool} app={appName}";
        if (target == null)
        {
            Log($"VOICE TOOL check {context} state=not_applicable");
            completion(VoiceToolLaunchOutcome.Available);
            return;
        }

        // Only the latest selection should receive feedback during a rapid A -> B -> A switch.
        lock (_sync)
        {
            if (_pending.ContainsKey(tool))
            {
                _pending[tool] = completion;
                Log($"VOICE TOOL check {context} state=launching");
                return;
            }
        }

        if (IsRunning(target.ProcessNames))
        {
            Log($"VOICE TOOL check {context} state=running");
            completion(VoiceToolLaunchOutcome.Available);
            return;
        }

        string? launchPath = LookupTarget(target);
        if (string.IsNullOrWhiteSpace(launchPath))
        {
            Log($"VOICE TOOL check {context} state=not_found");
            completion(VoiceToolLaunchOutcome.Missing);
            return;
        }

        lock (_sync)
        {
            if (_pending.ContainsKey(tool))
            {
                _pending[tool] = completion;
                Log($"VOICE TOOL check {context} state=launching");
                return;
            }

            _pending[tool] = completion;
        }

        long startedAt = GetTickCount64();
        Log($"VOICE TOOL launch {context} state=not_running background=true result=requested");
        int completed = 0;
        void CompleteLaunch(bool success, Exception? error)
        {
            if (Interlocked.Exchange(ref completed, 1) != 0) return;

            long elapsedMs = Math.Max(0, GetTickCount64() - startedAt);
            string detail = error != null
                ? $" error_type={error.GetType().Name} hresult=0x{error.HResult:X8}"
                : string.Empty;
            Log($"VOICE TOOL launch {context} result={(success ? "success" : "failed")} elapsed_ms={elapsedMs}{detail}");

            Action<VoiceToolLaunchOutcome>? latestCompletion;
            lock (_sync)
            {
                _pending.Remove(tool, out latestCompletion);
            }

            latestCompletion?.Invoke(success ? VoiceToolLaunchOutcome.Available : VoiceToolLaunchOutcome.Failed);
        }

        try
        {
            LaunchTarget(launchPath, CompleteLaunch);
        }
        catch (Exception ex)
        {
            CompleteLaunch(false, ex);
        }
    }

    private static void DefaultLaunchBackground(string targetPath, Action<bool, Exception?> complete)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        void Report(bool ok, Exception? err)
        {
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() => complete(ok, err));
            }
            else
            {
                complete(ok, err);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            Report(false, new PlatformNotSupportedException());
            return;
        }

        var thread = new Thread(() =>
        {
            try
            {
                bool ok = WindowsApplicationLauncher.TryOpenBackgroundTarget(targetPath, out var error);
                Report(ok, error);
            }
            catch (Exception ex)
            {
                Report(false, ex);
            }
        })
        {
            IsBackground = true,
            Name = "VoiceToolLaunch"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
