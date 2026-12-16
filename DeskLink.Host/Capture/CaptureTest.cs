using DeskLink.Core.Capture;

namespace DeskLink.Host.Capture;

internal static class CaptureTest
{
    // list monitors and dump each one to a bmp so you can actually look at it
    public static void Run()
    {
        using DxgiScreenCapture capture = new();

        foreach(MonitorInfo m in capture.Monitors)
        {
            Console.WriteLine($"[{m.Index}] {m.DeviceName} {m.X},{m.Y} {m.Width}x{m.Height} primary={m.IsPrimary}");
        }

        for(int i = 0; i < capture.Monitors.Count; i++)
        {
            CapturedFrame? frame = null;
            for(int attempt = 0; attempt < 10 && frame is null; attempt++)
                frame = capture.CaptureAsync(i, 1000);
            if(frame is null) { Console.WriteLine($"monitor {i}: no frame"); continue; }

            string path = $"capture-{i}.bmp";
            FrameDumper.WriteBitmap(path, frame!);
            Console.WriteLine($"monitor{i}: wrote{path}");
        }
    }
}