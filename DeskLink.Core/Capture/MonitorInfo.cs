namespace DeskLink.Core.Capture;

/// <summary>
/// Basic description of a monitor we can capture.
/// </summary>
/// <param name="Index">Zero-based index of the monitor, used to reference it when capturing frames.</param>
/// <param name="DeviceName">System device name of the monitor.</param>
/// <param name="X">Horizontal position of the monitor's top-left corner in virtual desktop coordinates.</param>
/// <param name="Y">Vertical position of the monitor's top-left corner in virtual desktop coordinates.</param>
/// <param name="Width">Width of the monitor in pixels.</param>
/// <param name="Height">Height of the monitor in pixels.</param>
/// <param name="IsPrimary">Whether this is the primary monitor.</param>
public sealed record MonitorInfo(
    int Index,
    string DeviceName,
    int X, int Y,
    int Width, int Height,
    bool IsPrimary);