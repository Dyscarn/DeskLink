using DeskLink.Core.Capture;

namespace DeskLink.Viewer;

sealed class ViewerState
{
	private int _selectedMonitor;
	
	public ViewerState(IReadOnlyList<MonitorInfo> monitors, int selectedMonitor)
	{
		Monitors = monitors;
		_selectedMonitor = selectedMonitor;
	}
	
	public IReadOnlyList<MonitorInfo> Monitors { get; }
	
	public int SelectedMonitor => Volatile.Read(ref _selectedMonitor);
	
	public bool SelectMonitor(int index)
	{
		if(!Monitors.Any(m => m.Index == index))
			return false;
		
		Volatile.Write(ref _selectedMonitor, index);
		return true;
	}
}
