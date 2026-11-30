namespace DeskLink.Core.Capture;

public sealed record CapturedFrame(
    int Width, int Height, int Stride,
    byte[] BgraPixels,
    int MonitorIndex);