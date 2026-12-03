using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AutoClicker.Input;

/// <summary>
/// Getting macOS to grant the Accessibility permission to this exact copy of the app.
/// The permission is tied to the app's signature. When Auto Clicker is already in the list but
/// switched on for an older copy (a version signed differently), the switch looks on while macOS
/// still refuses this copy, and flicking it off and on doesn't help. Clearing the entry and
/// asking again puts this copy in the list instead.
/// </summary>
static class MacAccessibility
{
    public const string BundleId = "com.github.swiftblado.autoclicker";
    const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <summary>
    /// Clears Auto Clicker's entry (which may belong to an older copy), then has macOS ask for
    /// the permission for this copy, which adds it to the list. Best effort; each part may fail
    /// quietly, and the caller opens the settings page either way.
    /// </summary>
    public static void ResetAndAsk()
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            var info = new ProcessStartInfo("/usr/bin/tccutil") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var arg in new[] { "reset", "Accessibility", BundleId }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            process?.WaitForExit(5000);
        }
        catch (Exception) { }
        Ask();
    }

    /// <summary>AXIsProcessTrustedWithOptions with the prompt option: macOS shows its own request.</summary>
    static void Ask()
    {
        try
        {
            IntPtr hiServices = NativeLibrary.Load(ApplicationServices);
            IntPtr foundation = NativeLibrary.Load(CoreFoundation);
            // These are exported variables: read the CFStringRef / CFBooleanRef they hold.
            IntPtr promptKey = Marshal.ReadIntPtr(NativeLibrary.GetExport(hiServices, "kAXTrustedCheckOptionPrompt"));
            IntPtr yes = Marshal.ReadIntPtr(NativeLibrary.GetExport(foundation, "kCFBooleanTrue"));
            // The callback tables are passed by address.
            IntPtr keyCallbacks = NativeLibrary.GetExport(foundation, "kCFTypeDictionaryKeyCallBacks");
            IntPtr valueCallbacks = NativeLibrary.GetExport(foundation, "kCFTypeDictionaryValueCallBacks");
            IntPtr options = CFDictionaryCreate(IntPtr.Zero, [promptKey], [yes], 1, keyCallbacks, valueCallbacks);
            if (options == IntPtr.Zero) return;
            try { AXIsProcessTrustedWithOptions(options); }
            finally { CFRelease(options); }
        }
        catch (Exception) { }
    }

    [DllImport(ApplicationServices)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool AXIsProcessTrustedWithOptions(IntPtr options);

    [DllImport(CoreFoundation)]
    static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, nint count,
        IntPtr keyCallBacks, IntPtr valueCallBacks);

    [DllImport(CoreFoundation)]
    static extern void CFRelease(IntPtr cf);
}
