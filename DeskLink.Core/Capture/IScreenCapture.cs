namespace DeskLink.Core.Capture;

/// <summary>
/// Provides access to the available monitors and captures frames from them.
/// </summary>
public interface IScreenCapture : IDisposable
{
    IReadOnlyList<MonitorInfo> Monitors { get; }
    CapturedFrame? CaptureAsync(int monitorIndex, int timeoutMs);
}