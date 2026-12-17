using System.Buffers.Binary;
using System.Text;

namespace DeskLink.Core.Capture;

public static class MonitorInfoCodec
{
	private const int FIXED_MONITOR_SIZE = 21;
	private const byte FLAG_PRIMARY = 1;
	
	public static byte[] Serialize(IReadOnlyList<MonitorInfo> monitors, int selectedMonitor)
	{
		if(monitors.Count > ushort.MaxValue)
			throw new InvalidOperationException("Too many monitors.");
		
		using MemoryStream stream = new();
		Span<byte> sizeBuffer = stackalloc byte[2];
		
		BinaryPrimitives.WriteUInt16BigEndian(sizeBuffer, (ushort)selectedMonitor);
		stream.Write(sizeBuffer);
		
		BinaryPrimitives.WriteUInt16BigEndian(sizeBuffer, (ushort)monitors.Count);
		stream.Write(sizeBuffer);
		
		Span<byte> entryBuffer = stackalloc byte[FIXED_MONITOR_SIZE];
		
		foreach(MonitorInfo monitor in monitors)
		{
			byte[] name = Encoding.UTF8.GetBytes(monitor.DeviceName);
			if(name.Length > ushort.MaxValue)
				throw new InvalidOperationException("Monitor device name is too long.");
			
			BinaryPrimitives.WriteUInt16BigEndian(entryBuffer[0..2], (ushort)monitor.Index);
			BinaryPrimitives.WriteInt32BigEndian(entryBuffer[2..6], monitor.X);
			BinaryPrimitives.WriteInt32BigEndian(entryBuffer[6..10], monitor.Y);
			BinaryPrimitives.WriteUInt32BigEndian(entryBuffer[10..14], (uint)monitor.Width);
			BinaryPrimitives.WriteUInt32BigEndian(entryBuffer[14..18], (uint)monitor.Height);
			entryBuffer[18] = monitor.IsPrimary ? FLAG_PRIMARY : (byte)0;
			BinaryPrimitives.WriteUInt16BigEndian(entryBuffer[19..21], (ushort)name.Length);
			
			stream.Write(entryBuffer);
			stream.Write(name);
		}
		
		return stream.ToArray();
	}
	
	public static MonitorList Deserialize(ReadOnlySpan<byte> payload)
	{
		if(payload.Length < 4)
			throw new InvalidDataException("Malformed ScreenInfo: missing header");
		
		int selectedMonitor = BinaryPrimitives.ReadUInt16BigEndian(payload[0..2]);
		int count = BinaryPrimitives.ReadUInt16BigEndian(payload[2..4]);
		int offset = 4;
		
		List<MonitorInfo> monitors = new(count);
		
		for(int i = 0; i < count; i++)
		{
			if(payload.Length - offset < FIXED_MONITOR_SIZE)
				throw new InvalidDataException("Malformed ScreenInfo: truncated monitor entry.");
			
			ReadOnlySpan<byte> entry = payload.Slice(offset, FIXED_MONITOR_SIZE);
			offset += FIXED_MONITOR_SIZE;
			
			int index = BinaryPrimitives.ReadUInt16BigEndian(entry[0..2]);
			int x = BinaryPrimitives.ReadInt32BigEndian(entry[2..6]);
			int y = BinaryPrimitives.ReadInt32BigEndian(entry[6..10]);
			int width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(entry[10..14]));
			int height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(entry[14..18]));
			bool isPrimary = (entry[18] & FLAG_PRIMARY) != 0;
			int nameLength = BinaryPrimitives.ReadUInt16BigEndian(entry[19..21]);
			
			if(nameLength > payload.Length - offset)
				throw new InvalidDataException("Malformed ScreenInfo: truncated monitor name.");
			
			string deviceName = Encoding.UTF8.GetString(payload.Slice(offset, nameLength));
			offset += nameLength;
			
			if(width <= 0 || height <= 0)
				throw new InvalidDataException("Malformed ScreenInfo: invalid monitor size.");
			
			monitors.Add(new MonitorInfo(index, deviceName, x, y, width, height, isPrimary));
		}
		
		if(offset != payload.Length)
			throw new InvalidDataException("Malformed ScreenInfo: trailing bytes.");
		
		if(count > 0 && selectedMonitor >= count)
			throw new InvalidDataException("Malformed ScreenInfo: selected monitor out of range.");
		
		return new MonitorList(monitors, selectedMonitor);
	}
}
