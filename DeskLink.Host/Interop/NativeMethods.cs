using System.Runtime.InteropServices;

namespace DeskLink.Host.Interop;

/// <summary>
/// Holds the native Win32 functions used by the host.
/// </summary>
internal static partial class NativeMethods
{
	// -4 is the magic value for per-monitor v2 dpi awareness. don't ask
	private static readonly IntPtr PerMonitorAwareV2 = new(-4);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

	[DllImport("winmm.dll")]
	private static extern uint timeBeginPeriod(uint uPeriod);
	
	[DllImport("winmm.dll")]
	private static extern uint timeEndPeriod(uint uPeriod);
	
	public static void BeginHighResolutionTimers() => timeBeginPeriod(1);
	public static void EndHighResolutionTimers() => timeBeginPeriod(1);

	public static void EnablePerMonitorDpiAwareness()
	{
		if (SetProcessDpiAwarenessContext(PerMonitorAwareV2))
			return;

		int error = Marshal.GetLastWin32Error();

		// error 5 means access denied, which usually just means it was already set. not worth complaining about
		if (error != 5)
			Console.WriteLine($"[warn] Could not enable per-monitor DPI awareness (Win32 {error})");
	}
}
