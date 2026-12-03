using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AutoClicker.Updates;

/// <summary>
/// An app opened from where it was downloaded is run by macOS from a hidden, read-only copy
/// (App Translocation). The Security framework can say where the real one is.
/// </summary>
static class MacTranslocation
{
    const string Security = "/System/Library/Frameworks/Security.framework/Security";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <summary>The real path of a translocated app, or null if it can't be found out.</summary>
    public static string? OriginalPath(string translocated)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(translocated);
            IntPtr url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, bytes, bytes.Length, true);
            if (url == IntPtr.Zero) return null;
            try
            {
                IntPtr original = SecTranslocateCreateOriginalPathForURL(url, IntPtr.Zero);
                if (original == IntPtr.Zero) return null;
                try
                {
                    var buffer = new byte[4096];
                    if (!CFURLGetFileSystemRepresentation(original, true, buffer, buffer.Length)) return null;
                    int length = Array.IndexOf(buffer, (byte)0);
                    string path = Encoding.UTF8.GetString(buffer, 0, length < 0 ? buffer.Length : length).TrimEnd('/');
                    return path.Length == 0 || path.Contains("/AppTranslocation/", StringComparison.Ordinal) ? null : path;
                }
                finally
                {
                    CFRelease(original);
                }
            }
            finally
            {
                CFRelease(url);
            }
        }
        catch (Exception) { return null; }   // older macOS or a missing symbol: fall back
    }

    [DllImport(CoreFoundation)]
    static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] buffer, nint length,
        [MarshalAs(UnmanagedType.I1)] bool isDirectory);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool CFURLGetFileSystemRepresentation(IntPtr url, [MarshalAs(UnmanagedType.I1)] bool resolveAgainstBase,
        byte[] buffer, nint maxLength);

    [DllImport(CoreFoundation)]
    static extern void CFRelease(IntPtr cf);

    [DllImport(Security)]
    static extern IntPtr SecTranslocateCreateOriginalPathForURL(IntPtr translocatedPath, IntPtr error);
}
