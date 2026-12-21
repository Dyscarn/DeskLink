namespace DeskLink.Host.Session;

internal readonly record struct StreamSample(
	double AvgWorkMs,
	double BytesPerSecond,
	int MinFps,
	int MaxFps,
	int MinQuality,
	int MaxQuality,
	int BitrateKbps);

internal sealed class StreamTuner
{
	// Keep encode+write work at most this fraction of the frame interval so pacing has headroom.
	private const double TARGET_LOAD = 0.85;
	private const int QUALITY_STEP_DOWN = 5;
	private const int QUALITY_STEP_UP = 2;
	private const double BITRATE_UNDER_RATIO = 0.75;

	public StreamTuner(int quality, double targetFps)
	{
		Quality = quality;
		TargetFps = targetFps;
	}

	/// <summary>JPEG quality to encode with. Only a bitrate cap lowers this below --quality.</summary>
	public int Quality { get; private set; }

	/// <summary>FPS ceiling the measured work can sustain, clamped to [MinFps, MaxFps].</summary>
	public double TargetFps { get; private set; }

	public void Update(in StreamSample sample)
	{
		// Slow encode/write lowers fps, never quality.
		double desired = sample.AvgWorkMs > 0
			? Math.Floor(1000.0 * TARGET_LOAD / sample.AvgWorkMs)
			: sample.MaxFps;

		int minFps = Math.Min(sample.MinFps, sample.MaxFps);
		TargetFps = Math.Clamp(desired, minFps, sample.MaxFps);

		// Bitrate is the only thing that trades quality away; recover it when there is headroom.
		bool hasBitrate = sample.BitrateKbps > 0;
		double bitrateBytes = sample.BitrateKbps * 125.0; // kbps -> bytes/s

		if (hasBitrate && sample.BytesPerSecond > bitrateBytes)
		{
			Quality = Math.Max(sample.MinQuality, Quality - QUALITY_STEP_DOWN);
		}
		else if (hasBitrate && sample.BytesPerSecond < bitrateBytes * BITRATE_UNDER_RATIO)
		{
			Quality = Math.Min(sample.MaxQuality, Quality + QUALITY_STEP_UP);
		}
	}
}
