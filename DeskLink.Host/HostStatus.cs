namespace DeskLink.Host;

internal enum HostSessionState
{
	Starting,
	Waiting,
	Authenticating,
	Streaming,
	Stopped,
}

internal sealed record HostStatusSnapshot(
	string State,
	string Pin,
	string Fingerprint,
	string ListenAddress,
	IReadOnlyList<string> ReachableAddresses,
	string? ViewerAddress,
	int MonitorCount,
	int SelectedMonitor,
	int TargetFps,
	string? LastError,
	DateTimeOffset? SessionStartedAt);

internal sealed class HostStatus
{
	private readonly object _lock = new();
	
	private HostSessionState _state = HostSessionState.Starting;
	private string _pin = "";
	private string _fingerprint = "";
	private string _listenAddress = "";
	private IReadOnlyList<string> _reachableAddresses = Array.Empty<string>();
	private string? _viewerAddress;
	private int _monitorCount;
	private int _selectedMonitor = -1;
	private string? _lastError;
	private DateTimeOffset? _sessionStartedAt;
	
	public void Initialize(
		string pin,
		string fingerprint,
		string listenAddress,
		IReadOnlyList<string> reachableAddresses)
	{
		lock (_lock)
		{
			_pin = pin;
			_fingerprint = fingerprint;
			_listenAddress = listenAddress;
			_reachableAddresses = reachableAddresses;
			_state = HostSessionState.Waiting;
		}
	}
	
	public void ViewerConnected(string address)
	{
		lock (_lock)
		{
			_state = HostSessionState.Authenticating;
			_viewerAddress = address;
			_lastError = null;
		}
	}
	
	public void Authenticated(int monitorCount, int selectedMonitor)
	{
		lock (_lock)
		{
			_state = HostSessionState.Streaming;
			_monitorCount = monitorCount;
			_selectedMonitor = selectedMonitor;
			_sessionStartedAt = DateTimeOffset.UtcNow;
		}
	}
	
	public void SelectMonitor(int index)
	{
		lock (_lock)
			_selectedMonitor = index;
	}
	
	public void SetError(string message)
	{
		lock (_lock)
		{
			_lastError = message;
			Console.WriteLine(message);
		}
	}
	
	public void ViewerDisconnected()
	{
		lock (_lock)
		{
			_state = HostSessionState.Waiting;
			_viewerAddress = null;
			_monitorCount = 0;
			_selectedMonitor = -1;
			_sessionStartedAt = null;
		}
	}
	
	public void SetStopped()
	{
		lock (_lock)
		{
			_state = HostSessionState.Stopped;
			_viewerAddress = null;
			_monitorCount = 0;
			_selectedMonitor = -1;
			_sessionStartedAt = null;
		}
	}
	
	public HostStatusSnapshot Snapshot()
	{
		lock (_lock)
		{
			return new HostStatusSnapshot(
				_state.ToString().ToLowerInvariant(),
				_pin,
				_fingerprint,
				_listenAddress,
				_reachableAddresses,
				_viewerAddress,
				_monitorCount,
				_selectedMonitor,
				HostOptions.TargetFps,
				_lastError,
				_sessionStartedAt
			);
		}
	}
}
