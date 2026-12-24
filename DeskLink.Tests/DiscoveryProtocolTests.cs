using System.Net;
using DeskLink.Core.Net;

namespace DeskLink.Tests;

public sealed class DiscoveryProtocolTests
{
	[Fact]
	public void Query_IsRecognizedExactly()
	{
		byte[] query = DiscoveryProtocol.CreateQuery();

		Assert.True(DiscoveryProtocol.IsQuery(query));
		Assert.False(DiscoveryProtocol.IsQuery([..query, 0]));
		Assert.False(DiscoveryProtocol.IsQuery(new byte[query.Length]));
	}

	[Fact]
	public void Response_RoundTripsWithIpv4Address()
	{
		byte[] payload = DiscoveryProtocol.CreateResponse(
			"desk-pc",
			5000,
			IPAddress.Parse("192.168.1.20")
		);

		Assert.True(DiscoveryProtocol.TryDecodeResponse(payload, out DiscoveryResponse response));
		Assert.Equal("desk-pc", response.HostName);
		Assert.Equal(5000, response.TcpPort);
		Assert.Equal("192.168.1.20", response.AdvertisedAddress);
	}

	[Fact]
	public void Response_RoundTripsWithoutAddress()
	{
		byte[] payload = DiscoveryProtocol.CreateResponse("desk-pc", 5000, null);

		Assert.True(DiscoveryProtocol.TryDecodeResponse(payload, out DiscoveryResponse response));
		Assert.Equal("desk-pc", response.HostName);
		Assert.Equal(5000, response.TcpPort);
		Assert.Null(response.AdvertisedAddress);
	}

	[Fact]
	public void Response_TruncatesLongHostNameTo63Bytes()
	{
		string longName = new('a', 80);
		byte[] payload = DiscoveryProtocol.CreateResponse(longName, 5000, null);

		Assert.True(DiscoveryProtocol.TryDecodeResponse(payload, out DiscoveryResponse response));
		Assert.Equal(63, response.HostName.Length);
	}

	[Fact]
	public void Response_RejectsInvalidPackets()
	{
		byte[] valid = DiscoveryProtocol.CreateResponse("desk-pc", 5000, null);

		byte[] wrongMagic = [.. valid];
		wrongMagic[0] = 0;
		Assert.False(DiscoveryProtocol.TryDecodeResponse(wrongMagic, out _));

		byte[] wrongVersion = [.. valid];
		wrongVersion[5] = 2;
		Assert.False(DiscoveryProtocol.TryDecodeResponse(wrongVersion, out _));

		byte[] zeroPort = [.. valid];
		zeroPort[6] = 0;
		zeroPort[7] = 0;
		Assert.False(DiscoveryProtocol.TryDecodeResponse(zeroPort, out _));

		Assert.False(DiscoveryProtocol.TryDecodeResponse(valid.AsSpan()[..^1], out _));
		Assert.False(DiscoveryProtocol.TryDecodeResponse([.. valid, 0], out _));

		byte[] invalidUtf8 = [.. valid];
		invalidUtf8[10] = 0xFF;
		Assert.False(DiscoveryProtocol.TryDecodeResponse(invalidUtf8, out _));
	}

	[Fact]
	public void Goodbye_RoundTripsWithIpv4Address()
	{
		byte[] payload = DiscoveryProtocol.CreateGoodbye(IPAddress.Parse("192.168.1.20"));
	
		Assert.True(DiscoveryProtocol.TryDecodeGoodbye(payload, out DiscoveryGoodbye goodbye));
		Assert.Equal("192.168.1.20", goodbye.AdvertisedAddress);
	}
	
	[Fact]
	public void Goodbye_RoundTripsWithoutAddress()
	{
		byte[] payload = DiscoveryProtocol.CreateGoodbye(null);
	
		Assert.True(DiscoveryProtocol.TryDecodeGoodbye(payload, out DiscoveryGoodbye goodbye));
		Assert.Null(goodbye.AdvertisedAddress);
	}
	
	[Fact]
	public void Goodbye_RejectsInvalidPackets()
	{
		byte[] valid = DiscoveryProtocol.CreateGoodbye(IPAddress.Parse("192.168.1.20"));
	
		byte[] wrongMagic = [..valid];
		wrongMagic[0] = 0;
		Assert.False(DiscoveryProtocol.TryDecodeGoodbye(wrongMagic, out _));
	
		byte[] wrongVersion = [..valid];
		wrongVersion[5] = 2;
		Assert.False(DiscoveryProtocol.TryDecodeGoodbye(wrongVersion, out _));
	
		byte[] wrongLength = [..valid];
		wrongLength[6] = 3;
		Assert.False(DiscoveryProtocol.TryDecodeGoodbye(wrongLength, out _));
	
		Assert.False(DiscoveryProtocol.TryDecodeGoodbye(valid.AsSpan()[..^1], out _));
		Assert.False(DiscoveryProtocol.TryDecodeGoodbye([..valid, 0], out _));
	}
}
