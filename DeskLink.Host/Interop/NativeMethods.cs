using System.Runtime.InteropServices;

namespace DeskLink.Host.Interop;

/// <summary>
/// Holds the native Win32 functions used by the host.
/// </summary>
internal static partial class NativeMethods
{
	// -4 is the magic value for per-monitor v2 dpi awareness. don't ask
	private static readonly IntPtr PerMonitorAwareV2 = new(-4);

	[LibraryImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool SetProcessDpiAwarenessContext(IntPtr value);

	[LibraryImport("winmm.dll")]
	private static partial uint timeBeginPeriod(uint uPeriod);

	[LibraryImport("winmm.dll")]
	private static partial uint timeEndPeriod(uint uPeriod);

	[LibraryImport("user32.dll", EntryPoint = "SendInput", SetLastError = true)]
	private static partial uint SendInputNative(uint nInputs, ref INPUT pinputs, int cbSize);

	[LibraryImport("user32.dll", EntryPoint = "GetSystemMetrics")]
	private static partial int GetSystemMetricsNative(int nIndex);

	[LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
	private static partial uint MapVirtualKeyNative(uint uCode, uint uMapType);

	[LibraryImport("user32.dll", EntryPoint = "OpenClipboard", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool OpenClipboardNative(IntPtr hWndNewOwner);

	[LibraryImport("user32.dll", EntryPoint = "CloseClipboard", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool CloseClipboardNative();

	[LibraryImport("user32.dll", EntryPoint = "EmptyClipboard", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool EmptyClipboardNative();

	[LibraryImport("user32.dll", EntryPoint = "GetClipboardData", SetLastError = true)]
	private static partial IntPtr GetClipboardDataNative(uint uFormat);

	[LibraryImport("user32.dll", EntryPoint = "SetClipboardData", SetLastError = true)]
	private static partial IntPtr SetClipboardDataNative(uint uFormat, IntPtr hMem);

	[LibraryImport("user32.dll", EntryPoint = "GetClipboardSequenceNumber")]
	private static partial uint GetClipboardSequenceNumberNative();

	[LibraryImport("kernel32.dll", EntryPoint = "GlobalAlloc", SetLastError = true)]
	private static partial IntPtr GlobalAllocNative(uint uFlags, nuint dwBytes);

	[LibraryImport("kernel32.dll", EntryPoint = "GlobalLock", SetLastError = true)]
	private static partial IntPtr GlobalLockNative(IntPtr hMem);

	[LibraryImport("kernel32.dll", EntryPoint = "GlobalUnlock", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool GlobalUnlockNative(IntPtr hMem);

	[LibraryImport("kernel32.dll", EntryPoint = "GlobalSize", SetLastError = true)]
	private static partial nuint GlobalSizeNative(IntPtr hMem);

	[LibraryImport("kernel32.dll", EntryPoint = "GlobalFree", SetLastError = true)]
	private static partial IntPtr GlobalFreeNative(IntPtr hMem);

	public static void BeginHighResolutionTimers()
	{
		uint result = timeBeginPeriod(1);

		if (result != 0)
			Console.WriteLine($"[warn] Could not enable high-resolution timers (MMRESULT {result})");
	}
	
	public static void EndHighResolutionTimers()
	{
		uint result = timeEndPeriod(1);

		if (result != 0)
			Console.WriteLine($"[warn] Could not disable high-resolution timers (MMRESULT {result})");
	}

	public static uint SendInput(INPUT input) => SendInputNative(1, ref input, Marshal.SizeOf<INPUT>());

	public static int GetSystemMetrics(int index) => GetSystemMetricsNative(index);

	public static uint MapVirtualKey(uint code, uint mapType) => MapVirtualKeyNative(code, mapType);

	public static bool OpenClipboard(IntPtr owner) => OpenClipboardNative(owner);

	public static bool CloseClipboard() => CloseClipboardNative();

	public static bool EmptyClipboard() => EmptyClipboardNative();

	public static IntPtr GetClipboardData(uint format) => GetClipboardDataNative(format);

	public static IntPtr SetClipboardData(uint format, IntPtr memory) => SetClipboardDataNative(format, memory);

	public static uint GetClipboardSequenceNumber() => GetClipboardSequenceNumberNative();

	public static IntPtr GlobalAlloc(uint flags, nuint bytes) => GlobalAllocNative(flags, bytes);

	public static IntPtr GlobalLock(IntPtr memory) => GlobalLockNative(memory);

	public static bool GlobalUnlock(IntPtr memory) => GlobalUnlockNative(memory);

	public static nuint GlobalSize(IntPtr memory) => GlobalSizeNative(memory);

	public static IntPtr GlobalFree(IntPtr memory) => GlobalFreeNative(memory);
	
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
