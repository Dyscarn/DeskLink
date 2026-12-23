using DeskLink.Core.Capture;
using Xunit;

namespace DeskLink.Tests;

public sealed class MonitorInfoCodecTests
{
	[Fact]
	public void SerializeDeserialize_RoundTripsMonitors()
	{
		MonitorInfo[] monitors =
		[
			new MonitorInfo(0, @"\\.\DISPLAY1", 0, 0, 1920, 1080, true),
			new MonitorInfo(1, "Secondary — 4K", -4096, 120, 3840, 2160, false),
		];

		byte[] payload = MonitorInfoCodec.Serialize(monitors, 1);
		MonitorList decoded = MonitorInfoCodec.Deserialize(payload);

		Assert.Equal(1, decoded.SelectedMonitor);
		Assert.Equal(monitors, decoded.Monitors.ToArray());
	}

	[Fact]
	public void SerializeDeserialize_AllowsEmptyMonitorList()
	{
		byte[] payload = MonitorInfoCodec.Serialize([], 0);
		MonitorList decoded = MonitorInfoCodec.Deserialize(payload);

		Assert.Empty(decoded.Monitors);
		Assert.Equal(0, decoded.SelectedMonitor);
	}

	[Fact]
	public void Deserialize_RejectsMalformedPayloads()
	{
		byte[] empty = MonitorInfoCodec.Serialize([], 0);

		Assert.Throws<InvalidDataException>(() => MonitorInfoCodec.Deserialize(empty[..3]));
		Assert.Throws<InvalidDataException>(() => MonitorInfoCodec.Deserialize([..empty, 0]));

		byte[] oneMonitor = MonitorInfoCodec.Serialize(
			[new MonitorInfo(0, "set", 0, 0, 1920, 1080, true)],
			0
		);

		Assert.Throws<InvalidDataException>(() => MonitorInfoCodec.Deserialize(oneMonitor[..^1]));

		byte[] invalidSelection = [..oneMonitor];
		invalidSelection[0] = 0;
		invalidSelection[1] = 5;
		Assert.Throws<InvalidDataException>(() => MonitorInfoCodec.Deserialize(invalidSelection));

		byte[] zeroWidth = [..oneMonitor];
		Array.Clear(zeroWidth, 4 + 10, 4);
		Assert.Throws<InvalidDataException>(() => MonitorInfoCodec.Deserialize(zeroWidth));
	}
}
