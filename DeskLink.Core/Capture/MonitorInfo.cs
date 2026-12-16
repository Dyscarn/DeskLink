namespace DeskLink.Core.Capture;

public sealed record MonitorInfo(
    int Index,
    string DeviceName,
    int X, int Y,
    int Width, int Height,
    bool IsPrimary);