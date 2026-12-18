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
	
	[DllImport("user32.dll", SetLastError = true, EntryPoint = "SendInput")]
	private static extern uint SendInputNative(uint nInputs, ref INPUT pinputs, int cbSize);
	
	[DllImport("user32.dll", EntryPoint = "GetSystemMetrics")]
	private static extern int GetSystemMetricsNative(int nIndex);
	
	[DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
	private static extern uint MapVirtualKeyNative(uint uCode, uint uMapType);
	
	public static void BeginHighResolutionTimers() => timeBeginPeriod(1);
	public static void EndHighResolutionTimers() => timeBeginPeriod(1);
	
	public static uint SendInput(INPUT input) => SendInputNative(1, ref input, Marshal.SizeOf<INPUT>());
	
	public static int GetSystemMetrics(int index) => GetSystemMetricsNative(index);
	
	public static uint MapVirtualKey(uint code, uint mapType) => MapVirtualKeyNative(code, mapType);

	public static void EnablePerMonitorDpiAwareness()
	{
		if (SetProcessDpiAwarenessContext(PerMonitorAwareV2))
			return;

		int error = Marshal.GetLastWin32Error();

		// error 5 means access denied, which usually just means it was already set. not worth complaining about
		if (error != 5)
			Console.WriteLine($"[warn] Could not enable per-monitor DPI awareness (Win32 {error})");
	}
	
	[StructLayout(LayoutKind.Sequential)]
	public struct INPUT
	{
		public uint type;
		public InputUnion Union;
	}
	
	[StructLayout(LayoutKind.Explicit)]
	public struct InputUnion
	{
		[FieldOffset(0)]
		public MOUSEINPUT Mouse;
		
		[FieldOffset(0)]
		public KEYBDINPUT Keyboard;
		
		[FieldOffset(0)]
		public HARDWAREINPUT Hardware;
	}
	
	[StructLayout(LayoutKind.Sequential)]
	public struct MOUSEINPUT
	{
		public int dx;
		public int dy;
		public uint mouseData;
		public uint dwFlags;
		public uint time;
		public IntPtr dwExtraInfo;
	}
	
	[StructLayout(LayoutKind.Sequential)]
	public struct KEYBDINPUT
	{
		public ushort wVk;
		public ushort wScan;
		public uint dwFlags;
		public uint time;
		public IntPtr dwExtraInfo;
	}
	
	[StructLayout(LayoutKind.Sequential)]
	public struct HARDWAREINPUT
	{
		public uint uMsg;
		public ushort wParamL;
		public ushort wParamH;
	}
}
