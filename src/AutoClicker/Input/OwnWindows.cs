using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;

namespace AutoClicker.Input;

/// <summary>
/// Keeps the app's own windows from catching a run's clicks. When a click or drag is about to
/// land on an Auto Clicker window (it's always on top, say, and covers the button the macro
/// aims at), every app window is moved off the screen for that gesture and put back right
/// after. Clicks anywhere else leave the windows alone. Windows only; elsewhere it does nothing.
/// </summary>
public static class OwnWindows
{
    /// <summary>Set by the app at startup. Off in tests, which have no windows of their own to move.</summary>
    public static bool Enabled { get; set; }

    /// <summary>How long the windows stay away after a gesture, so fast clicks don't make them flicker.</summary>
    const int LingerMs = 150;
    /// <summary>The longest wait for the windows to actually leave before clicking anyway.</summary>
    const int LeaveTimeoutMs = 300;
    const int Away = -32000;

    static readonly object gate = new();
    static readonly List<(IntPtr Handle, int X, int Y)> moved = [];
    static readonly Timer restoreTimer = new(_ => Restore());
    static readonly uint ownProcess = (uint)Environment.ProcessId;

    /// <summary>
    /// Call just before pressing a button at <paramref name="points"/>. If any of them is on an
    /// app window, the windows move away (and this waits until they're gone). Dispose it once the
    /// button is let go; the windows come back a moment later. Null when nothing had to move.
    /// </summary>
    public static IDisposable? StepAside(params PixelPoint[] points)
    {
        if (!Enabled || !OperatingSystem.IsWindows()) return null;
        lock (gate)
        {
            restoreTimer.Change(Timeout.Infinite, Timeout.Infinite);
            if (moved.Count == 0)
            {
                if (!points.Any(IsOurs)) return null;
                MoveAway();
                var clock = Stopwatch.StartNew();
                while (points.Any(IsOurs) && clock.ElapsedMilliseconds < LeaveTimeoutMs) Thread.Sleep(5);
            }
            return new Lease();
        }
    }

    sealed class Lease : IDisposable
    {
        int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) != 0) return;
            lock (gate) restoreTimer.Change(LingerMs, Timeout.Infinite);
        }
    }

    static bool IsOurs(PixelPoint point)
    {
        var window = WindowFromPoint(new POINT { X = point.X, Y = point.Y });
        if (window == IntPtr.Zero) return false;
        var root = GetAncestor(window, GA_ROOT);
        GetWindowThreadProcessId(root == IntPtr.Zero ? window : root, out uint process);
        return process == ownProcess;
    }

    static void MoveAway()
    {
        var windows = new List<IntPtr>();
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out uint process);
            if (process == ownProcess && IsWindowVisible(handle) && !IsIconic(handle)) windows.Add(handle);
            return true;
        }, IntPtr.Zero);

        foreach (var handle in windows)
        {
            if (!GetWindowRect(handle, out var rect) || rect.Left <= -20000) continue;   // already parked (a pick)
            moved.Add((handle, rect.Left, rect.Top));
            // Async, so a busy UI thread can't hold the run up; the wait above checks it's gone.
            SetWindowPos(handle, IntPtr.Zero, Away, Away, 0, 0, MoveFlags);
        }
    }

    static void Restore()
    {
        lock (gate)
        {
            foreach (var (handle, x, y) in moved)
                if (IsWindow(handle)) SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, MoveFlags);
            moved.Clear();
        }
    }

    const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_ASYNCWINDOWPOS = 0x4000;
    const uint MoveFlags = SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS;
    const uint GA_ROOT = 2;

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    delegate bool EnumWindowsProc(IntPtr handle, IntPtr param);

    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
