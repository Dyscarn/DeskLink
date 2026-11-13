namespace DeskLink.Core;

public static class ProtocolConstants
{
	public const ushort Magic = 0x5244; // "RD"
	public const byte Version = 1;
	
	public const int HeaderSize = 8;
	public const uint MaxPayloadSize = 10 * 1024 * 1024;
	public const int NET_PORT = 5000;
}
