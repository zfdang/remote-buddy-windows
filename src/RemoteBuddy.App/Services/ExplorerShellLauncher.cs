// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.Services;

internal static class ExplorerShellLauncher
{
    private const int DesktopWindowClass = 8; // SWC_DESKTOP
    private const int NeedDispatch = 1; // SWFO_NEEDDISPATCH
    private const uint ViewBackground = 0; // SVGIO_BACKGROUND
    private const int ShowNormal = 1; // SW_SHOWNORMAL
    internal const int ShowNoActivate = 4; // SW_SHOWNOACTIVATE
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationTypeInfoClass = 18;
    private const int TokenElevationInfoClass = 20;

    internal enum TokenElevationType : uint
    {
        Default = 1,
        Full = 2,
        Limited = 3
    }

    internal readonly record struct TokenElevationState(bool IsElevated, TokenElevationType ElevationType);

    // UAC split tokens are absent for built-in Administrator (FilterAdministratorToken=0)
    // and EnableLUA=0; in those sessions Explorer's Default token is the normal desktop token.
    internal static bool IsDesktopShellSplitTokenElevated(TokenElevationState desktopState) =>
        desktopState.IsElevated && desktopState.ElevationType != TokenElevationType.Default;

    private static readonly Guid TopLevelBrowserService = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid DispatchInterface = new("00020400-0000-0000-C000-000000000046");

