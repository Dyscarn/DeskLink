using DeskLink.Core.Clipboard;

namespace DeskLink.Tests;

public sealed class ClipboardCodecTests
{
	[Theory]
	[InlineData(0u)]
	[InlineData(1u)]
	[InlineData(123456789u)]
	[InlineData(uint.MaxValue)]
	public void CopyRequest_RoundTrips(uint requestId)
	{
		byte[] payload = ClipboardCodec.SerializeCopyRequest(requestId);

		Assert.True(ClipboardCodec.TryDeserializeCopyRequest(payload, out uint decodedId));
		Assert.Equal(requestId, decodedId);
	}

	[Fact]
	public void CopyRequest_RejectsInvalidLengths()
	{
		Assert.False(ClipboardCodec.TryDeserializeCopyRequest([], out _));
		Assert.False(ClipboardCodec.TryDeserializeCopyRequest(new byte[3], out _));
		Assert.False(ClipboardCodec.TryDeserializeCopyRequest(new byte[5], out _));
	}

	[Fact]
	public void Text_RoundTripsUnicodeText()
	{
		const uint id = 42;
		const string text = "héllo clipboard — 日本語";

		byte[] payload = ClipboardCodec.SerializeText(id, ClipboardStatus.Ok, text);

		Assert.True(ClipboardCodec.TryDeserializeText(payload, out uint requestId, out ClipboardTextResult result));
		Assert.Equal(id, requestId);
		Assert.Equal(ClipboardStatus.Ok, result.Status);
		Assert.Equal(text, result.Text);
	}

	[Fact]
	public void Text_RoundTripsMaximumSize()
	{
		const uint id = 7;
		string text = new('a', ClipboardCodec.MAX_TEXT_BYTES);

		byte[] payload = ClipboardCodec.SerializeText(id, ClipboardStatus.Ok, text);

		Assert.True(ClipboardCodec.TryDeserializeText(payload, out uint requestId, out ClipboardTextResult result));
		Assert.Equal(id, requestId);
		Assert.Equal(ClipboardStatus.Ok, result.Status);
		Assert.Equal(text, result.Text);
	}

	[Theory]
	[InlineData(ClipboardStatus.Unchanged)]
	[InlineData(ClipboardStatus.Empty)]
	[InlineData(ClipboardStatus.TooLarge)]
	[InlineData(ClipboardStatus.Unavailable)]
	public void Text_RoundTripsStatusOnlyResults(ClipboardStatus status)
	{
		const uint id = 99;
		byte[] payload = ClipboardCodec.SerializeText(id, status);

		Assert.True(ClipboardCodec.TryDeserializeText(payload, out uint requestId, out ClipboardTextResult result));
		Assert.Equal(id, requestId);
		Assert.Equal(status, result.Status);
		Assert.Null(result.Text);
	}

	[Fact]
	public void Text_SerializesEmptyOkAsEmptyStatus()
	{
		byte[] payload = ClipboardCodec.SerializeText(5, ClipboardStatus.Ok, "");

		Assert.True(ClipboardCodec.TryDeserializeText(payload, out uint requestId, out ClipboardTextResult result));
		Assert.Equal(5u, requestId);
		Assert.Equal(ClipboardStatus.Empty, result.Status);
		Assert.Null(result.Text);
	}

	[Fact]
	public void Text_SerializesOversizedTextAsTooLargeStatus()
	{
		string text = new('a', ClipboardCodec.MAX_TEXT_BYTES + 1);
		byte[] payload = ClipboardCodec.SerializeText(5, ClipboardStatus.Ok, text);

		Assert.True(ClipboardCodec.TryDeserializeText(payload, out uint requestId, out ClipboardTextResult result));
		Assert.Equal(5u, requestId);
		Assert.Equal(ClipboardStatus.TooLarge, result.Status);
		Assert.Null(result.Text);
	}

	[Fact]
	public void Text_RejectsOversizedEncodedPayload()
	{
		byte[] payload = new byte[5 + ClipboardCodec.MAX_TEXT_BYTES + 1];
		payload[4] = (byte)ClipboardStatus.Ok;
		Array.Fill(payload, (byte)'a', 5, payload.Length - 5);

		Assert.False(ClipboardCodec.TryDeserializeText(payload, out _, out _));
	}

	[Fact]
	public void Text_RejectsInvalidUtf8()
	{
		byte[] payload = [0, 0, 0, 1, (byte)ClipboardStatus.Ok, 0xFF];

		Assert.False(ClipboardCodec.TryDeserializeText(payload, out _, out _));
	}

	[Fact]
	public void Text_RejectsMalformedPayloads()
	{
		Assert.False(ClipboardCodec.TryDeserializeText([], out _, out _));
		Assert.False(ClipboardCodec.TryDeserializeText(new byte[4], out _, out _));

		byte[] invalidStatus = [0, 0, 0, 1, 99];
		Assert.False(ClipboardCodec.TryDeserializeText(invalidStatus, out _, out _));

		byte[] extraBytesForStatus = [0, 0, 0, 1, (byte)ClipboardStatus.Empty, 1];
		Assert.False(ClipboardCodec.TryDeserializeText(extraBytesForStatus, out _, out _));

		byte[] emptyOk = [0, 0, 0, 1, (byte)ClipboardStatus.Ok];
		Assert.False(ClipboardCodec.TryDeserializeText(emptyOk, out _, out _));
	}
}
