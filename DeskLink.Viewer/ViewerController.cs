using System.Net;

namespace DeskLink.Viewer;

internal sealed class ViewerController : IAsyncDisposable
{
	private readonly ViewerState _state;
	private readonly ViewerPrompter _prompter;
	private readonly CancellationToken _appToken;
	private readonly SemaphoreSlim _gate = new(1, 1);

	private CancellationTokenSource? _sessionCts;
	private Task? _sessionTask;
	private bool _disposed;

	public ViewerController(ViewerState state, ViewerPrompter prompter, CancellationToken appToken)
	{
		_state = state;
		_prompter = prompter;
		_appToken = appToken;
	}

	public static bool IsValidHost(string host)
	{
		if (string.IsNullOrWhiteSpace(host))
			return false;

		host = host.Trim();

		if (host.Length > 253)
			return false;

		if (IPAddress.TryParse(host, out IPAddress? address))
			return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

		foreach (char c in host)
			if (!char.IsLetterOrDigit(c) && c != '.' && c != '-')
				return false;

		return true;
	}

	public async Task<bool> ConnectAsync(string host)
	{
		if (!IsValidHost(host))
			return false;

		host = host.Trim();

		await _gate.WaitAsync(_appToken);

		try
		{
			if (_disposed)
				return false;

			await StopCurrentAsync();

			CancellationTokenSource sessionCts = CancellationTokenSource.CreateLinkedTokenSource(_appToken);

			_state.SetConnecting(host);
			_sessionCts = sessionCts;
			_sessionTask = ViewerSessionRunner.RunAsync(host, _state, _prompter, sessionCts.Token);

			return true;
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task DisconnectAsync()
	{
		await _gate.WaitAsync(_appToken);

		try
		{
			await StopCurrentAsync();
			_state.SetIdle();
		}
		finally
		{
			_gate.Release();
		}
	}

	private async Task StopCurrentAsync()
	{
		CancellationTokenSource? cts = _sessionCts;
		Task? task = _sessionTask;

		_sessionCts = null;
		_sessionTask = null;

		if (cts != null)
		{
			try
			{
				cts.Cancel();
			}
			catch (ObjectDisposedException)
			{
				// already disposed
			}
		}

		if (task != null)
		{
			try
			{
				await task;
			}
			catch (Exception)
			{
				// a cancelled session is expected to throw
			}
		}

		cts?.Dispose();
	}

	public async ValueTask DisposeAsync()
	{
		await _gate.WaitAsync(CancellationToken.None);

		try
		{
			_disposed = true;
			await StopCurrentAsync();
		}
		finally
		{
			_gate.Release();
			_gate.Dispose();
		}
	}
}
