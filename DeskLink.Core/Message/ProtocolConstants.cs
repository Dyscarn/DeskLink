namespace DeskLink.Core.Message;

public static class ProtocolConstants
{
	public const ushort MAGIC = 0x5244; // "RD"
	public const byte VERSION = 1;

	public const int HEADER_SIZE = 8;
	// 10 mb is plenty for a jpeg frame, anything bigger is probably an attack
	public const uint MAX_PAYLOAD_SIZE = 10 * 1024 * 1024;
	public const int NET_PORT = 5000;
	public const int FRAME_PREFIX_SIZE = 16;
}
