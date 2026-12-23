using DeskLink.Core.Input;
using Xunit;

namespace DeskLink.Tests;

public sealed class InputCodecTests
{
	[Theory]
	[InlineData((ushort)0, 0, 0)]
	[InlineData((ushort)2, -120, 4500)]
	[InlineData((ushort)65535, int.MaxValue, int.MinValue)]
	public void MouseMove_RoundTrips(ushort monitorIndex, int x, int y)
	{
		byte[] payload = InputCodec.SerializeMouseMove(monitorIndex, x, y);

		Assert.True(InputCodec.TryReadMouseMove(payload, out int decodedMonitor, out int decodedX, out int decodedY));
		Assert.Equal(monitorIndex, decodedMonitor);
		Assert.Equal(x, decodedX);
		Assert.Equal(y, decodedY);
	}

	[Fact]
	public void MouseMove_RejectsWrongLength()
	{
		Assert.False(InputCodec.TryReadMouseMove(new byte[InputCodec.MOUSE_MOVE_SIZE - 1], out _, out _, out _));
		Assert.False(InputCodec.TryReadMouseMove(new byte[InputCodec.MOUSE_MOVE_SIZE + 1], out _, out _, out _));
	}

	[Theory]
	[InlineData((byte)0, true)]
	[InlineData((byte)4, false)]
	public void MouseButton_RoundTrips(byte button, bool down)
	{
		byte[] payload = InputCodec.SerializeMouseButton(button, down);

		Assert.True(InputCodec.TryReadMouseButton(payload, out byte decodedButton, out bool decodedDown));
		Assert.Equal(button, decodedButton);
		Assert.Equal(down, decodedDown);
	}

	[Fact]
	public void MouseButton_RejectsInvalidValues()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => InputCodec.SerializeMouseButton(5, true));

		Assert.False(InputCodec.TryReadMouseButton([5, 1], out _, out _));
		Assert.False(InputCodec.TryReadMouseButton([0, 2], out _, out _));
		Assert.False(InputCodec.TryReadMouseButton([0], out _, out _));
	}

	[Theory]
	[InlineData((ushort)1, true)]
	[InlineData((ushort)255, false)]
	public void Keyboard_RoundTrips(ushort virtualKey, bool down)
	{
		byte[] payload = InputCodec.SerializeKeyboard(virtualKey, down);

		Assert.True(InputCodec.TryReadKeyboard(payload, out int decodedKey, out bool decodedDown));
		Assert.Equal(virtualKey, decodedKey);
		Assert.Equal(down, decodedDown);
	}

	[Fact]
	public void Keyboard_RejectsInvalidValues()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => InputCodec.SerializeKeyboard(0, true));
		Assert.Throws<ArgumentOutOfRangeException>(() => InputCodec.SerializeKeyboard(0x100, true));

		Assert.False(InputCodec.TryReadKeyboard([0, 0, 1], out _, out _));
		Assert.False(InputCodec.TryReadKeyboard([1, 0, 1], out _, out _));
		Assert.False(InputCodec.TryReadKeyboard([0, 1, 2], out _, out _));
		Assert.False(InputCodec.TryReadKeyboard([0, 1], out _, out _));
	}

	[Theory]
	[InlineData(120, false)]
	[InlineData(-240, true)]
	[InlineData(int.MaxValue, true)]
	public void MouseWheel_RoundTrips(int delta, bool horizontal)
	{
		byte[] payload = InputCodec.SerializeMouseWheel(delta, horizontal);

		Assert.True(InputCodec.TryReadMouseWheel(payload, out int decodedDelta, out bool decodedHorizontal));
		Assert.Equal(delta, decodedDelta);
		Assert.Equal(horizontal, decodedHorizontal);
	}

	[Fact]
	public void MouseWheel_RejectsInvalidValues()
	{
		Assert.False(InputCodec.TryReadMouseWheel([0, 0, 0, 1, 2], out _, out _));
		Assert.False(InputCodec.TryReadMouseWheel([0, 0, 0, 1], out _, out _));
	}
}
