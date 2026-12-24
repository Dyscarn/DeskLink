using System.Net;
using System.Net.Sockets;
using DeskLink.Core;
using DeskLink.Core.Message;
using DeskLink.Core.Net;

namespace DeskLink.Host;

internal sealed class DiscoveryResponder : IDisposable
{
	private const int MIN_REPLY_INTERVAL_MS = 50;
	private const int REMEMBER_VIEWER_MS = 5_000;
	private const int MAX_REMEMBERED_VIEWERS = 64;

	private readonly UdpClient _udp;
	private readonly CancellationTokenSource _cts;
	private readonly Task _task;
	private readonly string _hostName;
	private readonly int _tcpPort;
	private readonly IPAddress? _advertisedAddress;
	private readonly Dictionary<IPEndPoint, long> _recentViewers = [];
	private int _disposed;

	private DiscoveryResponder(
		UdpClient udp,
		string hostName,
		int tcpPort,
		IPAddress? advertisedAddress,
		CancellationToken appCt)
	{
		_udp = udp;
		_cts = CancellationTokenSource.CreateLinkedTokenSource(appCt);
		_hostName = hostName;
		_tcpPort = tcpPort;
		_advertisedAddress = advertisedAddress;
		CancellationToken ct = _cts.Token;
		_task = Task.Run(() => RunAsync(ct), ct);
	}

	public static DiscoveryResponder? TryStart(IPAddress listenAddress, CancellationToken appCt)
	{
		try
		{
			UdpClient udp = new(new IPEndPoint(IPAddress.Any, DiscoveryProtocol.DISCOVERY_PORT));

			IPAddress? advertisedAddress = listenAddress.Equals(IPAddress.Any) ? null : listenAddress;

			DiscoveryResponder responder = new(
				udp,
				Environment.MachineName,
				ProtocolConstants.NET_PORT,
				advertisedAddress,
				appCt
			);

			Log.Info("discovery", $"LAN discovery listening on UDP {DiscoveryProtocol.DISCOVERY_PORT}.");
			return responder;
		}
		catch (Exception ex) when (ex is SocketException or IOException)
		{
			Log.Warn("discovery", $"LAN discovery unavailable on UDP {DiscoveryProtocol.DISCOVERY_PORT}: {ex.Message}");
			return null;
		}
	}

	private async Task RunAsync(CancellationToken ct)
	{
		byte[] response = DiscoveryProtocol.CreateResponse(_hostName, _tcpPort, _advertisedAddress);
		DateTime lastReply = DateTime.MinValue;

		while (!ct.IsCancellationRequested)
		{
			UdpReceiveResult result;

			try
			{
				result = await _udp.ReceiveAsync(ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
			catch (ObjectDisposedException)
			{
				break;
			}
			catch (SocketException)
			{
				continue;
			}

			if (!DiscoveryProtocol.IsQuery(result.Buffer))
				continue;

			DateTime now = DateTime.UtcNow;
			if ((now - lastReply).TotalMilliseconds < MIN_REPLY_INTERVAL_MS)
				continue;

			RememberViewer(result.RemoteEndPoint);

			lastReply = now;

			try
			{
				await _udp.SendAsync(response, response.Length, result.RemoteEndPoint);
			}
			catch (SocketException)
			{
				// the viewer may have gone away; discovery is best-effort
			}
			catch (ObjectDisposedException)
			{
				break;
			}
		}

		await SendGoodbyeAsync();
	}

	private void RememberViewer(IPEndPoint endpoint)
	{
		long now = Environment.TickCount64;

		foreach (IPEndPoint stale in _recentViewers
			.Where(kv => now - kv.Value < REMEMBER_VIEWER_MS)
			.Select(kv => kv.Key)
			.ToArray())
			_recentViewers.Remove(stale);

		if (!_recentViewers.ContainsKey(endpoint) && _recentViewers.Count >= MAX_REMEMBERED_VIEWERS)
			return;

		_recentViewers[endpoint] = now;
	}

	private async Task SendGoodbyeAsync()
	{
		if (_recentViewers.Count == 0)
			return;

		byte[] payload = DiscoveryProtocol.CreateGoodbye(_advertisedAddress);
		long now = Environment.TickCount64;

		foreach ((IPEndPoint endpoint, long seen) in _recentViewers)
		{
			if (now - seen > REMEMBER_VIEWER_MS)
				continue;

			try
			{
				await _udp.SendAsync(payload, payload.Length, endpoint);
			}
			catch (SocketException)
			{
				// Viewer may have disappeared; goodbye is best effort
			}
			catch (ObjectDisposedException)
			{
				return;
			}
		}
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
			return;

		_cts.Cancel();

		try
		{
			_task.Wait(TimeSpan.FromSeconds(1));
		}
		catch (AggregateException)
		{
			// shutdown races are expected
		}
		
		_udp.Dispose();

		if (_task.IsCompleted)
			_cts.Dispose();
	}
}
