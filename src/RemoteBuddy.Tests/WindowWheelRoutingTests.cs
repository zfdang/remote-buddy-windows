// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class WindowWheelRoutingTests
{
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint extendedStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowWheelReachesNestedEditWithoutTakingFocus(bool mirrored)
    {
        const uint popup = 0x80000000, child = 0x40000000, visible = 0x10000000;
        const uint noActivate = 0x08000000, toolWindow = 0x80, layoutRtl = 0x00400000;
        const uint wheel = 0x020A, remove = 1;
        // Use our own off-screen HWNDs and thread queue. Never target the user's desktop.
        var root = CreateWindowExW(noActivate | toolWindow, "STATIC", "", popup | visible,
            -8000, -8000, 400, 200, 0, 0, 0, 0);
        Assert.NotEqual(0, root);
        try
        {
            var pane = CreateWindowExW(mirrored ? layoutRtl : 0, "STATIC", "", child | visible,
                25, 20, 220, 160, root, 0, 0, 0);
            Assert.NotEqual(0, pane);
            // Center is at x=175 in the pane, or about 45 after mirroring.
            var edit = CreateWindowExW(0, "EDIT", "", child | visible,
                mirrored ? 20 : 150, 40, 50, 80, pane, 0, 0, 0);
            Assert.NotEqual(0, edit);

            int reads = 0;
            Assert.False(NativeInputSender.PostWindowWheel(3, () => ++reads == 1 ? root : 0));
            Assert.False(PeekMessageW(out _, root, wheel, wheel, remove));
            Assert.True(NativeInputSender.PostWindowWheel(-3, () => root));
            Assert.True(PeekMessageW(out var message, root, wheel, wheel, remove));
            Assert.Equal(edit, message.Window);
            Assert.Equal(-360, (int)(short)(message.WParam >> 16));
            Assert.False(PeekMessageW(out _, root, wheel, wheel, remove));
        }
        finally
        {
            DestroyWindow(root);
        }
    }
}
