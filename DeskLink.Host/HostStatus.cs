using System.Net;
using DeskLink.Core;
using DeskLink.Core.Capture;

namespace DeskLink.Host;

internal enum HostSessionState
{
	Setup,
	Starting,
	Waiting,
	Authenticating,
	Streaming,
	Stopping,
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
	string Codec,
	string? LastError,
	DateTimeOffset? SessionStartedAt,
	int SessionCount,
	HostStreamStats? Stream,
	IReadOnlyList<HostEvent> Events,
	IReadOnlyList<HostNetworkCandidate> NetworkCandidates);

internal sealed record HostEvent(DateTimeOffset At, string Kind, string Message);

internal sealed record HostStreamStats(
	string Codec,
	int Quality,
	double Fps,
	double BytesPerSecond,
	long Sent,
	long Skipped,
	double AvgWriteMs);

internal sealed class HostStatus
{
	private readonly Lock _lock = new();

	private HostSessionState _state = HostSessionState.Setup;
	private string _pin = "";
	private string _fingerprint = "";
	private string _listenAddress = "";
	private IReadOnlyList<string> _reachableAddresses = [];
	private IReadOnlyList<HostNetworkCandidate> _networkCandidates = [];
	private string? _viewerAddress;
	private int _monitorCount;
	private int _selectedMonitor = -1;
	private string? _lastError;
	private DateTimeOffset? _sessionStartedAt;
	private FrameCodec _codec = HostOptions.Codec;
	private TaskCompletionSource<IPAddress> _listenTcs =
		new(TaskCreationOptions.RunContinuationsAsynchronously);
	private Action? _stopListening;

	public void InitializeSetup(
		string pin,
		string fingerprint,
		IReadOnlyList<HostNetworkCandidate> networkCandidates)
	{
		lock (_lock)
		{
			_pin = pin;
			_fingerprint = fingerprint;
			_networkCandidates = networkCandidates;
			_state = HostSessionState.Setup;
			_stopListening = null;
			_listenTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
		}

		AddEvent("info", "Select a network interface and start listening.");
	}

	public bool TryRequestListen(string requestedAddress, out string error)
	{
		error = "";
		List<HostNetworkCandidate> candidates = NetworkSelector.GetCandidates();
		IPAddress parsed;
	
		lock (_lock)
		{
			if (_state != HostSessionState.Setup)
			{
				error = "Host is already listening or starting.";
				return false;
			}
	
			if (!NetworkSelector.TryResolveAddress(requestedAddress, candidates, out parsed, out error))
				return false;
	
			_networkCandidates = candidates;
			_state = HostSessionState.Starting;
			_lastError = null;
			_listenTcs.TrySetResult(parsed);
		}
	
		AddEvent("info", $"Starting listener on {parsed}.");
		return true;
	}

	public Task<IPAddress> WaitForListenRequestAsync(CancellationToken ct)
	{
		Task<IPAddress> task;

		lock (_lock)
			task = _listenTcs.Task;

		return task.WaitAsync(ct);
	}

	public void ListenStarted(
		string listenAddress,
		IReadOnlyList<string> reachableAddresses,
		Action stopListening)
	{
		lock (_lock)
		{
			_listenAddress = listenAddress;
			_reachableAddresses = reachableAddresses;
			_state = HostSessionState.Waiting;
			_stopListening = stopListening;
		}
	
		AddEvent("info", $"Listening on {listenAddress}.");
	}

	public void ListenFailed(string message)
	{
		lock (_lock)
		{
			_lastError = message;
			_state = HostSessionState.Setup;
			_listenTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
		}

		AddEvent("error", message);
	}

	public bool TryRequestStopListen(out string error)
	{
		error = "";
		Action? stop;
	
		lock (_lock)
		{
			if (_state is not (HostSessionState.Waiting
				or HostSessionState.Authenticating
				or HostSessionState.Streaming))
			{
				error = "Host is not listening.";
				return false;
			}
	
			_state = HostSessionState.Stopping;
			stop = _stopListening;
			_stopListening = null;
		}
	
		AddEvent("info", "Stopping listener...");
		stop?.Invoke();
		return true;
	}
	
	public void ListenStopped()
	{
		lock (_lock)
		{
			_state = HostSessionState.Setup;
			_listenAddress = "";
			_reachableAddresses = [];
			_viewerAddress = null;
			_monitorCount = 0;
			_selectedMonitor = -1;
			_sessionStartedAt = null;
			_stream = null;
			_stopListening = null;
			_listenTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
		}
	
		AddEvent("info", "Stopped listening.");
	}

	public FrameCodec Codec
	{
		get
		{
			lock (_lock)
				return _codec;
		}
	}

	public void SetCodec(FrameCodec codec)
	{
		bool changed;

		lock (_lock)
		{
			changed = _codec != codec;
			_codec = codec;
		}

		if (changed)
			AddEvent("info", $"Encoding set to {(codec == FrameCodec.H264 ? "H.264" : "JPEG")}.");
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
			if (_state != HostSessionState.Stopping)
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
			_stopListening = null;
			_sessionStartedAt = null;
			_stream = null;
		}

		AddEvent("info", "Host stopped.");
	}

	public HostStatusSnapshot Snapshot()
	{
		List<HostNetworkCandidate> candidates = NetworkSelector.GetCandidates();
	
		lock (_lock)
		{
			_networkCandidates = candidates;
	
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
				_codec == FrameCodec.H264 ? "h264" : "jpeg",
				_lastError,
				_sessionStartedAt,
				_sessionCount,
				_stream,
				_events.ToArray(),
				_networkCandidates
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
