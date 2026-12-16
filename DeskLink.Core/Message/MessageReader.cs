namespace DeskLink.Core;

using System.Buffers.Binary;

public static class MessageReader
{
	public static async Task<Message> ReadAsync(
		Stream stream,
		CancellationToken cancellationToken = default)
	{
		// 8 byte header: magic (2), version (1), type (1), payload length (4), all big endian
		byte[] header = new byte[ProtocolConstants.HeaderSize];
		
		await ReadExactlyAsync(stream, header, cancellationToken);
		
		ushort magic = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
		
		if(magic != ProtocolConstants.Magic)
			throw new InvalidDataException("Invalid protocol magic.");
		
		byte version = header[2];
		if(version != ProtocolConstants.Version)
			throw new InvalidDataException($"Unsupported protocol version: {version}");
		
		MessageType type = (MessageType)header[3];
		uint payloadLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
		
		// don't let a peer make us allocate a gigabyte because they said so
		if(payloadLength > ProtocolConstants.MaxPayloadSize)
			throw new InvalidDataException("Payload is too large.");
		
		byte[] payload = new byte[payloadLength];
		
		if(payload.Length > 0)
			await ReadExactlyAsync(stream, payload, cancellationToken);
		
		MessageHeader messageHeader = new(magic, version, type, payloadLength);
		
		return new(messageHeader, payload);
	}
	
	private static async Task ReadExactlyAsync(
		Stream stream,
		Memory<byte> buffer,
		CancellationToken cancellationToken)
	{
		int totalRead = 0;
		
		// a single read can return fewer bytes than asked, so keep looping until we have the whole thing
		while(totalRead < buffer.Length)
		{
			int bytesRead = await stream.ReadAsync(buffer[totalRead..], cancellationToken);
			if(bytesRead == 0)
				throw new EndOfStreamException("Connection closed while reading a message.");
			
			totalRead += bytesRead;
		}
	}
}
