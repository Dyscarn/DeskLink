namespace DeskLink.Core;

public readonly record struct MessageHeader(
	ushort Magic,
	byte Version,
	MessageType Type,
	uint PayloadLength
);
