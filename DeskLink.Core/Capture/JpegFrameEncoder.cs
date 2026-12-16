using System.Runtime.InteropServices;
using SkiaSharp;

namespace DeskLink.Core.Capture;

public sealed class JpegFrameEncoder : IFrameEncoder
{
    private readonly int _quality;
    public JpegFrameEncoder(int quality = 85) => _quality = quality;

    public byte[] Encode(CapturedFrame f)
    {
        SKImageInfo info = new(f.Width, f.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKBitmap bitmap = new(info);
        Marshal.Copy(f.BgraPixels, 0, bitmap.GetPixels(), f.BgraPixels.Length);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Jpeg, _quality);
        return data.ToArray();
    }
}
