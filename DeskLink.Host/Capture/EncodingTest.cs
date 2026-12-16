using System.Diagnostics;
using DeskLink.Core.Capture;

namespace DeskLink.Host.Capture;

internal static class EncodingTest
{
    private static readonly int[] Qualities = { 70, 85, 92 };

    // quick benchmark: how big and how slow is jpeg at a few quality levels
    public static void Run()
    {
        using DxgiScreenCapture capture = new();

        for(int i = 0; i < capture.Monitors.Count; i++)
        {
            CapturedFrame? frame = null;
            for(int attempt = 0; attempt < 10 && frame is null; attempt++)
                frame = capture.CaptureAsync(i, 1000);
            
            if(frame is null)
            {
                Console.WriteLine($"monitor {i}: no frame");
                continue;
            }

            int raw = frame.BgraPixels.Length;
            Console.WriteLine($"[{i}] {frame.Width}x{frame.Height} raw={raw:N0} B");

            foreach(int q in Qualities)
            {
                JpegFrameEncoder enc = new(q);
                enc.Encode(frame);

                // encode a bunch of times so the stopwatch isn't dominated by startup noise
                const int iterations = 20;
                Stopwatch sw = Stopwatch.StartNew();
                byte[] jpeg = Array.Empty<byte>();
                for(int n = 0; n < iterations; n++)
                    jpeg = enc.Encode(frame);
                sw.Stop();

                double ms = sw.Elapsed.TotalMilliseconds / iterations;
                string path = $"capture-{i}-q{q}.jpg";
                File.WriteAllBytes(path, jpeg);

                Console.WriteLine($"    q{q}: {jpeg.Length:N0} B ({100 * jpeg.Length / raw:F1}% of raw) {ms:F1} ms/frame ~{1000 / ms:F0} fps");
            }
        }
    }
}
