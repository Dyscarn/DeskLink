using DeskLink.Core.Capture;

namespace DeskLink.Host.Capture;

/// <summary>
/// Writes captured frames to uncompressed BMP files for debugging.
/// </summary>
internal static class FrameDumper
{
	private const int FILE_HEADER_SIZE = 14;
	private const int INFO_HEADER_SIZE = 40;
	private const int PIXEL_DATA_OFFSET = FILE_HEADER_SIZE + INFO_HEADER_SIZE; // 54
	private const short BITS_PER_PIXEL = 32;
	private const int PIXELS_PER_METER_72_DPI = 2835;

	public static void WriteBitmap(string path, CapturedFrame f)
	{
		// 54 byte header + raw pixels. no compression, no drama
		int pixelBytes = f.Stride * f.Height;

		using FileStream fs = File.Create(path);
		using BinaryWriter w = new(fs);

		WriteFileHeader(w, PIXEL_DATA_OFFSET + pixelBytes);
		WriteInfoHeader(w, f.Width, f.Height, pixelBytes);
		w.Write(f.BgraPixels, 0, pixelBytes);
	}

	private static void WriteFileHeader(BinaryWriter w, int fileSize)
	{
		// "BM", the least exciting magic number ever
		w.Write((byte)'B');
		w.Write((byte)'M');
		w.Write(fileSize);
		w.Write(0); // reserved
		w.Write(PIXEL_DATA_OFFSET);
	}

	private static void WriteInfoHeader(BinaryWriter w, int width, int height, int pixelBytes)
	{
		w.Write(INFO_HEADER_SIZE);
		w.Write(width);
		// negative height means rows go top to bottom, otherwise the image is upside down
		w.Write(-height);
		w.Write((short)1);                  // color planes, always 1
		w.Write(BITS_PER_PIXEL);
		w.Write(0);                         // BI_RGB, no compression
		w.Write(pixelBytes);
		w.Write(PIXELS_PER_METER_72_DPI);   // horizontal
		w.Write(PIXELS_PER_METER_72_DPI);   // vertical
		w.Write(0);                         // palette colors (none)
		w.Write(0);                         // important colors (all)
	}
}
