namespace DeskLink.Core;

public sealed record Message(
	MessageHeader Header,
	byte[] Payload
);
