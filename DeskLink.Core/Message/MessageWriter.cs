namespace DeskLink.Core;

using System.Buffers.Binary;

public static class MessageWriter
{
	public static async Task WriteAsync(
		Stream stream,
		MessageType type,
		ReadOnlyMemory<byte> payload,
		CancellationToken cancellationToken = default)
	{
		//si el payload excede el tamaño máximo permitido, prohibir el paso
		if(payload.Length > ProtocolConstants.MaxPayloadSize)
			throw new InvalidOperationException("Payload is too large.");
		
		byte[] header = new byte[ProtocolConstants.HeaderSize];
		
		BinaryPrimitives.WriteUInt16BigEndian(
			header.AsSpan(0, 2),
			ProtocolConstants.Magic
		);
		
		header[2] = ProtocolConstants.Version;
		header[3] = (byte)type;
		
		BinaryPrimitives.WriteUInt32BigEndian(
			header.AsSpan(4, 4),
			(uint)payload.Length
		);
		
		//primero pasar el header (prefijo)
		await stream.WriteAsync(header, cancellationToken);
		
		if(!payload.IsEmpty)
			await stream.WriteAsync(payload, cancellationToken);
	}
}
