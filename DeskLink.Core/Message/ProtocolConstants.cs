namespace DeskLink.Core;

public static class ProtocolConstants
{
	public const ushort Magic = 0x5244; // "RD"
	public const byte Version = 1;

	public const int HeaderSize = 8;
	// 10 mb is plenty for a jpeg frame, anything bigger is probably an attack
	public const uint MaxPayloadSize = 10 * 1024 * 1024;
	public const int NET_PORT = 5000;
	public const int FramePrefixSize = 16;
}
