using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Avalonia;
using Avalonia.Input;

namespace AutoClicker.Input;

/// <summary>Sends input through the Win32 SendInput API.</summary>
[SupportedOSPlatform("windows")]
sealed class WindowsInputBackend : IInputBackend
{
    public bool IsAvailable => true;
    public string? UnavailableReason => null;

    public void SendClick(ClickButton button, int clickCount, int holdMs)
    {
        (uint down, uint up) = button switch
        {
            ClickButton.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            ClickButton.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
        };

        if (holdMs <= 0)
        {
            var inputs = new INPUT[clickCount * 2];
            for (int i = 0; i < clickCount; i++)
            {
                inputs[i * 2] = MouseInput(down);
                inputs[i * 2 + 1] = MouseInput(up);
            }
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            return;
        }

        for (int i = 0; i < clickCount; i++)
        {
            SendInput(1, [MouseInput(down)], Marshal.SizeOf<INPUT>());
            Thread.Sleep(holdMs);
            SendInput(1, [MouseInput(up)], Marshal.SizeOf<INPUT>());
        }
    }

    public void SendMouseButton(ClickButton button, bool down)
    {
        uint flags = (button, down) switch
        {
            (ClickButton.Right, true) => MOUSEEVENTF_RIGHTDOWN,
            (ClickButton.Right, false) => MOUSEEVENTF_RIGHTUP,
            (ClickButton.Middle, true) => MOUSEEVENTF_MIDDLEDOWN,
            (ClickButton.Middle, false) => MOUSEEVENTF_MIDDLEUP,
            (_, true) => MOUSEEVENTF_LEFTDOWN,
            (_, false) => MOUSEEVENTF_LEFTUP
        };
        SendInput(1, [MouseInput(flags)], Marshal.SizeOf<INPUT>());
    }

    public void SendKey(Key key, bool down)
    {
        if (!KeyMap.TryGet(key, out var codes)) return;

        var input = new INPUT { type = INPUT_KEYBOARD };
        input.U.ki.wVk = codes.WindowsVk;
        input.U.ki.wScan = (ushort)MapVirtualKey(codes.WindowsVk, 0);
        uint flags = 0;
        if (IsExtended(key)) flags |= KEYEVENTF_EXTENDEDKEY;
        if (!down) flags |= KEYEVENTF_KEYUP;
        input.U.ki.dwFlags = flags;
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    public void SendScroll(int up, int right)
    {
        // One notch is 120 (WHEEL_DELTA); each notch goes as its own event, like a real wheel.
        for (int i = 0; i < Math.Abs(up); i++)
        {
            var wheel = MouseInput(MOUSEEVENTF_WHEEL);
            wheel.U.mi.mouseData = unchecked((uint)(up > 0 ? WHEEL_DELTA : -WHEEL_DELTA));
            SendInput(1, [wheel], Marshal.SizeOf<INPUT>());
        }
        for (int i = 0; i < Math.Abs(right); i++)
        {
            var wheel = MouseInput(MOUSEEVENTF_HWHEEL);
            wheel.U.mi.mouseData = unchecked((uint)(right > 0 ? WHEEL_DELTA : -WHEEL_DELTA));
            SendInput(1, [wheel], Marshal.SizeOf<INPUT>());
        }
    }

    public PixelPoint GetCursorPosition() =>
        GetCursorPos(out var p) ? new PixelPoint(p.X, p.Y) : default;

    /// <summary>
    /// Puts the cursor on <paramref name="point"/> so that games see it there too. Some games
    /// (Roblox among them) ignore a cursor that jumps, whether by SetCursorPos or by absolute
    /// mouse input: they update where they think the mouse is only when it moves relatively, as
    /// a real mouse does, and then read where the cursor really is. Without that, a button under
    /// the cursor never counts as hovered and ignores the click, however long the cursor rests
    /// on it. So after the jump the cursor goes one step aside and back as relative movement.
    /// </summary>
    public void SetCursorPosition(PixelPoint point)
    {
        int left = GetSystemMetrics(SM_XVIRTUALSCREEN), top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int width = GetSystemMetrics(SM_CXVIRTUALSCREEN), height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (width > 1 && height > 1)
        {
            var move = MouseInput(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK | MOUSEEVENTF_MOVE_NOCOALESCE);
            // Windows takes pixel = normalized × size / 65536, rounded down; rounding up here lands on it exactly.
            move.U.mi.dx = (int)(((long)(point.X - left) * 65536 + width - 1) / width);
            move.U.mi.dy = (int)(((long)(point.Y - top) * 65536 + height - 1) / height);
            SendInput(1, [move], Marshal.SizeOf<INPUT>());
        }
        SetCursorPos(point.X, point.Y);

        // Step away from the screen's right edge, so the step out isn't stopped there.
        int step = point.X + 1 < left + Math.Max(width, 1) ? 1 : -1;
        SendMouseMove(step, 0);
        SendMouseMove(-step, 0);
        // Pointer acceleration could leave the cursor a pixel off; put it back on the exact pixel.
        SetCursorPos(point.X, point.Y);
    }

    /// <summary>
    /// Relative motion: Windows hands it to raw-input readers (games) as is; the cursor itself
    /// moves by it with the user's pointer speed applied.
    /// </summary>
    public void SendMouseMove(int right, int down)
    {
        var move = MouseInput(MOUSEEVENTF_MOVE | MOUSEEVENTF_MOVE_NOCOALESCE);
        move.U.mi.dx = right;
        move.U.mi.dy = down;
        SendInput(1, [move], Marshal.SizeOf<INPUT>());
    }

    public void Dispose() { }

    static bool IsExtended(Key key) => key is Key.Insert or Key.Delete or Key.Home or Key.End
        or Key.PageUp or Key.PageDown or Key.Left or Key.Right or Key.Up or Key.Down
        or Key.NumLock or Key.Divide or Key.PrintScreen
        or Key.RightCtrl or Key.RightAlt or Key.LWin or Key.RWin;

    static INPUT MouseInput(uint flags)
    {
        var input = new INPUT { type = INPUT_MOUSE };
        input.U.mi.dwFlags = flags;
        return input;
    }

    const uint INPUT_MOUSE = 0;
    const uint INPUT_KEYBOARD = 1;
    const uint MOUSEEVENTF_MOVE = 0x0001;
    const uint MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x1000;
    const int WHEEL_DELTA = 120;
    const uint MOUSEEVENTF_MOVE_NOCOALESCE = 0x2000;
    const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    const uint MOUSEEVENTF_LEFTUP = 0x0004;
    const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    const uint KEYEVENTF_KEYUP = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
}
