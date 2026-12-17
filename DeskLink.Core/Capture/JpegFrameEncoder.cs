using System.Runtime.InteropServices;
using SkiaSharp;

namespace DeskLink.Core.Capture;

/// <summary>
/// Encodes captured frames as JPEG. JPEG is a lossy, over-engineered pain in the ass, but it keeps the stream small enough to send.
/// </summary>
public sealed class JpegFrameEncoder : IFrameEncoder
{
    private readonly int _quality;
    private SKBitmap? _bitmap;

    public JpegFrameEncoder(int quality = 85) => _quality = quality;

    public int Encode(CapturedFrame f, Span<byte> destination)
    {
        if(_bitmap is null || _bitmap.Width != f.Width || _bitmap.Height != f.Height)
        {
            _bitmap?.Dispose();
            _bitmap = new SKBitmap(new SKImageInfo(f.Width, f.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        }

        Marshal.Copy(f.BgraPixels, 0, _bitmap.GetPixels(), f.BgraPixels.Length);

        using SKData data = _bitmap.Encode(SKEncodedImageFormat.Jpeg, _quality);
        ReadOnlySpan<byte> encoded = data.AsSpan();
        if(encoded.Length > destination.Length)
            throw new InvalidOperationException("Destination buffer is too small for the encoded frame.");

        encoded.CopyTo(destination);
        return encoded.Length;
    }

    public void Dispose() => _bitmap?.Dispose();
}
