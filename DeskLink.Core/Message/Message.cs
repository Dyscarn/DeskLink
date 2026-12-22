namespace DeskLink.Core.Message;

/// <summary>
/// A single protocol message, consisting of a header and a payload.
/// </summary>
/// <param name="Header">Parsed protocol header.</param>
/// <param name="Payload">Message payload bytes.</param>
public sealed record Message(
	MessageHeader Header,
	byte[] Payload
);
