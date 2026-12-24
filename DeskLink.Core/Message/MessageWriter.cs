using System.Buffers;
using System.Buffers.Binary;
using DeskLink.Core.Capture;

namespace DeskLink.Core.Message;

public static class MessageWriter
{
	public static async Task WriteAsync(
		Stream stream,
		MessageType type,
		ReadOnlyMemory<byte> payload,
		CancellationToken cancellationToken = default)
	{
		// if the payload is bigger than the max allowed, don't even try
		if (payload.Length > ProtocolConstants.MAX_PAYLOAD_SIZE)
			throw new InvalidOperationException("Payload is too large.");

		int totalLength = ProtocolConstants.HEADER_SIZE + payload.Length;
		byte[] buffer = ArrayPool<byte>.Shared.Rent(totalLength);

		try
		{
			Span<byte> span = buffer.AsSpan(0, totalLength);
			WriteHeader(span[..ProtocolConstants.HEADER_SIZE], type, (uint)payload.Length);
			payload.Span.CopyTo(span[ProtocolConstants.HEADER_SIZE..]);

			await stream.WriteAsync(buffer.AsMemory(0, totalLength), cancellationToken);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}

	private static void WriteHeader(Span<byte> header, MessageType type, uint payloadLength)
	{
		BinaryPrimitives.WriteUInt16BigEndian(header[0..2], ProtocolConstants.MAGIC);
		header[2] = ProtocolConstants.VERSION;
		header[3] = (byte)type;
		BinaryPrimitives.WriteUInt32BigEndian(header[4..8], payloadLength);
	}

	public static Task WriteFrameAsync(
		Stream stream,
		CapturedFrame frame,
		ReadOnlySpan<byte> encoded,
		FrameCodec codec,
		bool keyframe,
		bool cursorVisible,
		CancellationToken ct)
	{
		int payloadLength = ProtocolConstants.FRAME_PREFIX_SIZE + encoded.Length;
		if ((uint)payloadLength > ProtocolConstants.MAX_PAYLOAD_SIZE)
			throw new InvalidOperationException("Payload is too large.");

		int totalLength = ProtocolConstants.HEADER_SIZE + payloadLength;
		byte[] buffer = ArrayPool<byte>.Shared.Rent(totalLength);

		try
		{
			Span<byte> span = buffer.AsSpan(0, totalLength);
			WriteHeader(span[..ProtocolConstants.HEADER_SIZE], MessageType.ScreenFrame, (uint)payloadLength);

			Span<byte> payload = span[ProtocolConstants.HEADER_SIZE..];
			payload[0] = (byte)codec;
			payload[1] = (byte)((cursorVisible ? 1 : 0) | (keyframe ? 2 : 0));
			BinaryPrimitives.WriteUInt16BigEndian(payload[2..4], (ushort)frame.MonitorIndex);
			BinaryPrimitives.WriteUInt32BigEndian(payload[4..8], (uint)frame.Width);
			BinaryPrimitives.WriteUInt32BigEndian(payload[8..12], (uint)frame.Height);
			BinaryPrimitives.WriteUInt32BigEndian(payload[12..16], (uint)encoded.Length);
			encoded.CopyTo(payload[ProtocolConstants.FRAME_PREFIX_SIZE..]);

			return WriteAndReturnAsync(stream, buffer, totalLength, ct);
		}
		catch
		{
			ArrayPool<byte>.Shared.Return(buffer);
			throw;
		}
	}

	private static async Task WriteAndReturnAsync(
		Stream stream,
		byte[] buffer,
		int totalLength,
		CancellationToken ct)
	{
		try
		{
			await stream.WriteAsync(buffer.AsMemory(0, totalLength), ct);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}
}
