// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public enum WudfGadgetAssetState
{
    Unknown,
    Verified,
    Missing,
    HashMismatch,
    UnsupportedArch
}

public sealed class WudfTapDeviceStatusItem : ObservableObject
{
    public ulong BluetoothAddress { get; }
    public string DeviceName { get; private set; }
    public int? HostPid { get; private set; }
    public WudfTapStatus Status { get; private set; }
    public string LastReason { get; private set; }
    public string SourceEntryStatus { get; private set; }
    public int? Win32Error { get; private set; }
    public string? ActualHash { get; private set; }
    public string? LoadedModulePath { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public WudfTapDeviceStatusItem(
        ulong bluetoothAddress,
        string deviceName,
        int? hostPid,
        WudfTapStatus status,
        string lastReason,
        string sourceEntryStatus,
        int? win32Error,
        string? actualHash,
        DateTimeOffset updatedAt,
        string? loadedModulePath = null)
    {
        BluetoothAddress = bluetoothAddress;
        DeviceName = string.IsNullOrWhiteSpace(deviceName) ? $"0x{bluetoothAddress:X12}" : deviceName;
        HostPid = hostPid;
        Status = status;
        LastReason = lastReason;
        SourceEntryStatus = string.IsNullOrWhiteSpace(sourceEntryStatus) ? "unknown" : sourceEntryStatus;
        Win32Error = win32Error;
        ActualHash = actualHash;
        LoadedModulePath = NormalizeLoadedModulePath(loadedModulePath);
        UpdatedAt = updatedAt;
    }

    public string DisplayTitle => $"{DeviceName} (0x{BluetoothAddress:X12})";

    public string StatusBadgeText => Status switch
    {
        WudfTapStatus.Connected => AppLocalization.Get("Env_Wudf_DevBadge_Connected"),
        WudfTapStatus.Starting => AppLocalization.Get("Env_Wudf_DevBadge_Starting"),
        WudfTapStatus.Unavailable => AppLocalization.Get("Env_Wudf_DevBadge_Unavailable"),
        WudfTapStatus.Failed => AppLocalization.Get("Env_Wudf_DevBadge_Failed"),
        WudfTapStatus.Disconnected => AppLocalization.Get("Env_Wudf_DevBadge_Disconnected"),
        _ => AppLocalization.Get("Env_Wudf_DevBadge_Idle")
    };

    public string StatusBadgeColor => Status switch
    {
        WudfTapStatus.Connected => "#44FF88",
        WudfTapStatus.Starting => "#88CCFF",
        WudfTapStatus.Failed => "#FF6666",
        WudfTapStatus.Unavailable or WudfTapStatus.Disconnected => "#FFB347",
        _ => "#AAB1BE"
    };

    public string StatusBadgeBgColor => Status switch
    {
        WudfTapStatus.Connected => "#1C3827",
        WudfTapStatus.Starting => "#1E2836",
        WudfTapStatus.Failed => "#3D1818",
        WudfTapStatus.Unavailable or WudfTapStatus.Disconnected => "#3D2E18",
        _ => "#25272B"
    };

    public string StatusBadgeBorderColor => Status switch
    {
        WudfTapStatus.Connected => "#2D6A42",
        WudfTapStatus.Starting => "#385373",
        WudfTapStatus.Failed => "#8A2D2D",
        WudfTapStatus.Unavailable or WudfTapStatus.Disconnected => "#8A5A1A",
        _ => "#3E4249"
    };

    /// <summary>
    /// Raw diagnostic metadata for this remote's WUDFHost tap session.
    /// Intentionally preserves exact reason codes, win32Error, hash, PID, source_entry_status,
    /// and timestamp without redaction or folding.
    /// </summary>
    public string DiagnosticLine
    {
        get
        {
            List<string> parts =
            [
                HostPid is > 0 ? $"PID={HostPid.Value}" : "PID=none",
                $"status={Status}",
                $"reason={(string.IsNullOrWhiteSpace(LastReason) ? "none" : LastReason)}",
                $"source_entry_status={SourceEntryStatus}"
            ];
            if (Win32Error is > 0)
            {
                parts.Add($"win32Error={Win32Error.Value}");
            }
            if (!string.IsNullOrWhiteSpace(ActualHash))
            {
                parts.Add($"actual_sha256={ActualHash}");
            }
            if (!string.IsNullOrWhiteSpace(LoadedModulePath))
            {
                parts.Add($"loaded_dll={LoadedModulePath}");
            }
            parts.Add($"updated={UpdatedAt.ToLocalTime():HH:mm:ss}");
            return string.Join(" · ", parts);
        }
    }

    public string FriendlySummaryLine
    {
        get
        {
            string time = UpdatedAt.ToLocalTime().ToString("HH:mm:ss");
            if (Status == WudfTapStatus.Connected && string.Equals(SourceEntryStatus, "verified", StringComparison.OrdinalIgnoreCase))
            {
                return AppLocalization.Format("Env_Wudf_DevSummary_Verified", time);
            }
            return AppLocalization.Format("Env_Wudf_DevSummary_Updated", StatusBadgeText, time);
        }
    }

    public string GuidanceText => EnvironmentViewModel.ResolveWudfReasonGuidance(LastReason);

    public bool HasGuidance => !string.IsNullOrEmpty(GuidanceText);

    public void Update(
        string deviceName,
        int? hostPid,
        WudfTapStatus status,
        string lastReason,
        string? sourceEntryStatus,
        int? win32Error,
        string? actualHash,
        DateTimeOffset updatedAt,
        string? loadedModulePath = null)
    {
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            DeviceName = deviceName;
        }
        if (hostPid is > 0 || status is WudfTapStatus.Unavailable or WudfTapStatus.Idle)
        {
            HostPid = hostPid;
        }
        Status = status;
        LastReason = lastReason;
        if (!string.IsNullOrWhiteSpace(sourceEntryStatus))
        {
            SourceEntryStatus = sourceEntryStatus;
        }
        else if (status != WudfTapStatus.Connected)
        {
            SourceEntryStatus = "unknown";
        }
        Win32Error = win32Error is > 0 ? win32Error : null;
        ActualHash = string.IsNullOrWhiteSpace(actualHash) ? null : actualHash;
        LoadedModulePath = NormalizeLoadedModulePath(loadedModulePath);
        UpdatedAt = updatedAt;
        NotifyAllChanged();
    }

