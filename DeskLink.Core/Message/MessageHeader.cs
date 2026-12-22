namespace DeskLink.Core.Message;

/// <summary>
/// The parsed form of the fixed-size header that precedes every protocol message.
/// </summary>
/// <param name="Magic">Protocol magic number, 0x5244.</param>
/// <param name="Version">Protocol version.</param>
/// <param name="Type">Kind of message this header describes.</param>
/// <param name="PayloadLength">Length of the following payload in bytes.</param>
public readonly record struct MessageHeader(
	ushort Magic,
	byte Version,
	MessageType Type,
	uint PayloadLength
);
