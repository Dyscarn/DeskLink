using System.Runtime.InteropServices;
using SkiaSharp;

namespace DeskLink.Core.Capture;

/// <summary>
/// Encodes captured frames as JPEG. JPEG is a lossy, over-engineered pain in the ass, but it keeps the stream small enough to send.
/// </summary>
public sealed class JpegFrameEncoder : IFrameEncoder
{
    private readonly int _quality;
    public JpegFrameEncoder(int quality = 85) => _quality = quality;

    public byte[] Encode(CapturedFrame f)
    {
        // skia has its own image types, so we translate from our plain pixel buffer
        SKImageInfo info = new(f.Width, f.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKBitmap bitmap = new(info);
        Marshal.Copy(f.BgraPixels, 0, bitmap.GetPixels(), f.BgraPixels.Length);
        using SKImage image = SKImage.FromBitmap(bitmap);
        // beautiful.
        using SKData data = image.Encode(SKEncodedImageFormat.Jpeg, _quality);
        return data.ToArray();
    }
}
