using System.Buffers.Binary;
using System.Text;
using DeskLink.Core.Capture;
using DeskLink.Core.Message;
using Xunit;

namespace DeskLink.Tests;

public sealed class MessageProtocolTests
{
	[Fact]
	public async Task WriteRead_RoundTripsMessage()
	{
		using MemoryStream stream = new();
		byte[] payload = Encoding.UTF8.GetBytes("clipboard text");

		await MessageWriter.WriteAsync(stream, MessageType.ClipboardText, payload);
		stream.Position = 0;

		Message message = await MessageReader.ReadAsync(stream);

		Assert.Equal(ProtocolConstants.MAGIC, message.Header.Magic);
		Assert.Equal(ProtocolConstants.VERSION, message.Header.Version);
		Assert.Equal(MessageType.ClipboardText, message.Header.Type);
		Assert.Equal((uint)payload.Length, message.Header.PayloadLength);
		Assert.Equal(payload, message.Payload);
	}

	[Fact]
	public async Task WriteRead_RoundTripsEmptyPayload()
	{
		using MemoryStream stream = new();

		await MessageWriter.WriteAsync(stream, MessageType.Disconnect, ReadOnlyMemory<byte>.Empty);
		stream.Position = 0;

		Message message = await MessageReader.ReadAsync(stream);

		Assert.Equal(MessageType.Disconnect, message.Header.Type);
		Assert.Equal(0u, message.Header.PayloadLength);
		Assert.Empty(message.Payload);
	}

	[Fact]
	public async Task Write_RejectsPayloadLargerThanProtocolLimit()
	{
		byte[] payload = new byte[(int)ProtocolConstants.MAX_PAYLOAD_SIZE + 1];

		await Assert.ThrowsAsync<InvalidOperationException>(() =>
			MessageWriter.WriteAsync(Stream.Null, MessageType.ScreenFrame, payload));
	}

	[Fact]
	public async Task Read_RejectsInvalidHeader()
	{
		using MemoryStream wrongMagic = new(CreateHeader(0, ProtocolConstants.VERSION, MessageType.Disconnect, 0));
		await Assert.ThrowsAsync<InvalidDataException>(() => MessageReader.ReadAsync(wrongMagic));

		using MemoryStream wrongVersion = new(CreateHeader(ProtocolConstants.MAGIC, 2, MessageType.Disconnect, 0));
		await Assert.ThrowsAsync<InvalidDataException>(() => MessageReader.ReadAsync(wrongVersion));

		using MemoryStream oversized = new(
			CreateHeader(
				ProtocolConstants.MAGIC,
				ProtocolConstants.VERSION,
				MessageType.ScreenFrame,
				ProtocolConstants.MAX_PAYLOAD_SIZE + 1
			)
		);
		await Assert.ThrowsAsync<InvalidDataException>(() => MessageReader.ReadAsync(oversized));
	}

	[Fact]
	public async Task Read_RejectsTruncatedMessages()
	{
		using MemoryStream partialHeader = new(new byte[3]);
		await Assert.ThrowsAsync<EndOfStreamException>(() => MessageReader.ReadAsync(partialHeader));

		using MemoryStream partialPayload = new(
			[..CreateHeader(ProtocolConstants.MAGIC, ProtocolConstants.VERSION, MessageType.ClipboardText, 4), 1, 2]
		);
		await Assert.ThrowsAsync<EndOfStreamException>(() => MessageReader.ReadAsync(partialPayload));

		using MemoryStream empty = new();
		await Assert.ThrowsAsync<EndOfStreamException>(() => MessageReader.ReadAsync(empty));
	}

	private static byte[] CreateHeader(ushort magic, byte version, MessageType type, uint payloadLength)
	{
		byte[] header = new byte[ProtocolConstants.HEADER_SIZE];
		BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0, 2), magic);
		header[2] = version;
		header[3] = (byte)type;
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), payloadLength);
		return header;
	}

	[Fact]
	public async Task WriteFrame_WritesCodecFlagsAndPayload()
	{
		using MemoryStream stream = new();
		CapturedFrame frame = new(640, 480, 640 * 4, new byte[640 * 4 * 480], 2);
		byte[] encoded = [1, 2, 3, 4];

		await MessageWriter.WriteFrameAsync(
			stream,
			frame,
			encoded,
			FrameCodec.H264,
			keyframe: true,
			cursorVisible: true,
			CancellationToken.None);

		stream.Position = 0;
		Message message = await MessageReader.ReadAsync(stream);

		Assert.Equal(MessageType.ScreenFrame, message.Header.Type);
		Assert.Equal((byte)FrameCodec.H264, message.Payload[0]);
		Assert.Equal(3, message.Payload[1]);
		Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16BigEndian(message.Payload.AsSpan(2, 2)));
		Assert.Equal(640u, BinaryPrimitives.ReadUInt32BigEndian(message.Payload.AsSpan(4, 4)));
		Assert.Equal(480u, BinaryPrimitives.ReadUInt32BigEndian(message.Payload.AsSpan(8, 4)));
		Assert.Equal(4u, BinaryPrimitives.ReadUInt32BigEndian(message.Payload.AsSpan(12, 4)));
		Assert.Equal(encoded, message.Payload.AsSpan(ProtocolConstants.FRAME_PREFIX_SIZE).ToArray());
	}
}
