using System.Diagnostics;
using DeskLink.Core.Capture;

namespace DeskLink.Host.Capture;

internal static class EncodingTest
{
	private static readonly int[] Qualities = [ 70, 85, 92 ];

	public static void Run()
	{
		using DxgiScreenCapture capture = new();

		if (HostOptions.Codec == FrameCodec.H264)
		{
			RunH264(capture);
			return;
		}

		RunJpeg(capture);
	}

	// quick benchmark: how big and how slow is jpeg at a few quality levels
	private static void RunJpeg(DxgiScreenCapture capture)
	{
		for (int i = 0; i < capture.Monitors.Count; i++)
		{
			CapturedFrame? frame = Capture(capture, i);
			if (frame is null)
				continue;

			int raw = frame.BgraPixels.Length;
			Console.WriteLine($"[{i}] {frame.Width}x{frame.Height} raw={raw:N0} B");
			List<EncodedFrame> output = [];

			foreach (int q in Qualities)
			{
				using JpegFrameEncoder enc = new(q);
				output.Clear();
				enc.Encode(frame, false, output);

				const int iterations = 20;
				Stopwatch sw = Stopwatch.StartNew();
				int len = 0;
				for (int n = 0; n < iterations; n++)
				{
					output.Clear();
					enc.Encode(frame, false, output);
					len = output[0].Data.Length;
				}
				sw.Stop();

				output.Clear();
				enc.Encode(frame, false, output);
				using (FileStream fs = File.Create($"capture-{i}-q{q}.jpg"))
					fs.Write(output[0].Data);

				double ms = sw.Elapsed.TotalMilliseconds / iterations;
				Console.WriteLine($"    q{q}: {len:N0} B ({100 * len / raw:F1}% of raw) {ms:F1} ms/frame ~{1000 / ms:F0} fps");
			}
		}
	}

	private static void RunH264(DxgiScreenCapture capture)
	{
		for (int i = 0; i < capture.Monitors.Count; i++)
		{
			CapturedFrame? frame = Capture(capture, i);
			if (frame is null)
				continue;

			int raw = frame.Width * frame.Height * 3 / 2;
			Console.WriteLine($"[{i}] {frame.Width}x{frame.Height} NV12={raw:N0} B");

			using H264FrameEncoder enc = new(HostOptions.TargetFps, HostOptions.BitrateKbps);
			List<EncodedFrame> output = [];

			const int iterations = 30;
			long totalBytes = 0;
			int keyframes = 0;
			Stopwatch sw = new();

			using (FileStream fs = File.Create($"capture-{i}.h264"))
			{
				for (int n = 0; n < iterations; n++)
				{
					output.Clear();
					sw.Start();
					enc.Encode(frame, n == 0, output);
					sw.Stop();

					foreach (EncodedFrame encoded in output)
					{
						fs.Write(encoded.Data);
						totalBytes += encoded.Data.Length;
						if (encoded.Keyframe)
							keyframes++;
					}
				}
			}

			double ms = sw.Elapsed.TotalMilliseconds / iterations;
			Console.WriteLine($"    {totalBytes / iterations:N0} B/frame, {keyframes} keyframe(s), {ms:F1} ms/frame ~{1000 / ms:F0} fps");
		}
	}

	private static CapturedFrame? Capture(DxgiScreenCapture capture, int monitor)
	{
		CapturedFrame? frame = null;
		for (int attempt = 0; attempt < 10 && frame is null; attempt++)
			frame = capture.CaptureAsync(monitor, 1000);

		if (frame is null)
			Console.WriteLine($"monitor {monitor}: no frame");

		return frame;
	}
}
