using System.Buffers;
using System.Buffers.Binary;
using System.Net.Security;
using DeskLink.Core.Capture;

namespace DeskLink.Core;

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

	public static async Task WriteFrameAsync(SslStream stream, CapturedFrame frame, Memory<byte> memory, CancellationToken ct)
	{

	}
}
