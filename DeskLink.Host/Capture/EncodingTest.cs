using System.Diagnostics;
using DeskLink.Core.Capture;
using SkiaSharp;
using Vortice.DXGI;

namespace DeskLink.Host.Capture;

internal static class EncodingTest
{
	private static readonly int[] Qualities = { 70, 85, 92 };

	// quick benchmark: how big and how slow is jpeg at a few quality levels
	public static void Run()
	{
		using DxgiScreenCapture capture = new();

		for (int i = 0; i < capture.Monitors.Count; i++)
		{
			CapturedFrame? frame = null;
			for (int attempt = 0; attempt < 10 && frame is null; attempt++)
				frame = capture.CaptureAsync(i, 1000);

			if (frame is null)
			{
				Console.WriteLine($"monitor {i}: no frame");
				continue;
			}

			int raw = frame.BgraPixels.Length;
			Console.WriteLine($"[{i}] {frame.Width}x{frame.Height} raw={raw:N0} B");

			foreach (int q in Qualities)
			{
				using JpegFrameEncoder enc = new(q);
				using SKData warmup = enc.Encode(frame);

				// encode a bunch of times so the stopwatch isn't dominated by startup noise
				const int iterations = 20;
				Stopwatch sw = Stopwatch.StartNew();
				int len = 0;
				for (int n = 0; n < iterations; n++)
				{
					using SKData data = enc.Encode(frame);
					len = data.AsSpan().Length;
				}
				sw.Stop();

				using (SKData output = enc.Encode(frame))
				using (FileStream fs = File.Create($"capture-{i}-q{q}.jpg"))
					fs.Write(output.AsSpan());

				double ms = sw.Elapsed.TotalMilliseconds / iterations;
				Console.WriteLine($"    q{q}: {len:N0} B ({100 * len / raw:F1}% of raw) {ms:F1} ms/frame ~{1000 / ms:F0} fps");
			}
		}
	}
}
