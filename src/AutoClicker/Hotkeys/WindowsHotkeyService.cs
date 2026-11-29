using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using AutoClicker.Input;
using Avalonia.Input;

namespace AutoClicker.Hotkeys;

/// <summary>
/// Win32 RegisterHotKey. The hotkey needs a window with a message loop, so this owns a
/// hidden message-only window on its own thread. A lone Shift, Ctrl, Alt or Win can't be a
/// RegisterHotKey hotkey, so for those a low-level keyboard hook on the same thread watches for
/// the key being tapped on its own (pressed and let go with no other key in between), which
/// typing a capital letter or a shortcut never does. The hook only watches; the key still
/// reaches every other app.
/// </summary>
[SupportedOSPlatform("windows")]
sealed class WindowsHotkeyService : IHotkeyService
{
    const int HotkeyId = 1;
    const uint WM_HOTKEY = 0x0312;
    const uint WM_CLOSE = 0x0010;
    const uint WM_DESTROY = 0x0002;
    const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_WIN = 0x0008;
    const uint MOD_NOREPEAT = 0x4000;
    static readonly IntPtr HWND_MESSAGE = new(-3);

    readonly WndProcDelegate wndProc;   // kept alive for as long as the window exists
    readonly string className = "AutoClickerHotkeyWindow_" + Guid.NewGuid().ToString("N");
    Thread? thread;
    IntPtr hwnd;
    bool registered;
    string? registerError;
    IntPtr hook;
    readonly HookProc hookProc;   // kept alive for as long as the hook exists
    uint tapVk;          // the modifier key watched for a tap, or 0
    bool tapArmed;       // it's down and nothing else has been pressed since

    public event Action? Pressed;

    public WindowsHotkeyService()
    {
        wndProc = WindowProc;
        hookProc = KeyboardHook;
    }

    public bool TryRegister(Key key, Modifiers modifiers, out string? error)
    {
        Unregister();
        if (!KeyMap.TryGet(key, out var codes))
        {
            error = "That key can't be used as a hotkey.";
            return false;
        }

        using var ready = new ManualResetEventSlim(false);
        // A modifier on its own (its own flag aside) is watched for a tap instead of registered.
        bool tap = KeyMap.ModifierOf(key) != Modifiers.None && (modifiers & ~KeyMap.ModifierOf(key)) == Modifiers.None;
        thread = new Thread(() => MessageLoop(codes.WindowsVk, WindowsModifiers(modifiers), tap, ready))
        {
            IsBackground = true,
            Name = "AutoClicker.Hotkey"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(2000);

        error = registerError;
        return registered;
    }

    void MessageLoop(ushort vk, uint modifierFlags, bool tap, ManualResetEventSlim ready)
    {
        var wndClass = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = className
        };

        try
        {
            if (RegisterClassEx(ref wndClass) == 0)
            {
                registerError = "Couldn't create the hotkey window.";
                return;
            }

            hwnd = CreateWindowEx(0, className, className, 0, 0, 0, 0, 0,
                HWND_MESSAGE, IntPtr.Zero, wndClass.hInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                registerError = "Couldn't create the hotkey window.";
                return;
            }

            if (tap)
            {
                tapVk = vk;
                tapArmed = false;
                hook = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(null), 0);
                registered = hook != IntPtr.Zero;
                if (!registered) registerError = "Windows wouldn't let the app watch that key";
            }
            else registered = RegisterHotKey(hwnd, HotkeyId, MOD_NOREPEAT | modifierFlags, vk);
            if (!registered && registerError == null)
                registerError = "another app is already using it";
        }
        finally
        {
            ready.Set();
        }

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }

        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        else if (registered) UnregisterHotKey(hwnd, HotkeyId);
        if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
        UnregisterClass(className, wndClass.hInstance);
        hwnd = IntPtr.Zero;
        registered = false;
    }

    static uint WindowsModifiers(Modifiers modifiers) =>
        (modifiers.HasFlag(Modifiers.Control) ? MOD_CONTROL : 0) | (modifiers.HasFlag(Modifiers.Shift) ? MOD_SHIFT : 0) |
        (modifiers.HasFlag(Modifiers.Alt) ? MOD_ALT : 0) | (modifiers.HasFlag(Modifiers.Meta) ? MOD_WIN : 0);

    IntPtr WindowProc(IntPtr window, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            Pressed?.Invoke();
            return IntPtr.Zero;
        }
        if (msg == WM_DESTROY)
        {
            // Without this the GetMessage loop below would never return.
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return DefWindowProc(window, msg, wParam, lParam);
    }

    /// <summary>
    /// Fires on a tap of the watched modifier: down, then up, with no other key in between. Input
    /// the app sends itself (marked injected) is ignored, so a run pressing Shift can't trigger it.
    /// </summary>
    IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if ((data.flags & LLKHF_INJECTED) == 0)
            {
                int message = wParam.ToInt32();
                bool down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool up = message is WM_KEYUP or WM_SYSKEYUP;
                if (data.vkCode == tapVk)
                {
                    if (down && !tapArmed) tapArmed = true;   // key repeat while held changes nothing
                    else if (up && tapArmed)
                    {
                        tapArmed = false;
                        Pressed?.Invoke();
                    }
                }
                else if (down) tapArmed = false;   // part of a shortcut, not a tap
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    const uint LLKHF_INJECTED = 0x10;

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    public void Unregister()
    {
        var current = thread;
        if (current == null) return;
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        current.Join(1000);
        thread = null;
        registerError = null;
    }

    public void Dispose() => Unregister();

    delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int ptX, ptY;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ushort RegisterClassEx(ref WNDCLASSEX wndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool UnregisterClass(string className, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr hInstance, IntPtr param);

    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetMessage(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string? moduleName);
}
