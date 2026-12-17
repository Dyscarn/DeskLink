namespace DeskLink.Core.Capture;

// this class has some of the most freaky math I've done yet, don't make me do this again nor explain it please

/// <summary>
/// Draws a DXGI pointer overlay onto a BGRA frame.
/// </summary>
internal static class CursorCompositor
{
	public static void Draw(
		Span<byte> destination,
		int frameWidth,
		int frameHeight,
		int rowStride,
		CursorOverlay cursor)
	{
		if(!cursor.Visible || cursor.Width <= 0 || cursor.Height <= 0 || cursor.Pitch <= 0)
			return;
		
		// monochrome pointers store an AND mask followed by an XOR mask, so Height is doubled
		int cursorHeight = cursor.ShapeType == CursorShapeType.Monochrome ? cursor.Height / 2 : cursor.Height;
		
		if(cursorHeight <= 0)
			return;
		
		int left = Math.Max(0, cursor.X);
		int top = Math.Max(0, cursor.Y);
		int right = Math.Min(frameWidth, cursor.X + cursor.Width);
		int bottom = Math.Min(frameHeight, cursor.Y + cursorHeight);
		
		if(left >= right || top >= bottom)
			return;
		
		if(rowStride < frameWidth * 4 || destination.Length < rowStride * frameHeight)
			throw new ArgumentException("Destination buffer is too small.", nameof(destination));
		
		long sourceBytes = (long)cursor.Pitch * cursor.Height;
		if(cursor.Pixels.Length < sourceBytes)
			return;
		
		switch(cursor.ShapeType)
		{
			case CursorShapeType.Color:
				DrawColor(destination, cursor, left, top, right, bottom, rowStride);
				break;
			case CursorShapeType.MaskedColor:
				DrawMaskedColor(destination, cursor, left, top, right, bottom, rowStride);
				break;
			case CursorShapeType.Monochrome:
				DrawMonochrome(destination, cursor, left, top, right, bottom, rowStride);
				break;
		}
	}
	
	private static void DrawColor(
		Span<byte> destination,
		CursorOverlay cursor,
		int left,
		int top,
		int bottom,
		int right,
		int rowStride)
	{
		ReadOnlySpan<byte> source = cursor.Pixels;
		
		for(int y = top; y < bottom; y++)
		{
			int sourceRow = (y - cursor.Y) * cursor.Pitch;
			int destinationRow = y * rowStride;
			
			for(int x = left; x < right; x++)
			{
				int sx = sourceRow + (x - cursor.X) * 4;
				int dx = destinationRow + x * 4;
				byte alpha = source[sx + 3];
				
				if(alpha == 0)
					continue;
				
				if(alpha == 255)
				{
					destination[dx] = source[sx];
					destination[dx + 1] = source[sx + 1];
					destination[dx + 2] = source[sx + 2];
				}
				else
				{
					int inverse = 255 - alpha;
					
					destination[dx] = (byte)((source[sx] * alpha + destination[dx] * inverse + 127) / 255);
					destination[dx + 1] = (byte)((source[sx + 1] * alpha + destination[dx + 1] * inverse + 127) / 255);
					destination[dx + 2] = (byte)((source[sx + 2] * alpha + destination[sx + 2] * inverse + 127) / 255);
				}
				
				destination[dx + 3] = 255;
			}
		}
	}
	
	private static void DrawMaskedColor(
		Span<byte> destination,
		CursorOverlay cursor,
		int left,
		int top,
		int bottom,
		int right,
		int rowStride)
	{
		ReadOnlySpan<byte> source = cursor.Pixels;

		for (int y = top; y < bottom; y++)
		{
			int sourceRow = (y - cursor.Y) * cursor.Pitch;
			int destinationRow = y * rowStride;

			for (int x = left; x < right; x++)
			{
				int sx = sourceRow + (x - cursor.X) * 4;
				int dx = destinationRow + x * 4;
				byte mask = source[sx + 3];

				// 0x00 replaces the screen pixel, 0xFF XORs with it
				if (mask == 0)
				{
					destination[dx] = source[sx];
					destination[dx + 1] = source[sx + 1];
					destination[dx + 2] = source[sx + 2];
				}
				else
				{
					destination[dx] ^= source[sx];
					destination[dx + 1] ^= source[sx + 1];
					destination[dx + 2] ^= source[sx + 2];
				}

				destination[dx + 3] = 255;
			}
		}
	}
		
	private static void DrawMonochrome(
		Span<byte> destination,
		CursorOverlay cursor,
		int left,
		int top,
		int right,
		int bottom,
		int rowStride)
	{
		ReadOnlySpan<byte> source = cursor.Pixels;
		int actualHeight = cursor.Height / 2;

		for (int y = top; y < bottom; y++)
		{
			int cursorY = y - cursor.Y;
			int andRow = cursorY * cursor.Pitch;
			int xorRow = (cursorY + actualHeight) * cursor.Pitch;
			int destinationRow = y * rowStride;

			for (int x = left; x < right; x++)
			{
				int cursorX = x - cursor.X;
				int byteOffset = cursorX >> 3;
				byte bit = (byte)(0x80 >> (cursorX & 7));

				bool andBit = (source[andRow + byteOffset] & bit) != 0;
				bool xorBit = (source[xorRow + byteOffset] & bit) != 0;

				int dx = destinationRow + x * 4;

				if (!andBit && !xorBit)
				{
					// opaque black
					destination[dx] = 0;
					destination[dx + 1] = 0;
					destination[dx + 2] = 0;
					destination[dx + 3] = 255;
				}
				else if (!andBit && xorBit)
				{
					// opaque white
					destination[dx] = 255;
					destination[dx + 1] = 255;
					destination[dx + 2] = 255;
					destination[dx + 3] = 255;
				}
				else if (andBit && !xorBit)
				{
					// transparent: keep the desktop pixel
				}
				else
				{
					// invert the desktop pixel
					destination[dx] = (byte)~destination[dx];
					destination[dx + 1] = (byte)~destination[dx + 1];
					destination[dx + 2] = (byte)~destination[dx + 2];
				}
			}
		}
	}
}
