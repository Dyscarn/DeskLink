namespace DeskLink.Core.Capture;

/// <summary>
/// A raw, uncompressed frame captured from a monitor.
/// </summary>
/// <param name="Width">Width of the frame in pixels.</param>
/// <param name="Height">Height of the frame in pixels.</param>
/// <param name="Stride">Number of bytes per row, which can be larger than the width times four because of GPU padding.</param>
/// <param name="BgraPixels">Raw pixel data in BGRA order, starting from the top row.</param>
/// <param name="MonitorIndex">Index of the monitor this frame came from.</param>
public sealed record CapturedFrame(
	int Width, int Height, int Stride,
	byte[] BgraPixels,
	int MonitorIndex,
	CursorOverlay? Cursor = null);