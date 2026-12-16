using System.Runtime.InteropServices;

namespace DeskLink.Host.Interop;

internal static partial class NativeMethods
{
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    public static void EnablePerMonitorDpiAwareness()
    {
        if(SetProcessDpiAwarenessContext(PerMonitorAwareV2))
            return;
        
        int error = Marshal.GetLastWin32Error();

        if(error != 5)
            Console.WriteLine($"[warn] Could not enable per-monitor DPI awareness (Win32 {error})");
    }
}