    public static bool IsCurrentProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        return IsElevated(identity.AccessToken);
    }

    public static void Open(string target, string? arguments = null, int showCommand = ShowNormal)
    {
        // Mapping actions and their test buttons run on the WPF STA thread.
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException(AppLocalization.Get("Service_Explorer_ThreadError"));

        // Get the desktop view's Shell application so the launch runs inside Explorer.
        // https://learn.microsoft.com/windows/win32/shell/samples-execinexplorer
        object shellWindows = new ShellWindows();
        object? desktop = null;
        object? browser = null;
        IShellView? view = null;
        object? background = null;
        object? shell = null;
        try
        {
            object? location = null;
            object? root = null;
            desktop = ((IShellWindows)shellWindows).FindWindowSW(
                ref location, ref root, DesktopWindowClass, out int window, NeedDispatch);
            if (desktop == null || window == 0)
                throw new InvalidOperationException(AppLocalization.Get("Service_Explorer_NotFound"));

            EnsureDesktopIsUnelevated(new IntPtr(window));

            var browserInterface = typeof(IShellBrowser).GUID;
            browser = ((IComServiceProvider)desktop).QueryService(in TopLevelBrowserService, in browserInterface);
            view = ((IShellBrowser)browser).QueryActiveShellView();
            background = view.GetItemObject(ViewBackground, in DispatchInterface);
            shell = ((IShellFolderViewDual)background).Application;
            ((IShellDispatch2)shell).ShellExecute(target, arguments ?? "", "", "", showCommand);
        }
        finally
        {
            if (shell != null) Marshal.ReleaseComObject(shell);
            if (background != null) Marshal.ReleaseComObject(background);
            if (view != null) Marshal.ReleaseComObject(view);
            if (browser != null) Marshal.ReleaseComObject(browser);
            if (desktop != null) Marshal.ReleaseComObject(desktop);
            Marshal.ReleaseComObject(shellWindows);
        }
    }

    private static void EnsureDesktopIsUnelevated(IntPtr window)
    {
        if (GetWindowThreadProcessId(window, out uint processId) == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not find the desktop Shell process.");

        using var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not open the desktop Shell process.");

        if (!OpenProcessToken(process, TokenQuery, out var token))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not open the desktop Shell token.");

        using (token)
        {
            TokenElevationState desktopState = ReadTokenElevationState(token);
            if (IsDesktopShellSplitTokenElevated(desktopState))
            {
                string processName = TryReadProcessBasename(process) ?? "unknown";
                TokenElevationState? currentState = TryReadCurrentProcessElevationState();
                AppLogger.Warn(
                    $"Desktop Shell is elevated with a UAC split token: hwnd=0x{window.ToInt64():X} pid={processId} process={processName} " +
                    $"desktopElevated={desktopState.IsElevated} desktopElevationType={desktopState.ElevationType} ({(uint)desktopState.ElevationType}) " +
                    $"currentElevated={currentState?.IsElevated.ToString() ?? "unknown"} " +
                    $"currentElevationType={(currentState is { } cs ? $"{cs.ElevationType} ({(uint)cs.ElevationType})" : "unknown")}",
                    nameof(ExplorerShellLauncher));
                throw new InvalidOperationException(AppLocalization.Get("Service_Explorer_Elevated"));
            }

            if (desktopState.IsElevated)
            {
                string processName = TryReadProcessBasename(process) ?? "unknown";
                TokenElevationState? currentState = TryReadCurrentProcessElevationState();
                AppLogger.Info(
                    $"Desktop Shell runs without a UAC split token; proceeding via Explorer: hwnd=0x{window.ToInt64():X} pid={processId} process={processName} " +
                    $"desktopElevated={desktopState.IsElevated} desktopElevationType={desktopState.ElevationType} ({(uint)desktopState.ElevationType}) " +
                    $"currentElevated={currentState?.IsElevated.ToString() ?? "unknown"} " +
                    $"currentElevationType={(currentState is { } cs ? $"{cs.ElevationType} ({(uint)cs.ElevationType})" : "unknown")}",
                    nameof(ExplorerShellLauncher));
            }
        }
    }

    private static bool IsElevated(SafeAccessTokenHandle token)
    {
        if (!GetTokenInformation(token, TokenElevationInfoClass, out uint elevated, sizeof(uint), out _))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not check token elevation.");

        return elevated != 0;
    }

    private static TokenElevationState ReadTokenElevationState(SafeAccessTokenHandle token)
    {
        bool isElevated = IsElevated(token);
        if (!GetTokenInformation(token, TokenElevationTypeInfoClass, out uint elevationType, sizeof(uint), out _))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not check token elevation type.");

        return new TokenElevationState(isElevated, (TokenElevationType)elevationType);
    }

    private static TokenElevationState? TryReadCurrentProcessElevationState()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            return ReadTokenElevationState(identity.AccessToken);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryReadProcessBasename(SafeProcessHandle process)
    {
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        bool found = QueryFullProcessImageNameW(process, 0, path, ref length);
        if (!found && Marshal.GetLastPInvokeError() == 122)
        {
            path.EnsureCapacity(32768);
            length = path.Capacity;
            found = QueryFullProcessImageNameW(process, 0, path, ref length);
        }

        if (!found || length <= 0)
            return null;

        string fileName = Path.GetFileName(path.ToString(0, length));
        return string.IsNullOrWhiteSpace(fileName) ? null : fileName;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, int flags, StringBuilder path, ref int length);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, out uint information, uint length, out uint returnLength);

    [ComImport, Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")]
    private class ShellWindows;

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IShellWindows
    {
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW(
            [In, MarshalAs(UnmanagedType.Struct)] ref object? location,
            [In, MarshalAs(UnmanagedType.Struct)] ref object? root,
            int windowClass,
            out int window,
            int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComServiceProvider
    {
        [return: MarshalAs(UnmanagedType.Interface)]
        object QueryService(in Guid service, in Guid interfaceId);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        // Keep the two IOleWindow and ten IShellBrowser slots before QueryActiveShellView.
        void Reserved01();
        void Reserved02();
        void Reserved03();
        void Reserved04();
        void Reserved05();
        void Reserved06();
        void Reserved07();
        void Reserved08();
        void Reserved09();
        void Reserved10();
        void Reserved11();
        void Reserved12();
        IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        // Keep the two IOleWindow and ten IShellView slots before GetItemObject.
        void Reserved01();
        void Reserved02();
        void Reserved03();
        void Reserved04();
        void Reserved05();
        void Reserved06();
        void Reserved07();
        void Reserved08();
        void Reserved09();
        void Reserved10();
        void Reserved11();
        void Reserved12();

        [return: MarshalAs(UnmanagedType.Interface)]
        object GetItemObject(uint aspect, in Guid interfaceId);
    }

    [ComImport, Guid("E7A1AF80-4D96-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IShellFolderViewDual
    {
        object Application { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    }

    [ComImport, Guid("A4C6892C-3BA9-11D2-9DEA-00C04FB16162"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IShellDispatch2
    {
        void ShellExecute(
            [MarshalAs(UnmanagedType.BStr)] string file,
            [MarshalAs(UnmanagedType.Struct)] object arguments,
            [MarshalAs(UnmanagedType.Struct)] object directory,
            [MarshalAs(UnmanagedType.Struct)] object operation,
            [MarshalAs(UnmanagedType.Struct)] object show);
    }
}
