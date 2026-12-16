namespace DeskLink.Core.Capture;

public interface IScreenCapture : IDisposable
{
    IReadOnlyList<MonitorInfo> Monitors { get; }
    CapturedFrame? CaptureAsync(int monitorIndex, int timeoutMs);
}