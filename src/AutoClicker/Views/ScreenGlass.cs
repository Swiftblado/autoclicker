using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace AutoClicker.Views;

/// <summary>
/// An invisible pane over every screen while a spot or color is picked (Windows). The mouse moves
/// over the pane instead of the app underneath, so that app sees no hover and no clicks and its
/// picture stays as it was; screen grabs look straight through the pane. The pane never takes
/// the keyboard either, so the app underneath doesn't lose focus.
/// </summary>
static class ScreenGlass
{
    /// <summary>Covers every screen, or returns null where that can't be done without showing up in grabs.</summary>
    public static IDisposable? Cover(IReadOnlyList<Avalonia.Platform.Screen> screens)
    {
        if (!OperatingSystem.IsWindows() || screens.Count == 0) return null;
        var panes = new List<Window>();
        bool ok = true;
        foreach (var screen in screens)
        {
            var pane = new Window
            {
                SystemDecorations = SystemDecorations.None,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                CanMinimize = false,
                CanResize = false,
                // Not fully clear: a fully see-through window lets the mouse fall through to what's under it.
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = screen.Bounds.Position,
                Width = screen.Bounds.Width / screen.Scaling,
                Height = screen.Bounds.Height / screen.Scaling,
                Cursor = new Cursor(StandardCursorType.Cross)
            };
            pane.Show();
            if (!LeaveOutOfGrabs(pane) || !Prepare(pane)) ok = false;
            panes.Add(pane);
        }
        if (ok) return new Lifted(panes);
        foreach (var pane in panes) pane.Close();
        return null;
    }

    /// <summary>
    /// Keeps <paramref name="window"/> from taking the keyboard when shown or clicked, so the app
    /// under it stays the active one.
    /// </summary>
    public static bool Prepare(Window window)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return false;
        long style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE));
        return true;
    }

    /// <summary>
    /// Lets the mouse go straight through <paramref name="window"/> to whatever is under it, and
    /// keeps it from taking the keyboard or showing in Alt+Tab (Windows).
    /// </summary>
    public static bool ClickThrough(Window window)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return false;
        long style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW));
        return true;
    }

    /// <summary>Leaves the window out of screen grabs (Windows 10 2004 and later). False if that isn't possible.</summary>
    public static bool LeaveOutOfGrabs(Window window, bool leaveOut = true)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            return handle != IntPtr.Zero && SetWindowDisplayAffinity(handle, leaveOut ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }
        catch (Exception) { return false; }
    }

    /// <summary>True while Esc is held down, read straight from the keyboard (Windows).</summary>
    public static bool EscapeDown() => OperatingSystem.IsWindows() && (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0;

    sealed class Lifted(List<Window> panes) : IDisposable
    {
        public void Dispose()
        {
            foreach (var pane in panes) pane.Close();
            panes.Clear();
        }
    }

    const int GWL_EXSTYLE = -20, VK_ESCAPE = 0x1B;
    const long WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80;
    const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
}
