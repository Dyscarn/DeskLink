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
                using JpegFrameEncoder enc = new(q);
                byte[] encodedBuffer = new byte[raw + 65536]; // raw = W*H*4, safely above JPEG
                int len = enc.Encode(frame, encodedBuffer); // also warms up the bitmap for the benchmark

                // encode a bunch of times so the stopwatch isn't dominated by startup noise
                const int iterations = 20;
                Stopwatch sw = Stopwatch.StartNew();
                for(int n = 0; n < iterations; n++)
                    len = enc.Encode(frame, encodedBuffer);
                sw.Stop();

                File.WriteAllBytes($"capture-{i}-q{q}.jpg", encodedBuffer[..len]);

                double ms = sw.Elapsed.TotalMilliseconds / iterations;
                Console.WriteLine($"    q{q}: {len:N0} B ({100 * len / raw:F1}% of raw) {ms:F1} ms/frame ~{1000 / ms:F0} fps");
            }
        }
    }
}
