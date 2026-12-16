using DeskLink.Core.Capture;

namespace DeskLink.Host.Capture;

internal static class FrameDumper
{
    public static void WriteBitmap(string path, CapturedFrame f)
    {
        int rowSize = f.Stride;
        int pixelBytes = rowSize * f.Height;
        int fileSize = 54 + pixelBytes;

        using FileStream fs = File.Create(path);
        using BinaryWriter w = new(fs);
        w.Write((byte)'B');
        w.Write((byte)'M');
        w.Write(fileSize);
        w.Write(0);
        w.Write(54);
        w.Write(40);
        w.Write(f.Width);
        w.Write(-f.Height);
        w.Write((short)1);
        w.Write((short)32);
        w.Write(0);
        w.Write(pixelBytes);
        w.Write(2835);
        w.Write(2835);
        w.Write(0);
        w.Write(0);
        w.Write(f.BgraPixels);
    }
}