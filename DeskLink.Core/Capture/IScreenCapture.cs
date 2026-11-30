namespace DeskLink.Core.Capture;

public interface IScreenCapture : IDisposable
{
    IReadOnlyList<MonitorInfo> Monitors { get; }
    Task<CapturedFrame?> CaptureAsync(int monitorIndex, int timeoutMs);
}