    private static string? NormalizeLoadedModulePath(string? loadedModulePath)
    {
        if (string.IsNullOrWhiteSpace(loadedModulePath))
            return null;
        string trimmed = loadedModulePath.Trim();
        return trimmed.StartsWith(@"\\?\", StringComparison.Ordinal) ? trimmed[4..] : trimmed;
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(FriendlySummaryLine));
        OnPropertyChanged(nameof(GuidanceText));
        OnPropertyChanged(nameof(HasGuidance));
    }

    private void NotifyAllChanged()
    {
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusBadgeColor));
        OnPropertyChanged(nameof(StatusBadgeBgColor));
        OnPropertyChanged(nameof(StatusBadgeBorderColor));
        OnPropertyChanged(nameof(FriendlySummaryLine));
        OnPropertyChanged(nameof(DiagnosticLine));
        OnPropertyChanged(nameof(GuidanceText));
        OnPropertyChanged(nameof(HasGuidance));
    }
}

public partial class EnvironmentViewModel
{
    private WudfGadgetAssetState _wudfGadgetAssetState = WudfGadgetAssetState.Unknown;
    private string? _wudfGadgetActualSha256;
    private string? _wudfHidOverGattSha256;
    private ushort _wudfHidOverGattPeMachine;
    private bool _wudfHidOverGattMatched;
    private HidOverGattLayout? _wudfHidOverGattLayout;

    public ObservableCollection<WudfTapDeviceStatusItem> WudfDevices { get; } = [];

    public bool HasWudfDevices => WudfDevices.Count > 0;
    public bool ShowWudfNoDevicesHint => !HasWudfDevices;

    public string WudfGadgetVersion => FridaGadgetAssets.Version;
    public string WudfGadgetExpectedSha256Prefix => FridaGadgetAssets.DllSha256[..12];

