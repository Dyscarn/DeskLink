using DeskLink.Core.Capture;

namespace DeskLink.Viewer;

enum ViewerSessionState
{
	Idle,
	Connecting,
	AwaitingFingerprint,
	AwaitingPin,
	Streaming,
	Reconnecting,
	Ended,
}

sealed record ViewerStateSnapshot(
	string State,
	string? Host,
	string? Reason,
	int Attempt,
	string? Fingerprint);

sealed record ViewerStreamingSnapshot(
	IReadOnlyList<MonitorInfo> Monitors,
	int SelectedMonitor,
	FrameHub Hub,
	HostConnection Connection);

sealed class ViewerState
{
	private readonly object _lock = new();
	private ViewerSessionState _state = ViewerSessionState.Idle;
	private string? _host;
	private IReadOnlyList<MonitorInfo> _monitors = Array.Empty<MonitorInfo>();
	private int _selectedMonitor = -1;
	private string? _selectedDeviceName;
	private string? _reason;
	private int _attempt;
	private string? _fingerprint;
	private FrameHub? _hub;
	private HostConnection? _connection;
	
	public ViewerSessionState State
	{
		get { lock (_lock) return _state; }
	}

	public string? Host
	{
		get { lock (_lock) return _host; }
	}
	
	public string? Reason
	{
		get { lock (_lock) return _reason; }
	}
	
	public int Attempt
	{
		get { lock (_lock) return _attempt; }
	}

	public string? Fingerprint
	{
		get{ lock (_lock) return _fingerprint; }
	}
	
	public IReadOnlyList<MonitorInfo> Monitors
	{
		get { lock (_lock) return _monitors; }
	}
	
	public int SelectedMonitor
	{
		get { lock (_lock) return _selectedMonitor; }
	}

	public ViewerStateSnapshot Snapshot()
	{
		lock (_lock)
		{
			return new ViewerStateSnapshot(
				ToWire(_state),
				_host,
				_reason,
				_attempt,
				_fingerprint
			);
		}
	}

	public void SetIdle()
	{
		lock (_lock)
		{
			_state = ViewerSessionState.Idle;
			_host = null;
			_monitors = Array.Empty<MonitorInfo>();
			_selectedMonitor = -1;
			_selectedDeviceName = null;
			_reason = null;
			_attempt = 0;
			_fingerprint = null;
			_hub = null;
			_connection = null;
		}
	}

	public void SetConnecting(string host)
	{
		lock (_lock)
		{
			if (!string.Equals(_host, host, StringComparison.OrdinalIgnoreCase))
			{
				_selectedDeviceName = null;
				_selectedMonitor = -1;
			}

			_host = host;
			_state = ViewerSessionState.Connecting;
			_monitors = Array.Empty<MonitorInfo>();
			_reason = null;
			_attempt = 0;
			_fingerprint = null;
			_hub = null;
			_connection = null;
		}
	}

	public void SetAwaitingFingerprint(string host, string fingerprint)
	{
		lock (_lock)
		{
			_host = host;
			_state = ViewerSessionState.AwaitingFingerprint;
			_fingerprint = fingerprint;
			_reason = null;
			_attempt = 0;
			_monitors = Array.Empty<MonitorInfo>();
			_hub = null;
			_connection = null;
		}
	}

	public void SetAwaitingPin(string host, string? reason)
	{
		lock (_lock)
		{
			_host = host;
			_state = ViewerSessionState.AwaitingPin;
			_reason = reason;
			_fingerprint = null;
			_attempt = 0;
			_monitors = Array.Empty<MonitorInfo>();
			_hub = null;
			_connection = null;
		}
	}
	
	public void SetStreaming(
		IReadOnlyList<MonitorInfo> monitors,
		int selectedMonitor,
		FrameHub hub,
		HostConnection connection)
	{
		lock (_lock)
		{
			_monitors = monitors;
			_selectedMonitor = selectedMonitor;
			_selectedDeviceName = monitors.FirstOrDefault(m => m.Index == selectedMonitor)?.DeviceName;
			_state = ViewerSessionState.Streaming;
			_reason = null;
			_attempt = 0;
			_fingerprint = null;
			_hub = hub;
			_connection = connection;
		}
	}
	
	public void SetReconnecting(string reason, int attempt)
	{
		lock (_lock)
		{
			_state = ViewerSessionState.Reconnecting;
			_reason = reason;
			_attempt = attempt;
			_fingerprint = null;
			_hub = null;
			_connection = null;
		}
	}
	
	public void SetEnded(string reason)
	{
		lock (_lock)
		{
			_state = ViewerSessionState.Ended;
			_reason = reason;
			_fingerprint = null;
			_hub = null;
			_connection = null;
		}
	}
	
	public bool TryGetStreaming(out ViewerStreamingSnapshot snapshot)
	{
		lock (_lock)
		{
			if(_state == ViewerSessionState.Streaming &&
				_hub != null &&
				_connection != null &&
				!_connection.IsDisposed)
			{
				snapshot = new ViewerStreamingSnapshot(_monitors, _selectedMonitor, _hub, _connection);
				return true;
			}
		}
		
		snapshot = null!;
		return false;
	}
	
	public bool SelectMonitor(int index)
	{
		lock (_lock)
		{
			MonitorInfo? monitor = _monitors.FirstOrDefault(m => m.Index == index);
			if (monitor == null)
				return false;
			
			_selectedMonitor = index;
			_selectedDeviceName = monitor.DeviceName;
			return true;
		}
	}

	public int ChooseMonitor(IReadOnlyList<MonitorInfo> monitors, int hostSelected)
	{
		lock (_lock)
		{
			if (_selectedDeviceName != null)
			{
				MonitorInfo? previous = monitors.FirstOrDefault(m => m.DeviceName == _selectedDeviceName);
				if (previous != null)
					return previous.Index;
			}

			if (monitors.Any(m => m.Index == hostSelected))
				return hostSelected;

			return monitors[0].Index;
		}
	}

	private static string ToWire(ViewerSessionState state) => state switch
	{
		ViewerSessionState.Idle => "idle",
		ViewerSessionState.Connecting => "connecting",
		ViewerSessionState.AwaitingFingerprint => "awaiting-fingerprint",
		ViewerSessionState.AwaitingPin => "awaiting-pin",
		ViewerSessionState.Streaming => "streaming",
		ViewerSessionState.Reconnecting => "reconnecting",
		ViewerSessionState.Ended => "ended",
		_ => "idle",
	};
}
