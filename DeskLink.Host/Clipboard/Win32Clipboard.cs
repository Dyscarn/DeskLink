using System.Runtime.InteropServices;
using System.Text;
using DeskLink.Core.Clipboard;
using DeskLink.Host.Interop;

namespace DeskLink.Host.Clipboard;

internal static class Win32Clipboard
{
	private const uint CF_UNICODETEXT = 13;
	private const uint GMEM_MOVEABLE = 0x0002;
	private const int OPEN_ATTEMPTS = 10;
	private const int OPEN_RETRY_MS = 10;

	public static uint GetSequenceNumber() => NativeMethods.GetClipboardSequenceNumber();

	public static ClipboardStatus TryReadText(out string? text)
	{
		text = null;

		if (!TryOpenClipboard())
			return ClipboardStatus.Unavailable;

		try
		{
			IntPtr handle = NativeMethods.GetClipboardData(CF_UNICODETEXT);
			if (handle == IntPtr.Zero)
				return ClipboardStatus.Empty;

			nuint size = NativeMethods.GlobalSize(handle);
			if (size == 0)
				return ClipboardStatus.Empty;

			nuint maxBytes = (nuint)((ClipboardCodec.MAX_TEXT_BYTES + 16) * sizeof(char));
			if (size > maxBytes)
				return ClipboardStatus.TooLarge;

			IntPtr pointer = NativeMethods.GlobalLock(handle);
			if (pointer == IntPtr.Zero)
				return ClipboardStatus.Unavailable;

			int charCount = checked((int)(size / sizeof(char)));
			string raw;
			try
			{
				raw = Marshal.PtrToStringUni(pointer, charCount) ?? string.Empty;
			}
			finally
			{
				NativeMethods.GlobalUnlock(handle);
			}

			int terminator = raw.IndexOf('\0');
			if (terminator >= 0)
				raw = raw[..terminator];

			if (raw.Length == 0)
				return ClipboardStatus.Empty;

			if (Encoding.UTF8.GetByteCount(raw) > ClipboardCodec.MAX_TEXT_BYTES)
				return ClipboardStatus.TooLarge;

			if (!ClipboardCodec.TryEncodeText(raw, out _))
				return ClipboardStatus.Unavailable;

			text = raw;
			return ClipboardStatus.Ok;
		}
		finally
		{
			NativeMethods.CloseClipboard();
		}
	}

	public static bool TrySetText(string text)
	{
		if (string.IsNullOrEmpty(text))
			return false;

		int byteCount = checked((text.Length + 1) * sizeof(char));
		IntPtr memory = NativeMethods.GlobalAlloc(GMEM_MOVEABLE, (nuint)byteCount);
		if (memory == IntPtr.Zero)
			return false;

		bool transferred = false;

		try
		{
			IntPtr pointer = NativeMethods.GlobalLock(memory);
			if (pointer == IntPtr.Zero)
				return false;

			try
			{
				char[] chars = text.ToCharArray();
				Marshal.Copy(chars, 0, pointer, chars.Length);
				Marshal.WriteInt16(pointer, checked(chars.Length * sizeof(char)), 0);
			}
			finally
			{
				NativeMethods.GlobalUnlock(memory);
			}

			if (!TryOpenClipboard())
				return false;

			try
			{
				if (!NativeMethods.EmptyClipboard())
					return false;

				if (NativeMethods.SetClipboardData(CF_UNICODETEXT, memory) == IntPtr.Zero)
					return false;

				transferred = true;
				return true;
			}
			finally
			{
				NativeMethods.CloseClipboard();
			}
		}
		finally
		{
			if (!transferred)
				NativeMethods.GlobalFree(memory);
		}
	}

	private static bool TryOpenClipboard()
	{
		for (int attempt = 0; attempt < OPEN_ATTEMPTS; attempt++)
		{
			if (NativeMethods.OpenClipboard(IntPtr.Zero))
				return true;

			if (attempt + 1 < OPEN_ATTEMPTS)
				Thread.Sleep(OPEN_RETRY_MS);
		}

		return false;
	}
}
