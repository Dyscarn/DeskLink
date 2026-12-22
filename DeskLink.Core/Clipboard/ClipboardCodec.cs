using System.Text;

namespace DeskLink.Core.Clipboard;

public enum ClipboardStatus : byte
{
	Ok = 0,
	Unchanged = 1,
	Empty = 2,
	TooLarge = 3,
	Unavailable = 4,
}

public readonly record struct ClipboardTextResult(ClipboardStatus Status, string? Text);

public static class ClipboardCodec
{
	public const int MAX_TEXT_BYTES = 64 * 1024;

	private static readonly UTF8Encoding StrictUtf8 = new(false, true);

	public static bool TryEncodeText(string text, out byte[] payload)
	{
		payload = [];

		if (string.IsNullOrEmpty(text))
			return false;

		try
		{
			int byteCount = StrictUtf8.GetByteCount(text);

			if (byteCount <= 0 || byteCount > MAX_TEXT_BYTES)
				return false;

			payload = new byte[byteCount];
			StrictUtf8.GetBytes(text, payload);
			return true;
		}
		catch (EncoderFallbackException)
		{
			return false;
		}
	}

	public static bool TryDecodeText(ReadOnlySpan<byte> payload, out string? text)
	{
		text = null;

		if (payload.Length == 0 || payload.Length > MAX_TEXT_BYTES)
			return false;

		try
		{
			string decoded = StrictUtf8.GetString(payload);

			if (decoded.Length == 0)
				return false;

			text = decoded;
			return true;
		}
		catch (DecoderFallbackException)
		{
			return false;
		}
	}

	public static byte[] SerializeText(ClipboardStatus status, string? text = null)
	{
		if (status == ClipboardStatus.Ok)
		{
			if (string.IsNullOrEmpty(text))
				return [(byte)ClipboardStatus.Empty];

			try
			{
				int byteCount = StrictUtf8.GetByteCount(text);

				if (byteCount > MAX_TEXT_BYTES)
					return [(byte)ClipboardStatus.TooLarge];

				byte[] payload = new byte[1 + byteCount];
				payload[0] = (byte)ClipboardStatus.Ok;
				StrictUtf8.GetBytes(text, payload.AsSpan(1));
				return payload;
			}
			catch (EncoderFallbackException)
			{
				return [(byte)ClipboardStatus.Unavailable];
			}
		}

		return [(byte)status];
	}

	public static bool TryDeserializeText(ReadOnlySpan<byte> payload, out ClipboardTextResult result)
	{
		result = default;

		if (payload.Length == 0)
			return false;

		ClipboardStatus status = (ClipboardStatus)payload[0];

		switch (status)
		{
			case ClipboardStatus.Ok:
				if (!TryDecodeText(payload[1..], out string? text))
					return false;

				result = new ClipboardTextResult(status, text);
				return true;
			case ClipboardStatus.Unchanged:
			case ClipboardStatus.Empty:
			case ClipboardStatus.TooLarge:
			case ClipboardStatus.Unavailable:
				if (payload.Length != 1)
					return false;

				result = new ClipboardTextResult(status, null);
				return true;
			default:
				return false;
		}
	}

	public static string ToWire(ClipboardStatus status) => status switch
	{
		ClipboardStatus.Ok => "ok",
		ClipboardStatus.Unchanged => "unchanged",
		ClipboardStatus.Empty => "empty",
		ClipboardStatus.TooLarge => "too-large",
		ClipboardStatus.Unavailable => "unavailable",
		_ => "unavailable",
	};
}
