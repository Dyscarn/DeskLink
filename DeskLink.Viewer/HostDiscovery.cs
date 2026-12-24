using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DeskLink.Core.Net;
using DeskLink.Core;

namespace DeskLink.Viewer;

internal sealed record DiscoveredHost(
	string Address,
	string HostName,
	int Port,
	bool Pinned,
	DateTimeOffset LastSeen);

internal sealed class HostDiscovery : IDisposable
{
	private const int QUERY_INTERVAL_MS = 250;
	private static readonly TimeSpan MAX_AGE = TimeSpan.FromSeconds(0.5);

	private readonly UdpClient _udp;
	private readonly CancellationTokenSource _cts;
	private readonly Task _queryTask;
	private readonly Task _receiveTask;
	private readonly Lock _lock = new();
	private readonly Dictionary<string, DiscoveredHost> _hosts = new(StringComparer.OrdinalIgnoreCase);
	private int _disposed;

	private HostDiscovery(UdpClient udp, CancellationToken ct)
	{
		_udp = udp;
		_cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
		CancellationToken workerCt = _cts.Token;
		_queryTask = Task.Run(() => QueryLoopAsync(workerCt), workerCt);
		_receiveTask = Task.Run(() => ReceiveLoopAsync(workerCt), workerCt);
	}

	private async Task QueryLoopAsync(CancellationToken ct)
	{
		byte[] query = DiscoveryProtocol.CreateQuery();

		while (!ct.IsCancellationRequested)
		{
			foreach (IPEndPoint target in GetBroadcastTargets())
			{
				try
				{
					await _udp.SendAsync(query, query.Length, target);
				}
				catch (SocketException)
				{
					// an adapter can disappear while probing
				}
				catch (ObjectDisposedException)
				{
					return;
				}
			}

			try
			{
				await Task.Delay(QUERY_INTERVAL_MS, ct);
			}
			catch (OperationCanceledException)
			{
				return;
			}
		}
	}

	private static IEnumerable<IPEndPoint> GetBroadcastTargets()
	{
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase)
		{
			IPAddress.Broadcast.ToString()
		};

		yield return new IPEndPoint(IPAddress.Broadcast, DiscoveryProtocol.DISCOVERY_PORT);

		foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
		{
			if (ni.OperationalStatus != OperationalStatus.Up)
				continue;

			if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
				continue;

			foreach (UnicastIPAddressInformation address in ni.GetIPProperties().UnicastAddresses)
			{
				IPAddress ip = address.Address;

				if (ip.AddressFamily != AddressFamily.InterNetwork)
					continue;

				if (IPAddress.IsLoopback(ip))
					continue;

				IPAddress? mask = address.IPv4Mask;
				if (mask == null)
					continue;

				byte[] ipBytes = ip.GetAddressBytes();
				byte[] maskBytes = mask.GetAddressBytes();

				if (maskBytes.All(b => b == 0))
					continue;

				byte[] broadcastBytes = new byte[4];
				for (int i = 0; i < 4; i++)
					broadcastBytes[i] = (byte)(ipBytes[i] | (maskBytes[i] ^ 0xFF));

				IPAddress broadcast = new(broadcastBytes);
				if (seen.Add(broadcast.ToString()))
					yield return new IPEndPoint(broadcast, DiscoveryProtocol.DISCOVERY_PORT);
			}
		}
	}

	private async Task ReceiveLoopAsync(CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			UdpReceiveResult result;

			try
			{
				result = await _udp.ReceiveAsync(ct);
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (ObjectDisposedException)
			{
				return;
			}
			catch (SocketException)
			{
				continue;
			}

			if (DiscoveryProtocol.TryDecodeGoodbye(result.Buffer, out DiscoveryGoodbye goodbye))
			{
				string? goodbyeAddress = goodbye.AdvertisedAddress ?? result.RemoteEndPoint.Address.ToString();

				if (TryParseIPv4(goodbyeAddress, out IPAddress? parsed))
					lock (_lock)
						_hosts.Remove(parsed!.ToString());

				continue;
			}

			if (!DiscoveryProtocol.TryDecodeResponse(result.Buffer, out DiscoveryResponse response))
				continue;

			string? addressText = response.AdvertisedAddress ?? result.RemoteEndPoint.Address.ToString();

			if (!TryParseIPv4(addressText, out IPAddress? address))
				continue;

			bool pinned;
			try
			{
				pinned = AuthenticationUtil.LoadPinnedFingerprint(address!.ToString()) != null;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				pinned = false;
			}

			DiscoveredHost host = new(
				address!.ToString(),
				response.HostName,
				response.TcpPort,
				pinned,
				DateTimeOffset.UtcNow
			);

			lock (_lock)
				_hosts[host.Address] = host;
		}
	}

	private static bool TryParseIPv4(string? text, out IPAddress? address)
	{
		address = null;

		return IPAddress.TryParse(text, out address) && address.AddressFamily == AddressFamily.InterNetwork;
	}

	public IReadOnlyList<DiscoveredHost> Snapshot()
	{
		DateTimeOffset cutoff = DateTimeOffset.UtcNow - MAX_AGE;

		lock (_lock)
		{
			foreach (string address in _hosts.Where(kv => kv.Value.LastSeen < cutoff).Select(kv => kv.Key).ToArray())
				_hosts.Remove(address);

			return _hosts.Values
				.OrderByDescending(h => h.Pinned)
				.ThenBy(h => h.HostName, StringComparer.OrdinalIgnoreCase)
				.ThenBy(h => h.Address, StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}
	}

	public static HostDiscovery? TryStart(CancellationToken ct)
	{
		try
		{
			UdpClient udp;
	
			try
			{
				udp = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryProtocol.VIEWER_DISCOVERY_PORT));
			}
			catch (SocketException)
			{
				// Another Viewer instance may already own the fixed port.
				// Fall back to an ephemeral port; on Linux this needs the
				// firewall to allow the LAN or the fixed port to be free.
				udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
			}
	
			udp.Client.EnableBroadcast = true;
	
			int localPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
			Log.Info("discovery", $"Searching for DeskLink Hosts on the LAN (UDP {localPort}).");
			return new HostDiscovery(udp, ct);
		}
		catch (Exception ex) when (ex is SocketException or IOException)
		{
			Log.Warn("discovery", $"LAN discovery unavailable: {ex.Message}");
			return null;
		}
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
			return;

		_cts.Cancel();
		_udp.Dispose();

		try
		{
			Task.WaitAll([ _queryTask, _receiveTask ], TimeSpan.FromSeconds(1));
		}
		catch (AggregateException)
		{
			// shutdown races are expected
		}

		if (_queryTask.IsCompleted && _receiveTask.IsCompleted)
			_cts.Dispose();
	}
}
