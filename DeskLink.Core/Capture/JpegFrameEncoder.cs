using System.Runtime.InteropServices;
using SkiaSharp;

namespace DeskLink.Core.Capture;

/// <summary>
/// Encodes captured frames as JPEG. JPEG is a lossy, over-engineered pain in the ass, but it keeps the stream small enough to send.
/// </summary>
public sealed class JpegFrameEncoder : IFrameEncoder
{
	private int _quality;
	public int Quality
	{
		get => _quality;
		set => _quality = Math.Clamp(value, 20, 95);
	}
	private SKBitmap? _bitmap;

	public JpegFrameEncoder(int quality = 85) => _quality = Math.Clamp(quality, 20, 95);

	public SKData Encode(CapturedFrame f)
	{
		if (_bitmap is null || _bitmap.Width != f.Width || _bitmap.Height != f.Height)
		{
			_bitmap?.Dispose();
			_bitmap = new SKBitmap(new SKImageInfo(f.Width, f.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
		}

		Marshal.Copy(f.BgraPixels, 0, _bitmap.GetPixels(), f.BgraPixels.Length);
		if (f.Cursor is { Visible: true } cursor)
			CursorCompositor.Draw(_bitmap.GetPixelSpan(), f.Width, f.Height, _bitmap.RowBytes, cursor);
		return _bitmap.Encode(SKEncodedImageFormat.Jpeg, _quality);
	}

	public void Dispose() => _bitmap?.Dispose();
}
