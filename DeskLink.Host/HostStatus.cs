using DeskLink.Core;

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
	DateTimeOffset? SessionStartedAt,
	int SessionCount,
	HostStreamStats? Stream,
	IReadOnlyList<HostEvent> Events);

internal sealed record HostEvent(DateTimeOffset At, string Kind, string Message);

internal sealed record HostStreamStats(
	int Quality,
	double Fps,
	double BytesPerSecond,
	long Sent,
	long Skipped,
	double AvgWriteMs);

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
		
		AddEvent("info", "Waiting for a viewer.");
	}
	
	public void ViewerConnected(string address)
	{
		int session;
		
		lock (_lock)
		{
			_state = HostSessionState.Authenticating;
			_viewerAddress = address;
			_lastError = null;
			_stream = null;
			session = ++_sessionCount;
		}
		
		AddEvent("info", $"Viewer connected from {address} (session #{session})");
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
		
		AddEvent("info", $"Authenticated; {monitorCount} monitor(s), selected {selectedMonitor}.");
	}
	
	public void SelectMonitor(int index)
	{
		lock (_lock)
			_selectedMonitor = index;
		
		AddEvent("info", $"Viewer selected monitor {index}.");
	}
	
	public void SetError(string message)
	{
		lock (_lock)
			_lastError = message;
		
		AddEvent("error", message);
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
			_stream = null;
		}
		
		AddEvent("info", "Viewer disconnected.");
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
			_stream = null;
		}
		
		AddEvent("info", "Host stopped.");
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
				_sessionStartedAt,
				_sessionCount,
				_stream,
				_events.ToArray()
			);
		}
	}
	
	private const int MAX_EVENTS = 30;

	private readonly Queue<HostEvent> _events = new();
	private HostStreamStats? _stream;
	private int _sessionCount;

	public void AddEvent(string kind, string message)
	{
		lock (_lock)
		{
			_events.Enqueue(new HostEvent(DateTimeOffset.UtcNow, kind, message));

			while (_events.Count > MAX_EVENTS)
				_events.Dequeue();
		}

		switch (kind)
		{
			case "warn": Log.Warn("host", message); break;
			case "error": Log.Error("host", message); break;
			default: Log.Info("host", message); break;
		}
	}

	public void UpdateStream(HostStreamStats stats)
	{
		lock (_lock)
			_stream = stats;
	}
}
