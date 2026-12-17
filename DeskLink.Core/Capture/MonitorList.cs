namespace DeskLink.Core.Capture;

/// <summary>
/// Monitor info.
/// </summary>
/// <param name="Monitors">All available monitors.</param>
/// <param name="SelectedMonitor">What monitor is currently selected.</param>
public sealed record MonitorList(
	IReadOnlyList<MonitorInfo> Monitors,
	int SelectedMonitor);
