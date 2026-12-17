namespace DeskLink.Core.Capture;

public enum CursorShapeType
{
	Monochrome,
	Color,
	MaskedColor,
}

public sealed record CursorOverlay(
	int X,
	int Y,
	bool Visible,
	int Width,
	int Height,
	int Pitch,
	CursorShapeType ShapeType,
	byte[] Pixels
);
