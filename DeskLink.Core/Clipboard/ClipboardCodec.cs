using System.Buffers.Binary;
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
	private const int REQUEST_ID_BYTES = sizeof(uint);

	private static readonly UTF8Encoding StrictUtf8 = new(false, true);

	public static byte[] SerializeCopyRequest(uint requestId)
	{
		byte[] payload = new byte[REQUEST_ID_BYTES];
		BinaryPrimitives.WriteUInt32BigEndian(payload, requestId);
		return payload;
	}

	public static bool TryDeserializeCopyRequest(ReadOnlySpan<byte> payload, out uint requestId)
	{
		requestId = 0;

		if (payload.Length != REQUEST_ID_BYTES)
			return false;

		requestId = BinaryPrimitives.ReadUInt32BigEndian(payload);
		return true;
	}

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

	public static byte[] SerializeText(uint requestId, ClipboardStatus status, string? text = null)
	{
		if (status == ClipboardStatus.Ok)
		{
			if (string.IsNullOrEmpty(text))
				return SerializeStatus(requestId, ClipboardStatus.Empty);

			try
			{
				int byteCount = StrictUtf8.GetByteCount(text);

				if (byteCount > MAX_TEXT_BYTES)
					return SerializeStatus(requestId, ClipboardStatus.TooLarge);

				byte[] payload = new byte[REQUEST_ID_BYTES + 1 + byteCount];
				BinaryPrimitives.WriteUInt32BigEndian(payload, requestId);
				payload[REQUEST_ID_BYTES] = (byte)ClipboardStatus.Ok;
				StrictUtf8.GetBytes(text, payload.AsSpan(REQUEST_ID_BYTES + 1));
				return payload;
			}
			catch (EncoderFallbackException)
			{
				return SerializeStatus(requestId, ClipboardStatus.Unavailable);
			}
		}

		return SerializeStatus(requestId, status);
	}

	public static bool TryDeserializeText(
		ReadOnlySpan<byte> payload,
		out uint requestId,
		out ClipboardTextResult result)
	{
		requestId = 0;
		result = default;

		if (payload.Length < REQUEST_ID_BYTES + 1)
			return false;

		requestId = BinaryPrimitives.ReadUInt32BigEndian(payload);
		ClipboardStatus status = (ClipboardStatus)payload[REQUEST_ID_BYTES];
		ReadOnlySpan<byte> textPayload = payload[(REQUEST_ID_BYTES + 1)..];

		switch (status)
		{
			case ClipboardStatus.Ok:
				if (!TryDecodeText(textPayload, out string? text))
					return false;

				result = new ClipboardTextResult(status, text);
				return true;
			case ClipboardStatus.Unchanged:
			case ClipboardStatus.Empty:
			case ClipboardStatus.TooLarge:
			case ClipboardStatus.Unavailable:
				if (textPayload.Length != 0)
					return false;

				result = new ClipboardTextResult(status, null);
				return true;
			default:
				return false;
		}
	}

	private static byte[] SerializeStatus(uint requestId, ClipboardStatus status)
	{
		byte[] payload = new byte[REQUEST_ID_BYTES + 1];
		BinaryPrimitives.WriteUInt32BigEndian(payload, requestId);
		payload[REQUEST_ID_BYTES] = (byte)status;
		return payload;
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