    public string WudfStatusBadgeText
    {
        get
        {
            if (!IsAdministrator) return AppLocalization.Get("Env_Wudf_Badge_NeedAdmin");
            if (_wudfGadgetAssetState == WudfGadgetAssetState.HashMismatch) return AppLocalization.Get("Env_Wudf_Badge_HashMismatch");
            if (_wudfGadgetAssetState == WudfGadgetAssetState.Missing) return AppLocalization.Get("Env_Wudf_Badge_DllMissing");
            if (_wudfGadgetAssetState == WudfGadgetAssetState.UnsupportedArch) return AppLocalization.Get("Env_Wudf_Badge_UnsupportedArch");
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Failed)) return AppLocalization.Get("Env_Wudf_Badge_Failed");
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Connected)) return AppLocalization.Get("Env_Wudf_Badge_Connected");
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Starting)) return AppLocalization.Get("Env_Wudf_Badge_Starting");
            if (WudfDevices.Any(d => d.Status is WudfTapStatus.Disconnected or WudfTapStatus.Unavailable)) return AppLocalization.Get("Env_Wudf_Badge_Degraded");
            return AppLocalization.Get("Env_Wudf_Badge_ReadyWaiting");
        }
    }

    public string WudfStatusBadgeColor
    {
        get
        {
            if (!IsAdministrator || _wudfGadgetAssetState == WudfGadgetAssetState.UnsupportedArch) return "#FFB347";
            if (_wudfGadgetAssetState is WudfGadgetAssetState.HashMismatch or WudfGadgetAssetState.Missing) return "#FF6666";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Failed)) return "#FF6666";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Connected)) return "#44FF88";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Starting)) return "#88CCFF";
            if (WudfDevices.Any(d => d.Status is WudfTapStatus.Disconnected or WudfTapStatus.Unavailable)) return "#FFB347";
            return "#88CCFF";
        }
    }

    public string WudfStatusBadgeBgColor
    {
        get
        {
            if (!IsAdministrator || _wudfGadgetAssetState == WudfGadgetAssetState.UnsupportedArch) return "#3D2E18";
            if (_wudfGadgetAssetState is WudfGadgetAssetState.HashMismatch or WudfGadgetAssetState.Missing) return "#3D1818";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Failed)) return "#3D1818";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Connected)) return "#1C3827";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Starting)) return "#1E2836";
            if (WudfDevices.Any(d => d.Status is WudfTapStatus.Disconnected or WudfTapStatus.Unavailable)) return "#3D2E18";
            return "#1E2836";
        }
    }

    public string WudfStatusBadgeBorderColor
    {
        get
        {
            if (!IsAdministrator || _wudfGadgetAssetState == WudfGadgetAssetState.UnsupportedArch) return "#8A5A1A";
            if (_wudfGadgetAssetState is WudfGadgetAssetState.HashMismatch or WudfGadgetAssetState.Missing) return "#8A2D2D";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Failed)) return "#8A2D2D";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Connected)) return "#2D6A42";
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Starting)) return "#385373";
            if (WudfDevices.Any(d => d.Status is WudfTapStatus.Disconnected or WudfTapStatus.Unavailable)) return "#8A5A1A";
            return "#385373";
        }
    }

    [ObservableProperty]
    private bool _isWudfTechnicalDetailsExpanded;

    private bool _wasWudfTechnicalAttentionActive;

    private bool HasWudfTechnicalAttention =>
        WudfInjectionNeedsAttention ||
        (!string.IsNullOrWhiteSpace(_wudfHidOverGattSha256) && !_wudfHidOverGattMatched) ||
        (_wudfHidOverGattPeMachine != 0 &&
         _wudfHidOverGattPeMachine != HidOverGattLayouts.ExpectedPeMachine(RuntimeInformation.ProcessArchitecture));

    public string WudfFriendlySummaryText =>
        WudfInjectionNeedsAttention || _wudfGadgetAssetState != WudfGadgetAssetState.Verified || !_wudfHidOverGattMatched
            ? AppLocalization.Format("Env_Wudf_Summary_NeedsAttention", WudfGadgetVersion)
            : AppLocalization.Format("Env_Wudf_Summary_Ready", WudfGadgetVersion);

    public string WudfGadgetSummaryText => _wudfGadgetAssetState switch
    {
        WudfGadgetAssetState.Verified => AppLocalization.Format(
            "Env_Wudf_Gadget_Verified",
            WudfGadgetVersion,
            WudfGadgetExpectedSha256Prefix),
        WudfGadgetAssetState.HashMismatch => AppLocalization.Format(
            "Env_Wudf_Gadget_HashMismatch",
            WudfGadgetVersion,
            WudfGadgetExpectedSha256Prefix,
            string.IsNullOrWhiteSpace(_wudfGadgetActualSha256) ? "unknown" : _wudfGadgetActualSha256),
        WudfGadgetAssetState.Missing => AppLocalization.Format(
            "Env_Wudf_Gadget_Missing",
            WudfGadgetVersion,
            WudfGadgetExpectedSha256Prefix,
            FridaGadgetAssets.DllFileName),
        WudfGadgetAssetState.UnsupportedArch => AppLocalization.Format(
            "Env_Wudf_Gadget_UnsupportedArch",
            WudfGadgetVersion,
            WudfGadgetExpectedSha256Prefix,
            RuntimeInformation.ProcessArchitecture),
        _ => AppLocalization.Format(
            "Env_Wudf_Gadget_Unknown",
            WudfGadgetVersion,
            WudfGadgetExpectedSha256Prefix)
    };

    public string WudfHidOverGattSummaryText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_wudfHidOverGattSha256))
            {
                return AppLocalization.Get("Env_Wudf_Hogp_Unavailable");
            }
            if (_wudfHidOverGattMatched && _wudfHidOverGattLayout is { } layout)
            {
                return AppLocalization.Format(
                    "Env_Wudf_Hogp_Matched",
                    _wudfHidOverGattSha256,
                    layout.BuildVersion ?? "unknown",
                    layout.OnReportValueChangedRva);
            }
            if (_wudfHidOverGattPeMachine != 0 &&
                _wudfHidOverGattPeMachine != HidOverGattLayouts.ExpectedPeMachine(RuntimeInformation.ProcessArchitecture))
            {
                return AppLocalization.Format(
                    "Env_Wudf_Hogp_ArchMismatch",
                    HidOverGattLayouts.FormatPeMachine(_wudfHidOverGattPeMachine),
                    FridaGadgetAssets.CurrentArchToken);
            }
            return AppLocalization.Format(
                "Env_Wudf_Hogp_Unmatched",
                _wudfHidOverGattSha256,
                HidOverGattLayouts.GetCountFor(RuntimeInformation.ProcessArchitecture));
        }
    }

    public string WudfAssetGuidanceText => _wudfGadgetAssetState is WudfGadgetAssetState.HashMismatch or WudfGadgetAssetState.Missing
        ? AppLocalization.Get("Env_Wudf_Hint_Reextract")
        : string.Empty;

    public bool HasWudfAssetGuidance => !string.IsNullOrEmpty(WudfAssetGuidanceText);

    /// <summary>
    /// True when the bundled HID-tap DLL is missing or fails hash verification
    /// (typical of an updater that replaced only the executable).
    /// </summary>
    public bool ShowIncompleteInstallSection => _wudfGadgetAssetState is WudfGadgetAssetState.Missing or WudfGadgetAssetState.HashMismatch;

    /// <summary>
    /// Frida/WUDFHost injection is a core permission. A missing or invalid Gadget DLL,
    /// missing host binding, or failed receiver must surface as a Permissions problem
    /// rather than a green "ready" badge.
    /// </summary>
    public bool WudfInjectionNeedsAttention
    {
        get
        {
            if (!IsAdministrator)
                return true;
            if (_wudfGadgetAssetState is WudfGadgetAssetState.Missing
                or WudfGadgetAssetState.HashMismatch
                or WudfGadgetAssetState.UnsupportedArch)
                return true;
            if (WudfDevices.Count == 0)
                return false;
            if (WudfDevices.Any(d => d.Status is WudfTapStatus.Failed or WudfTapStatus.Unavailable or WudfTapStatus.Disconnected))
                return true;
            if (WudfDevices.Any(d => d.Status == WudfTapStatus.Connected))
                return false;
            if (WudfDevices.All(d => d.Status is WudfTapStatus.Starting or WudfTapStatus.Idle))
                return false;
            return true;
        }
    }

    public string IncompleteInstallMessage => AppLocalization.Format(
        "Env_Install_Message",
        FridaGadgetAssets.RelativeDllPath);

    public string FridaInternalsDocUrl => AppLinks.FridaInternalsDocUrl;

    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    private enum UnknownHogpUploadStatusKind { None, Running, HashMismatch, Ready, Error }

    private UnknownHogpDllInfo? _unknownHogpDllInfo;
    private bool _isReportingUnknownHogpDll;
    private UnknownHogpUploadStatusKind _unknownHogpDllUploadStatusKind;
    private string? _unknownHogpDllUploadStatusArg;
    private bool _isRestartingWudfBluetooth;
    private string _wudfBluetoothRestartStatusText = string.Empty;

    /// <summary>Test seam for the DLL file picker; never set in production.</summary>
    internal Func<string?>? UnknownDllPickerOverride { get; set; }
    internal string? UnknownDllUploadRootOverride { get; set; }
    /// <summary>Test seam for revealing the prepared DLL in File Explorer; never set in production.</summary>
    internal Action<string>? RevealDllFileActionOverride { get; set; }
    /// <summary>Test seam for restarting the Bluetooth adapter; never set in production.</summary>
    internal Func<Task<(bool Success, string Message)>>? RestartBluetoothAdapterOverride { get; set; }
    /// <summary>Async recovery callback invoked after a Bluetooth adapter restart succeeds.</summary>
    internal Func<Task>? RecoverAfterBluetoothRestartAsync { get; init; }

    internal static bool IsBluetoothRestartRecoveryReason(string? reason) =>
        reason is "stale_gadget_loaded" or "gadget_connect_timeout"
            or "loaded_gadget_config_write_failed" or "module_enumeration_failed";

    public bool IsRestartingWudfBluetooth => _isRestartingWudfBluetooth;

    public bool CanRestartWudfBluetooth => IsAdministrator && !_isRestartingWudfBluetooth;

    public bool ShowWudfBluetoothRestartSection =>
        IsAdministrator &&
        (_isRestartingWudfBluetooth ||
         !string.IsNullOrWhiteSpace(_wudfBluetoothRestartStatusText) ||
         WudfDevices.Any(d => d.Status == WudfTapStatus.Failed && IsBluetoothRestartRecoveryReason(d.LastReason)));

    public string WudfBluetoothRestartButtonText => AppLocalization.Get(
        _isRestartingWudfBluetooth ? "Env_Wudf_RestartBt_Running" : "Env_Wudf_RestartBt_Button");

    public string WudfBluetoothRestartStatusText => _wudfBluetoothRestartStatusText;

    public bool HasWudfBluetoothRestartStatus => !string.IsNullOrWhiteSpace(_wudfBluetoothRestartStatusText);

    [RelayCommand(CanExecute = nameof(CanRestartWudfBluetooth))]
    private async Task RestartWudfBluetoothAsync()
    {
        if (_isRestartingWudfBluetooth || !IsAdministrator)
            return;

        _isRestartingWudfBluetooth = true;
        _wudfBluetoothRestartStatusText = AppLocalization.Get("Env_Wudf_RestartBt_Running");
        bool adapterRestartSucceeded = false;
        NotifyWudfSummaryChanged();
        try
        {
            var handler = RestartBluetoothAdapterOverride ?? BluetoothAdapterHelper.RestartBluetoothAdapterAsync;
            var (success, message) = await handler();
            adapterRestartSucceeded = success;
            _wudfBluetoothRestartStatusText = message;
            AppLogger.Info($"WUDFHost Bluetooth restart recovery finished: success={success}, message={message}", "EnvironmentViewModel");
            if (success)
            {
                if (RecoverAfterBluetoothRestartAsync is { } recoverAsync)
                {
                    await recoverAsync();
                }
                else
                {
                    RetryFailedButtonCapture?.Invoke();
                }
            }
        }
        catch (Exception ex)
        {
            adapterRestartSucceeded = false;
            AppLogger.Warn($"WUDFHost Bluetooth restart recovery failed: {ex.Message}", "EnvironmentViewModel");
            _wudfBluetoothRestartStatusText = AppLocalization.Format("Env_Wudf_RestartBt_Error", ex.Message);
        }
        finally
        {
            _isRestartingWudfBluetooth = false;
            if (adapterRestartSucceeded &&
                WudfDevices.Any(d => d.Status == WudfTapStatus.Connected) &&
                !WudfDevices.Any(d => d.Status == WudfTapStatus.Failed && IsBluetoothRestartRecoveryReason(d.LastReason)))
            {
                _wudfBluetoothRestartStatusText = string.Empty;
            }
            NotifyWudfSummaryChanged();
        }
    }

    public bool ShowUnknownHogpDllSection => _unknownHogpDllInfo is not null;

    public string UnknownHogpDllSummaryText => _unknownHogpDllInfo is { } info
        ? AppLocalization.Format("Env_Wudf_Hogp_UnknownSummary", info.FileVersion, info.Sha256[..12])
        : string.Empty;

    public bool CanReportUnknownHogpDll => _unknownHogpDllInfo is not null && !_isReportingUnknownHogpDll;

    public string UnknownHogpDllUploadStatusText => _unknownHogpDllUploadStatusKind switch
    {
        UnknownHogpUploadStatusKind.Running => AppLocalization.Get("Env_Wudf_Hogp_Report_Running"),
        UnknownHogpUploadStatusKind.HashMismatch => AppLocalization.Format(
            "Env_Wudf_Hogp_Report_HashMismatch", UnknownHogpDllReporter.DllFileName),
        UnknownHogpUploadStatusKind.Ready => AppLocalization.Format(
            "Env_Wudf_Hogp_Report_Ready", _unknownHogpDllUploadStatusArg ?? string.Empty),
        UnknownHogpUploadStatusKind.Error => AppLocalization.Format(
            "Env_Wudf_Hogp_Report_Error", _unknownHogpDllUploadStatusArg ?? "unknown"),
        _ => string.Empty
    };

    public bool HasUnknownHogpDllUploadStatus => !string.IsNullOrEmpty(UnknownHogpDllUploadStatusText);

    [RelayCommand]
    private void DownloadFullPackage() => OpenUrlAction(AppLinks.WebsiteUrl);

    [RelayCommand]
    private void OpenFridaInternals() => OpenUrlAction(AppLinks.FridaInternalsDocUrl);

    [RelayCommand(CanExecute = nameof(CanReportUnknownHogpDll))]
    private async Task ReportUnknownHogpDllAsync()
    {
        if (_unknownHogpDllInfo is not { } info || _isReportingUnknownHogpDll)
            return;

        _isReportingUnknownHogpDll = true;
        _unknownHogpDllUploadStatusKind = UnknownHogpUploadStatusKind.Running;
        _unknownHogpDllUploadStatusArg = null;
        NotifyWudfSummaryChanged();
        try
        {
            string? picked = UnknownDllPickerOverride is { } picker ? picker() : PickUnknownDllFile();
            if (string.IsNullOrWhiteSpace(picked))
            {
                _unknownHogpDllUploadStatusKind = UnknownHogpUploadStatusKind.None;
                _unknownHogpDllUploadStatusArg = null;
                return;
            }

            string? prepared = await Task.Run(() =>
                UnknownHogpDllReporter.PrepareUploadCopy(picked, info.Sha256, UnknownDllUploadRootOverride));
            if (prepared is null)
            {
                _unknownHogpDllUploadStatusKind = UnknownHogpUploadStatusKind.HashMismatch;
                _unknownHogpDllUploadStatusArg = null;
                return;
            }

            OpenUrlAction(UnknownHogpDllReporter.BuildIssueUrl(info));
            _unknownHogpDllUploadStatusKind = UnknownHogpUploadStatusKind.Ready;
            _unknownHogpDllUploadStatusArg = prepared;
            if (RevealDllFileActionOverride is { } reveal)
                reveal(prepared);
            else
                UnknownHogpDllReporter.TryRevealFile(prepared);
            AppLogger.Info($"Prepared unknown hidovergatt.dll report (sha256={info.Sha256}, build={info.WindowsBuild})", "EnvironmentViewModel");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to prepare unknown hidovergatt.dll report: {ex}", "EnvironmentViewModel");
            _unknownHogpDllUploadStatusKind = UnknownHogpUploadStatusKind.Error;
            _unknownHogpDllUploadStatusArg = ex.Message;
        }
        finally
        {
            _isReportingUnknownHogpDll = false;
            NotifyWudfSummaryChanged();
        }
    }

    private static string? PickUnknownDllFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = AppLocalization.Get("Env_Wudf_Hogp_Report_PickerTitle"),
            InitialDirectory = Path.GetDirectoryName(HidOverGattLayouts.DefaultModulePath),
            FileName = UnknownHogpDllReporter.DllFileName,
            Filter = $"{UnknownHogpDllReporter.DllFileName}|{UnknownHogpDllReporter.DllFileName}|*.*|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    internal static string ResolveWudfReasonGuidance(string? reason) => reason switch
    {
        "bundled_hash_mismatch" or "staged_hash_mismatch" or "gadget_dll_missing" =>
            AppLocalization.Get("Env_Wudf_Hint_Reextract"),
        "create_remote_thread_failed" or "remote_load_timeout" =>
            AppLocalization.Get("Env_Wudf_Hint_SecuritySoftware"),
        "elevation_required" or "not_administrator" =>
            AppLocalization.Get("Env_Wudf_Hint_ElevationRequired"),
        "debug_privilege_failed" =>
            AppLocalization.Get("Env_Wudf_Hint_DebugPrivilege"),
        "no_matching_host" =>
            AppLocalization.Get("Env_Wudf_Hint_NoMatchingHost"),
        "stale_gadget_loaded" =>
            AppLocalization.Get("Env_Wudf_Hint_StaleGadget"),
        "target_arch_mismatch" =>
            AppLocalization.Get("Env_Wudf_Hint_ArchMismatch"),
        "gadget_connect_timeout" or "loaded_gadget_config_write_failed" or "module_enumeration_failed" =>
            AppLocalization.Get("Env_Wudf_Hint_ConnectTimeout"),
        _ => string.Empty
    };

    public void RefreshWudfTapAssetStatus()
    {
        if (!OperatingSystem.IsWindows())
            return;

        if (!FridaGadgetAssets.IsSupportedArchitecture(RuntimeInformation.ProcessArchitecture))
        {
            UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.UnsupportedArch, null);
        }
        else
        {
            string? dllPath = FridaGadgetAssets.FindBundledDllPath();
            if (dllPath == null)
            {
                UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.Missing, null);
            }
            else if (FridaGadgetAssets.VerifyDllHash(dllPath, out string actualSha256))
            {
                UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.Verified, actualSha256);
            }
            else
            {
                UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.HashMismatch, actualSha256);
            }
        }

        bool matched = HidOverGattLayouts.TryResolveFromFile(
            HidOverGattLayouts.DefaultModulePath,
            out var layout,
            out string hogpSha256,
            out ushort peMachine);
        bool archMismatch = peMachine != 0 &&
            peMachine != HidOverGattLayouts.ExpectedPeMachine(RuntimeInformation.ProcessArchitecture);
        UpdateUnknownHogpDllInfo(matched || archMismatch ? null : UnknownHogpDllReporter.Inspect());
        UpdateWudfHidOverGattInfo(matched, hogpSha256, matched ? layout : null, peMachine);
    }

    internal void UpdateUnknownHogpDllInfo(UnknownHogpDllInfo? info)
    {
        _unknownHogpDllInfo = info;
        _unknownHogpDllUploadStatusKind = UnknownHogpUploadStatusKind.None;
        _unknownHogpDllUploadStatusArg = null;
        NotifyWudfSummaryChanged();
    }

    internal void UpdateWudfGadgetAssetInfo(WudfGadgetAssetState state, string? actualSha256)
    {
        _wudfGadgetAssetState = state;
        _wudfGadgetActualSha256 = string.IsNullOrWhiteSpace(actualSha256) ? null : actualSha256;
        NotifyWudfSummaryChanged();
    }

    internal void UpdateWudfHidOverGattInfo(bool matched, string? dllSha256, HidOverGattLayout? layout, ushort peMachine = 0)
    {
        _wudfHidOverGattMatched = matched;
        _wudfHidOverGattSha256 = string.IsNullOrWhiteSpace(dllSha256) ? null : dllSha256;
        _wudfHidOverGattPeMachine = peMachine;
        _wudfHidOverGattLayout = matched ? layout : null;
        OnPropertyChanged(nameof(WudfHidOverGattSummaryText));
        OnPropertyChanged(nameof(WudfFriendlySummaryText));
        SyncWudfTechnicalDetailsAutoExpand();
    }

    internal void ReportWudfTapDeviceState(
        ulong bluetoothAddress,
        string deviceName,
        int? hostPid,
        WudfTapStatus status,
        string reason,
        string? sourceEntryStatus = null,
        int? win32Error = null,
        string? actualHash = null,
        DateTimeOffset? timestamp = null,
        string? loadedModulePath = null)
    {
        var now = timestamp ?? DateTimeOffset.Now;
        var existing = WudfDevices.FirstOrDefault(d => d.BluetoothAddress == bluetoothAddress);
        if (existing != null)
        {
            existing.Update(deviceName, hostPid, status, reason, sourceEntryStatus, win32Error, actualHash, now, loadedModulePath);
        }
        else
        {
            WudfDevices.Add(new WudfTapDeviceStatusItem(
                bluetoothAddress,
                deviceName,
                hostPid,
                status,
                reason,
                sourceEntryStatus ?? "unknown",
                win32Error,
                actualHash,
                now,
                loadedModulePath));
        }

        if (reason is "bundled_hash_mismatch" or "staged_hash_mismatch")
        {
            _wudfGadgetAssetState = WudfGadgetAssetState.HashMismatch;
            if (!string.IsNullOrWhiteSpace(actualHash))
            {
                _wudfGadgetActualSha256 = actualHash;
            }
        }
        else if (reason == "gadget_dll_missing")
        {
            _wudfGadgetAssetState = WudfGadgetAssetState.Missing;
        }

        if (status == WudfTapStatus.Connected &&
            !_isRestartingWudfBluetooth &&
            !WudfDevices.Any(d => d.Status == WudfTapStatus.Failed && IsBluetoothRestartRecoveryReason(d.LastReason)))
        {
            _wudfBluetoothRestartStatusText = string.Empty;
        }

        NotifyWudfSummaryChanged();
    }

    internal void RemoveWudfTapDeviceState(ulong bluetoothAddress)
    {
        var existing = WudfDevices.FirstOrDefault(d => d.BluetoothAddress == bluetoothAddress);
        if (existing == null) return;
        WudfDevices.Remove(existing);
        NotifyWudfSummaryChanged();
    }

    private void RefreshWudfTapLocalization()
    {
        foreach (var device in WudfDevices)
        {
            device.RefreshLocalization();
        }
        NotifyWudfSummaryChanged();
    }

    private void SyncWudfTechnicalDetailsAutoExpand()
    {
        bool needsAttention = HasWudfTechnicalAttention;
        if (needsAttention && !_wasWudfTechnicalAttentionActive)
        {
            IsWudfTechnicalDetailsExpanded = true;
        }
        _wasWudfTechnicalAttentionActive = needsAttention;
    }

    private void NotifyWudfSummaryChanged()
    {
        OnPropertyChanged(nameof(HasWudfDevices));
        OnPropertyChanged(nameof(ShowWudfNoDevicesHint));
        OnPropertyChanged(nameof(WudfStatusBadgeText));
        OnPropertyChanged(nameof(WudfStatusBadgeColor));
        OnPropertyChanged(nameof(WudfStatusBadgeBgColor));
        OnPropertyChanged(nameof(WudfStatusBadgeBorderColor));
        OnPropertyChanged(nameof(WudfFriendlySummaryText));
        OnPropertyChanged(nameof(WudfGadgetSummaryText));
        OnPropertyChanged(nameof(WudfHidOverGattSummaryText));
        OnPropertyChanged(nameof(WudfAssetGuidanceText));
        OnPropertyChanged(nameof(HasWudfAssetGuidance));
        OnPropertyChanged(nameof(ShowIncompleteInstallSection));
        OnPropertyChanged(nameof(IncompleteInstallMessage));
        OnPropertyChanged(nameof(ShowUnknownHogpDllSection));
        OnPropertyChanged(nameof(UnknownHogpDllSummaryText));
        OnPropertyChanged(nameof(CanReportUnknownHogpDll));
        OnPropertyChanged(nameof(UnknownHogpDllUploadStatusText));
        OnPropertyChanged(nameof(HasUnknownHogpDllUploadStatus));
        OnPropertyChanged(nameof(IsRestartingWudfBluetooth));
        OnPropertyChanged(nameof(CanRestartWudfBluetooth));
        OnPropertyChanged(nameof(ShowWudfBluetoothRestartSection));
        OnPropertyChanged(nameof(WudfBluetoothRestartButtonText));
        OnPropertyChanged(nameof(WudfBluetoothRestartStatusText));
        OnPropertyChanged(nameof(HasWudfBluetoothRestartStatus));
        SyncWudfTechnicalDetailsAutoExpand();
        OnPropertyChanged(nameof(WudfInjectionNeedsAttention));
        ReportUnknownHogpDllCommand.NotifyCanExecuteChanged();
        RestartWudfBluetoothCommand.NotifyCanExecuteChanged();
    }
}
