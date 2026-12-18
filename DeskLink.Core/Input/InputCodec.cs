using System.Buffers.Binary;

namespace DeskLink.Core.Input;

public static class InputCodec
{
	public const int MOUSE_MOVE_SIZE = 10;
	public const int MOUSE_BUTTON_SIZE = 2;
	public const int KEYBOARD_SIZE = 3;
	public const int MOUSE_WHEEL_SIZE = 5;
	public const int MAX_BUTTON = 4;
	
	public static byte[] SerializeMouseMove(ushort monitorIndex, int x, int y)
	{
		byte[] payload = new byte[MOUSE_MOVE_SIZE];
		BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(0, 2), monitorIndex);
		BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(2, 4), x);
		BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(6, 4), y);
		return payload;
	}
	
	public static bool TryReadMouseMove(
		ReadOnlySpan<byte> payload,
		out int monitorIndex,
		out int x,
		out int y)
	{
		monitorIndex = 0;
		x = 0;
		y = 0;
		
		if(payload.Length != MOUSE_MOVE_SIZE)
			return false;
		
		monitorIndex = BinaryPrimitives.ReadUInt16BigEndian(payload[0..2]);
		x = BinaryPrimitives.ReadInt32BigEndian(payload[2..6]);
		y = BinaryPrimitives.ReadInt32BigEndian(payload[6..10]);
		return true;
	}
	
	public static byte[] SerializeMouseButton(byte button, bool down)
	{
		if(button > MAX_BUTTON)
			throw new ArgumentOutOfRangeException(nameof(button));
		
		byte[] payload = new byte[MOUSE_BUTTON_SIZE];
		payload[0] = button;
		payload[1] = down ? (byte)1 : (byte)0;
		return payload;
	}
	
	public static bool TryReadMouseButton(
		ReadOnlySpan<byte> payload,
		out byte button,
		out bool down)
	{
		button = 0;
		down = false;
		
		if(payload.Length != MOUSE_BUTTON_SIZE)
			return false;
		
		if(payload[0] > MAX_BUTTON)
			return false;
		
		if(payload[1] > 1)
			return false;
		
		button = payload[0];
		down = payload[1] == 1;
		return true;
	}
	
	public static byte[] SerializeKeyboard(ushort virtualKey, bool down)
	{
		if(virtualKey == 0 || virtualKey > 0xFF)
			throw new ArgumentOutOfRangeException(nameof(virtualKey));
		
		byte[] payload = new byte[KEYBOARD_SIZE];
		BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(0, 2), virtualKey);
		payload[2] = down ? (byte)1 : (byte)0;
		return payload;
	}
	
	public static bool TryReadKeyboard(
		ReadOnlySpan<byte> payload,
		out int virtualKey,
		out bool down)
	{
		virtualKey = 0;
		down = false;
		
		if(payload.Length != KEYBOARD_SIZE)
			return false;
		
		ushort key = BinaryPrimitives.ReadUInt16BigEndian(payload[0..2]);
		if(key == 0 || key > 0xFF)
			return false;
		
		if(payload[2] > 1)
			return false;
		
		virtualKey = key;
		down = payload[2] == 1;
		return true;
	}
	
	public static byte[] SerializeMouseWheel(int delta, bool horizontal)
	{
		byte[] payload = new byte[MOUSE_WHEEL_SIZE];
		BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(0, 4), delta);
		payload[4] = horizontal ? (byte)1 : (byte)0;
		return payload;
	}
	
	public static bool TryReadMouseWheel(
		ReadOnlySpan<byte> payload,
		out int delta,
		out bool horizontal)
	{
		delta = 0;
		horizontal = false;
		
		if(payload.Length != MOUSE_WHEEL_SIZE)
			return false;
		
		delta = BinaryPrimitives.ReadInt32BigEndian(payload[0..4]);
		if(payload[4] > 1)
			return false;
		
		horizontal = payload[4] == 1;
		return true;
	}
}
