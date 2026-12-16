using DeskLink.Core.Capture;

namespace DeskLink.Host.Capture;

/// <summary>
/// Writes captured frames to uncompressed BMP files for debugging.
/// </summary>
internal static class FrameDumper
{
    public static void WriteBitmap(string path, CapturedFrame f)
    {
        // 54 byte header + raw pixels. no compression, no drama
        int rowSize = f.Stride;
        int pixelBytes = rowSize * f.Height;
        int fileSize = 54 + pixelBytes;

        using FileStream fs = File.Create(path);
        using BinaryWriter w = new(fs);
        // "BM", the least exciting magic number ever
        w.Write((byte)'B');
        w.Write((byte)'M');
        w.Write(fileSize);
        w.Write(0);
        w.Write(54);
        w.Write(40);
        w.Write(f.Width);
        // negative height means rows go top to bottom, otherwise the image is upside down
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
