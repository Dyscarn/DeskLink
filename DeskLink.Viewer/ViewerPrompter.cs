namespace DeskLink.Viewer;

internal sealed class ViewerPrompter
{
	private readonly object _lock = new();
	private readonly ViewerState _state;
	private TaskCompletionSource<bool>? _fingerprintTcs;
	private TaskCompletionSource<string?>? _pinCts;

	public ViewerPrompter(ViewerState state)
	{
		_state = state;
	}

	public async Task<bool> ConfirmFingerprintAsync(string host, string fingerprint, CancellationToken ct)
	{
		TaskCompletionSource<bool> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

		lock (_lock)
		{
			_fingerprintTcs?.TrySetCanceled(ct);
			_pinCts?.TrySetCanceled(ct);
			_pinCts = null;
			_fingerprintTcs = tcs;
		}

		_state.SetAwaitingFingerprint(host, fingerprint);

		try
		{
			return await tcs.Task.WaitAsync(ct);
		}
		finally
		{
			bool current;
			lock (_lock)
			{
				current = ReferenceEquals(_fingerprintTcs, tcs);
				if (current)
					_fingerprintTcs = null;
			}

			if (current)
				_state.SetConnecting(host);
		}
	}

	public async Task<string?> RequestPinAsync(string host, string? reason, CancellationToken ct)
	{
		TaskCompletionSource<string?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

		lock (_lock)
		{
			_pinCts?.TrySetCanceled(ct);
			_fingerprintTcs?.TrySetCanceled(ct);
			_fingerprintTcs = null;
			_pinCts = tcs;
		}

		_state.SetAwaitingPin(host, reason);

		try
		{
			return await tcs.Task.WaitAsync(ct);
		}
		finally
		{
			bool current;
			lock (_lock)
			{
				current = ReferenceEquals(_pinCts, tcs);
				if (current)
					_pinCts = null;
			}

			if (current)
				_state.SetConnecting(host);
		}
	}

	public bool SubmitFingerprint(bool accept)
	{
		TaskCompletionSource<bool>? tcs;
		lock (_lock)
			tcs = _fingerprintTcs;

		return tcs?.TrySetResult(accept) ?? false;
	}

	public bool SubmitPin(string? pin)
	{
		if (string.IsNullOrWhiteSpace(pin))
			return false;

		pin = pin.Trim();

		TaskCompletionSource<string?>? tcs;
		lock (_lock)
			tcs = _pinCts;

		return tcs?.TrySetResult(pin) ?? false;
	}
}