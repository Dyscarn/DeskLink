namespace DeskLink.Host.Session;

internal readonly record struct StreamSample(
	double AvgWorkMs,
	double BudgetMs,
	double BytesPerSecond,
	int MinFps,
	int MaxFps,
	int MinQuality,
	int MaxQuality,
	int BitrateKbps);

internal sealed class StreamTuner
{
	private const double OVER_RATIO = 0.9;
	private const double UNDER_RATIO = 0.5;
	private const int QUALITY_STEP_DOWN = 5;
	private const int QUALITY_STEP_UP = 1;
	private const double FPS_STEP_DOWN = 2;
	private const double FPS_STEP_UP = 1;
	private const int HEALTHY_TICKS_TO_RAISE = 2;
	
	private int _healthyTicks;
	
	public StreamTuner(int quality, double targetFps)
	{
		Quality = quality;
		TargetFps = targetFps;
	}
	
	public int Quality { get; private set; }
	public double TargetFps { get; private set; }
	
	public void Update(in StreamSample sample)
	{
		bool overBitrate = sample.BitrateKbps > 0 &&
			sample.BytesPerSecond > sample.BitrateKbps * 125.0; // kbps -> bytes/s
		
		if(sample.AvgWorkMs > sample.BudgetMs * OVER_RATIO || overBitrate)
		{
			_healthyTicks = 0;
			
			// quality first: keep motion smooth, sacrifice detail
			if (Quality > sample.MinQuality)
				Quality = Math.Max(sample.MinQuality, Quality - QUALITY_STEP_DOWN);
			else if (TargetFps > sample.MinFps)
				TargetFps = Math.Max(sample.MinFps, TargetFps - FPS_STEP_DOWN);
		}
		else if (sample.AvgWorkMs < sample.BudgetMs * UNDER_RATIO)
		{
			_healthyTicks++;
			
			if (_healthyTicks >= HEALTHY_TICKS_TO_RAISE)
			{
				_healthyTicks = 0;
				
				// fps first on the way back up
				if (TargetFps < sample.MaxFps)
					TargetFps = Math.Min(sample.MaxFps, TargetFps + FPS_STEP_UP);
				else if (Quality < sample.MaxQuality)
					Quality = Math.Min(sample.MaxQuality, Quality + QUALITY_STEP_UP);
			}
		}
		else _healthyTicks = 0;
	}
}
