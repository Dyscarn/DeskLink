using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace DeskLink.Core.Net;

public sealed record DiscoveryResponse(string HostName, int TcpPort, string? AdvertisedAddress);
public sealed record DiscoveryGoodbye(string? AdvertisedAddress);

public static class DiscoveryProtocol
{
	public const int DISCOVERY_PORT = 5001;
	public const int VIEWER_DISCOVERY_PORT = 5002;
	public const byte VERSION = 1;

	private const int MAX_HOSTNAME_BYTES = 63;

	private static ReadOnlySpan<byte> QueryMagic => "DLD1Q"u8;
	private static ReadOnlySpan<byte> ResponseMagic => "DLD1R"u8;
	private static ReadOnlySpan<byte> GoodbyeMagic => "DLD1B"u8;

	public static byte[] CreateQuery() => QueryMagic.ToArray();
	public static bool IsQuery(ReadOnlySpan<byte> data) => data.SequenceEqual(QueryMagic);

	public static byte[] CreateResponse(string hostName, int tcpPort, IPAddress? advertisedAddress)
	{
		byte[] hostBytes = Encoding.UTF8.GetBytes(hostName ?? "");
		if (hostBytes.Length > MAX_HOSTNAME_BYTES)
			hostBytes = hostBytes[..MAX_HOSTNAME_BYTES];

		bool hasAddress = advertisedAddress != null && advertisedAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

		byte[] addressBytes = hasAddress ? advertisedAddress!.GetAddressBytes() : [];

		byte[] buffer = new byte[5 + 1 + 2 + 1 + 1 + hostBytes.Length + addressBytes.Length];
		int offset = 0;

		ResponseMagic.CopyTo(buffer.AsSpan(offset));
		offset += 5;

		buffer[offset++] = VERSION;
		BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset), (ushort)tcpPort);
		offset += 2;

		buffer[offset++] = (byte)hostBytes.Length;
		buffer[offset++] = (byte)addressBytes.Length;

		hostBytes.CopyTo(buffer.AsSpan(offset));
		offset += hostBytes.Length;

		addressBytes.CopyTo(buffer.AsSpan(offset));

		return buffer;
	}

	public static bool TryDecodeResponse(ReadOnlySpan<byte> data, out DiscoveryResponse response)
	{
		response = null!;

		const int headerSize = 5 + 1 + 2 + 1 + 1;

		if (data.Length < headerSize)
			return false;

		if (!data[..5].SequenceEqual(ResponseMagic))
			return false;

		if (data[5] != VERSION)
			return false;

		int tcpPort = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(6, 2));
		if (tcpPort is < 1 or > 65535)
			return false;

		int hostLength = data[8];
		int addressLength = data[9];

		if (hostLength is < 1 or > MAX_HOSTNAME_BYTES)
			return false;

		if (addressLength is not (0 or 4))
			return false;

		if (data.Length != headerSize + hostLength + addressLength)
			return false;

		string hostName;
		try
		{
			hostName = new UTF8Encoding(false, true).GetString(data.Slice(headerSize, hostLength));
		}
		catch (DecoderFallbackException)
		{
			return false;
		}

		string? advertisedAddress = null;
		if (addressLength == 4)
		{
			IPAddress address = new(data.Slice(headerSize + hostLength, 4));
			advertisedAddress = address.ToString();
		}

		response = new DiscoveryResponse(hostName, tcpPort, advertisedAddress);
		return true;
	}

	public static byte[] CreateGoodbye(IPAddress? advertisedAddress)
	{
		bool hasAddress = advertisedAddress != null && advertisedAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

		byte[] addressBytes = hasAddress ? advertisedAddress!.GetAddressBytes() : [];
		byte[] buffer = new byte[5 + 1 + 1 + addressBytes.Length];
		int offset = 0;

		GoodbyeMagic.CopyTo(buffer.AsSpan(offset));
		offset += 5;

		buffer[offset++] = VERSION;
		buffer[offset++] = (byte)addressBytes.Length;

		addressBytes.CopyTo(buffer.AsSpan(offset));

		return buffer;
	}

	const int goodbyeHeaderSize = 5 + 1 + 1;
	public static bool TryDecodeGoodbye(ReadOnlySpan<byte> data, out DiscoveryGoodbye goodbye)
	{
		goodbye = null!;

		if (data.Length < goodbyeHeaderSize)
			return false;

		if (!data[..5].SequenceEqual(GoodbyeMagic))
			return false;

		if (data[5] != VERSION)
			return false;

		int addressLength = data[6];

		if (addressLength is not (0 or 4))
			return false;

		if (data.Length != goodbyeHeaderSize + addressLength)
			return false;

		string? advertisedAddress = null;

		if (addressLength == 4)
		{
			IPAddress address = new(data.Slice(goodbyeHeaderSize, 4));
			advertisedAddress = address.ToString();
		}

		goodbye = new DiscoveryGoodbye(advertisedAddress);
		return true;
	}
}
