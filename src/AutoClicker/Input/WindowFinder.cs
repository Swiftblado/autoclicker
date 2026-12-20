using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Avalonia;

namespace AutoClicker.Input;

/// <summary>Another app's window: its title and where its inside (without title bar and borders) is, in screen pixels.</summary>
public sealed record FoundWindow(IntPtr Handle, string Title, PixelRect Inside);

/// <summary>
/// Finds other apps' windows, for macros made for a window (<see cref="Core.MacroWindow"/>).
/// Windows only; elsewhere nothing is found and such macros run where their positions say.
/// </summary>
public static class WindowFinder
{
    public static bool Supported => OperatingSystem.IsWindows();

    /// <summary>
    /// The window nearest the front whose title has <paramref name="title"/> in it (any case; empty
    /// matches any titled window), leaving out this app's own. Null when there's none.
    /// </summary>
    public static FoundWindow? Frontmost(string title) =>
        Supported ? Find(found => title.Length == 0 || found.Title.Contains(title, StringComparison.OrdinalIgnoreCase)) : null;

    /// <summary>The window nearest the front that has <paramref name="point"/> on it, leaving out this app's own.</summary>
    public static FoundWindow? At(PixelPoint point) =>
        Supported ? Find(found => Outer(found.Handle) is { } outer && outer.Contains(point)) : null;

    /// <summary>
    /// Puts the window in front, with the keyboard, restoring it first if it's minimized, and waits
    /// (half a second at most) until it is. Returns where its inside is now: restoring can move it.
    /// </summary>
    public static FoundWindow BringForward(FoundWindow window)
    {
        if (!Supported) return window;
        var handle = window.Handle;
        if (IsIconic(handle)) ShowWindow(handle, SW_RESTORE);
        if (GetForegroundWindow() != handle)
        {
            // Windows lets an app put another in front only in some cases; sharing input with the
            // window in front for a moment covers the rest.
            uint front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            uint own = GetCurrentThreadId();
            bool joined = front != 0 && front != own && AttachThreadInput(own, front, true);
            try
            {
                BringWindowToTop(handle);
                SetForegroundWindow(handle);
            }
            finally
            {
                if (joined) AttachThreadInput(own, front, false);
            }
            var clock = Stopwatch.StartNew();
            while (GetForegroundWindow() != handle && clock.ElapsedMilliseconds < 500) Thread.Sleep(10);
            Thread.Sleep(100);   // let the app take the keyboard before keys arrive
        }
        return Inside(handle) is { } inside ? window with { Inside = inside } : window;
    }

    static FoundWindow? Find(Func<FoundWindow, bool> wanted)
    {
        FoundWindow? result = null;
        uint ownProcess = (uint)Environment.ProcessId;
        // Windows are listed from the front to the back.
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || IsCloaked(handle)) return true;
            GetWindowThreadProcessId(handle, out uint process);
            if (process == ownProcess) return true;
            int length = GetWindowTextLength(handle);
            if (length == 0) return true;
            var text = new StringBuilder(length + 1);
            GetWindowText(handle, text, text.Capacity);
            // A minimized window has no inside until it's restored (BringForward does that).
            var inside = Inside(handle);
            if (inside == null && !IsIconic(handle)) return true;
            var found = new FoundWindow(handle, text.ToString(), inside ?? default);
            if (!wanted(found)) return true;
            result = found;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    static PixelRect? Inside(IntPtr handle)
    {
        if (IsIconic(handle) || !GetClientRect(handle, out var client)) return null;
        var origin = new POINT();
        if (!ClientToScreen(handle, ref origin)) return null;
        int width = client.Right - client.Left, height = client.Bottom - client.Top;
        return width > 0 && height > 0 ? new PixelRect(origin.X, origin.Y, width, height) : null;
    }

    static PixelRect? Outer(IntPtr handle) =>
        GetWindowRect(handle, out var r) && r.Right > r.Left && r.Bottom > r.Top
            ? new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;

    static bool IsCloaked(IntPtr handle) =>
        DwmGetWindowAttribute(handle, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    const int SW_RESTORE = 9;
    const int DWMWA_CLOAKED = 14;

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    delegate bool EnumWindowsProc(IntPtr handle, IntPtr lParam);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr handle, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle, out uint process);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr handle, out RECT rect);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle, out RECT rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr handle, ref POINT point);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr handle);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint attach, uint to, bool join);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out int value, int size);
}
