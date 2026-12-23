using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeskLink.Core;
using DeskLink.Core.Capture;
using DeskLink.Core.Clipboard;
using DeskLink.Core.Message;
using DeskLink.Core.Net;

namespace DeskLink.Viewer;

sealed class AuthFailedException(string message) : Exception(message) { }

sealed class ViewerFatalException(string message) : Exception(message) { }

sealed class HostConnection : IAsyncDisposable
{
	private const int CONNECT_TIMEOUT_MS = 5_000;
	private const int TLS_TIMEOUT_MS = 10_000;
	private const int HANDSHAKE_TIMEOUT_MS = 10_000;
	private const int SEND_TIMEOUT_MS = 2_000;
	private const int CLIPBOARD_TIMEOUT_MS = 4_000;

	private readonly TcpClient _client;
	private readonly SemaphoreSlim _writeLock = new(1, 1);
	private readonly Lock _lifecycleLock = new();
	private readonly Lock _clipboardLock = new();
	private readonly CancellationTokenSource _sessionCts;
	private PendingClipboardRequest? _pendingClipboard;
	private uint _nextClipboardRequestId;
	private int _activeOperations;
	private TaskCompletionSource? _drained;
	private int _disposed;

	private HostConnection(
		TcpClient client,
		SslStream stream,
		IReadOnlyList<MonitorInfo> monitors,
		int hostSelectedMonitor,
		string pin,
		string? pinnedFingerprint,
		CancellationToken viewerToken)
	{
		_client = client;
		Stream = stream;
		Monitors = monitors;
		HostSelectedMonitor = hostSelectedMonitor;
		Pin = pin;
		PinnedFingerprint = pinnedFingerprint;
		_sessionCts = CancellationTokenSource.CreateLinkedTokenSource(viewerToken);
	}

	public SslStream Stream { get; }
	public IReadOnlyList<MonitorInfo> Monitors { get; }
	public int HostSelectedMonitor { get; }
	public string Pin { get; }
	public string? PinnedFingerprint { get; }
	public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

	public CancellationToken SessionToken
	{
		get
		{
			try
			{
				return _sessionCts.Token;
			}
			catch (ObjectDisposedException)
			{
				return new CancellationToken(canceled: true);
			}
		}
	}

	public static async Task<HostConnection> ConnectAsync(
		string host,
		string? pin,
		string? pinnedFingerprint,
		ViewerPrompter prompter,
		CancellationToken ct)
	{
		TcpClient client = new() { NoDelay = true };
		SslStream? stream = null;

		try
		{
			using (CancellationTokenSource connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
			{
				connectCts.CancelAfter(CONNECT_TIMEOUT_MS);

				try
				{
					await client.ConnectAsync(host, ProtocolConstants.NET_PORT, connectCts.Token);
				}
				catch (OperationCanceledException) when (!ct.IsCancellationRequested)
				{
					throw new IOException("Timed out connecting to the host.");
				}
			}

			SocketTuning.EnableTcpKeepAlive(client);

			bool firstConnection = pinnedFingerprint == null;
			string? pendingFingerprint = null;
			bool certificateRejected = false;

			stream = new SslStream(
				client.GetStream(),
				leaveInnerStreamOpen: false,
				userCertificateValidationCallback: (_, certificate, _, _) =>
				{
					if (certificate is not X509Certificate2 certificate2)
					{
						certificateRejected = true;
						return false;
					}

					DateTime now = DateTime.UtcNow;
					if (now < certificate2.NotBefore.ToUniversalTime() || now > certificate2.NotAfter.ToUniversalTime())
					{
						certificateRejected = true;
						return false;
					}

					string actualFingerprint = AuthenticationUtil.GetCertificateFingerprint(certificate2);
					pendingFingerprint = actualFingerprint;

					if (firstConnection)
						return true;

					bool matches = string.Equals(actualFingerprint, pinnedFingerprint, StringComparison.OrdinalIgnoreCase);
					certificateRejected = !matches;
					return matches;
				});

			try
			{
				using CancellationTokenSource tlsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
				tlsCts.CancelAfter(TLS_TIMEOUT_MS);

				await stream.AuthenticateAsClientAsync(
					new SslClientAuthenticationOptions
					{
						TargetHost = host,
						EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
						CertificateRevocationCheckMode = X509RevocationMode.NoCheck
					},
					tlsCts.Token
				);
			}
			catch (AuthenticationException) when (certificateRejected)
			{
				throw new ViewerFatalException("The host's certificate does not match the pinned fingerprint.");
			}
			catch (AuthenticationException ex)
			{
				throw new IOException($"TLS handshake failed: {ex.Message}", ex);
			}
			catch (OperationCanceledException) when (!ct.IsCancellationRequested)
			{
				throw new IOException("Timed out during the TLS handshake.");
			}

			Log.Verbose("auth", "TLS established.");

			if (firstConnection)
			{
				if (pendingFingerprint == null)
					throw new ViewerFatalException("The host did not present a certificate.");

				bool accepted = await prompter.ConfirmFingerprintAsync(
					host,
					AuthenticationUtil.FormatFingerprint(pendingFingerprint),
					ct
				);

				if (!accepted)
					throw new ViewerFatalException("The host's fingerprint was rejected.");
			}

			Message challengeMessage = await ReadHandshakeAsync(stream, ct);

			if (challengeMessage.Header.Type != MessageType.AuthChallenge)
				throw new InvalidDataException($"Expected an authentication challenge, got {challengeMessage.Header.Type}.");

			if (challengeMessage.Payload.Length != 64)
				throw new InvalidDataException("Invalid authentication challenge.");

			// first 32 bytes are the cert hash, the rest is the challenge
			byte[] serverCertHash = challengeMessage.Payload[..32];
			byte[] challenge = challengeMessage.Payload[32..];

			if (firstConnection)
			{
				Util.WriteLines([
					"Make sure to verify that this challenge was also sent",
					"by the actual Host you want to connect to instead of a third-party.",
					$"Auth challenge sender fingerprint: {AuthenticationUtil.GetDisplayableFingerprint(serverCertHash)}",
					""
				]);
			}

			string usedPin;

			if (pin != null)
				usedPin = pin;
			else
			{
				string? enteredPin = await prompter.RequestPinAsync(host, null, ct);

				if (string.IsNullOrWhiteSpace(enteredPin))
					throw new ViewerFatalException("No PIN was entered.");

				usedPin = enteredPin.Trim();
			}

			// never send the pin itself, only the proof derived from it
			byte[] proof = AuthenticationUtil.ComputePinProof(usedPin, challenge, serverCertHash);

			try
			{
				await MessageWriter.WriteAsync(stream, MessageType.AuthResponse, proof, ct);
			}
			finally
			{
				CryptographicOperations.ZeroMemory(proof);
			}

			Message result = await ReadHandshakeAsync(stream, ct);

			if (result.Header.Type == MessageType.AuthFailure)
				throw new AuthFailedException("Authentication failed.");

			if (result.Header.Type != MessageType.AuthSuccess)
				throw new InvalidDataException($"Unexpected authentication response: {result.Header.Type}.");

			string? resolvedFingerprint = pinnedFingerprint;

			if (firstConnection)
			{
				resolvedFingerprint = pendingFingerprint ??
					throw new ViewerFatalException("The host did not present a certificate.");

				AuthenticationUtil.SavePinnedFingerprint(host, resolvedFingerprint);
			}

			Message screenInfo = await ReadHandshakeAsync(stream, ct);

			if (screenInfo.Header.Type != MessageType.ScreenInfo)
				throw new InvalidDataException($"Expected ScreenInfo, got {screenInfo.Header.Type}.");

			MonitorList monitorList = MonitorInfoCodec.Deserialize(screenInfo.Payload);
			IReadOnlyList<MonitorInfo> monitors = monitorList.Monitors;

			if (monitors.Count == 0)
				throw new IOException("Host reported no monitors.");

			Console.WriteLine($"Host has {monitors.Count} monitor(s):");
			foreach (MonitorInfo monitor in monitors)
				Console.WriteLine($"  [{monitor.Index}] {monitor.DeviceName} {monitor.Width}x{monitor.Height} at {monitor.X},{monitor.Y}{(monitor.IsPrimary ? " (primary)" : "")}");

			return new HostConnection(
				client,
				stream,
				monitors,
				monitorList.SelectedMonitor,
				usedPin,
				resolvedFingerprint,
				ct
			);
		}
		catch
		{
			if (stream != null)
				await stream.DisposeAsync();

			client.Dispose();
			throw;
		}
	}

	public Task<bool> TrySendAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct)
		=> RunSendOperationAsync(type, payload, true, ct);

	// teardown sends must work even after Ctrl+C cancelled the session token
	public Task<bool> TrySendDisconnectAsync()
		=> RunSendOperationAsync(MessageType.Disconnect, ReadOnlyMemory<byte>.Empty, false, CancellationToken.None);

	public Task<bool> TrySendReleaseInputsAsync()
		=> RunSendOperationAsync(MessageType.ReleaseInputs, ReadOnlyMemory<byte>.Empty, false, CancellationToken.None);

	private async Task<bool> RunSendOperationAsync(
		MessageType type,
		ReadOnlyMemory<byte> payload,
		bool linkSessionToken,
		CancellationToken ct)
	{
		if (!TryBeginOperation())
			return false;

		try
		{
			return await SendCoreAsync(type, payload, linkSessionToken, ct);
		}
		finally
		{
			EndOperation();
		}
	}

	public async Task<ClipboardTextResult> RequestClipboardCopyAsync(CancellationToken ct)
	{
		if (!TryBeginOperation())
			return new ClipboardTextResult(ClipboardStatus.Unavailable, null);

		try
		{
			return await RequestClipboardCopyCoreAsync(ct);
		}
		finally
		{
			EndOperation();
		}
	}

	private async Task<ClipboardTextResult> RequestClipboardCopyCoreAsync(CancellationToken ct)
	{
		PendingClipboardRequest pending;

		lock (_clipboardLock)
		{
			uint requestId = unchecked(++_nextClipboardRequestId);
			if (requestId == 0)
				requestId = unchecked(++_nextClipboardRequestId);

			pending = new PendingClipboardRequest(
				requestId,
				new TaskCompletionSource<ClipboardTextResult>(TaskCreationOptions.RunContinuationsAsynchronously));

			_pendingClipboard?.Completion.TrySetResult(
				new ClipboardTextResult(ClipboardStatus.Unavailable, null));
			_pendingClipboard = pending;
		}

		try
		{
			using CancellationTokenSource timeoutCts =
				CancellationTokenSource.CreateLinkedTokenSource(ct, SessionToken);
			timeoutCts.CancelAfter(CLIPBOARD_TIMEOUT_MS);

			bool sent = await SendCoreAsync(
				MessageType.ClipboardCopy,
				ClipboardCodec.SerializeCopyRequest(pending.Id),
				true,
				timeoutCts.Token
			);

			if (!sent)
				return new ClipboardTextResult(ClipboardStatus.Unavailable, null);

			return await pending.Completion.Task.WaitAsync(timeoutCts.Token);
		}
		catch (OperationCanceledException)
		{
			return new ClipboardTextResult(ClipboardStatus.Unavailable, null);
		}
		finally
		{
			lock (_clipboardLock)
			{
				if (ReferenceEquals(_pendingClipboard, pending))
					_pendingClipboard = null;
			}
		}
	}

	public Task<bool> TrySendClipboardPasteAsync(string text, CancellationToken ct)
	{
		if (!ClipboardCodec.TryEncodeText(text, out byte[] payload))
			return Task.FromResult(false);

		return TrySendAsync(MessageType.ClipboardPaste, payload, ct);
	}

	public void CompleteClipboardRequest(uint requestId, ClipboardTextResult result)
	{
		PendingClipboardRequest? pending;

		lock (_clipboardLock)
		{
			if (_pendingClipboard?.Id != requestId)
				return;

			pending = _pendingClipboard;
			_pendingClipboard = null;
		}

		pending.Completion.TrySetResult(result);
	}

	private void CompletePendingClipboardRequest(ClipboardTextResult result)
	{
		PendingClipboardRequest? pending;

		lock (_clipboardLock)
		{
			pending = _pendingClipboard;
			_pendingClipboard = null;
		}

		pending?.Completion.TrySetResult(result);
	}

	private async Task<bool> SendCoreAsync(
		MessageType type,
		ReadOnlyMemory<byte> payload,
		bool linkSessionToken,
		CancellationToken ct)
	{
		if (IsDisposed)
			return false;

		CancellationToken sessionToken = linkSessionToken ? SessionToken : CancellationToken.None;
		CancellationTokenSource? timeoutCts = null;
		bool lockTaken = false;
		bool writeStarted = false;

		try
		{
			timeoutCts = linkSessionToken
				? CancellationTokenSource.CreateLinkedTokenSource(ct, sessionToken)
				: new CancellationTokenSource();

			timeoutCts.CancelAfter(SEND_TIMEOUT_MS);
			await _writeLock.WaitAsync(timeoutCts.Token);
			lockTaken = true;

			timeoutCts.Token.ThrowIfCancellationRequested();
			writeStarted = true;
			await MessageWriter.WriteAsync(Stream, type, payload, timeoutCts.Token);
			writeStarted = false;
			return true;
		}
		catch (OperationCanceledException) when (
			ct.IsCancellationRequested ||
			(linkSessionToken && sessionToken.IsCancellationRequested))
		{
			return false;
		}
		catch (OperationCanceledException ex)
		{
			if (linkSessionToken && writeStarted)
			{
				Util.WriteLineVerbose($"[warn] Timed out sending {type} to Host; ending the connection.");
				_sessionCts.Cancel();
			}
			else
			{
				Util.WriteLineVerbose($"[warn] Could not send {type} to Host: {ex.Message}");
			}

			return false;
		}
		catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
		{
			Util.WriteLineVerbose($"[warn] Could not send {type} to Host: {ex.Message}");
			return false;
		}
		finally
		{
			if (lockTaken)
				_writeLock.Release();

			timeoutCts?.Dispose();
		}
	}

	private bool TryBeginOperation()
	{
		lock (_lifecycleLock)
		{
			if (Volatile.Read(ref _disposed) != 0)
				return false;

			_activeOperations++;
			return true;
		}
	}

	private void EndOperation()
	{
		TaskCompletionSource? drained = null;

		lock (_lifecycleLock)
		{
			_activeOperations--;

			if (_activeOperations == 0 && Volatile.Read(ref _disposed) != 0)
			{
				drained = _drained;
				_drained = null;
			}
		}

		drained?.TrySetResult();
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
			return;

		_sessionCts.Cancel();
		CompletePendingClipboardRequest(new ClipboardTextResult(ClipboardStatus.Unavailable, null));

		Task? drainTask = null;

		lock (_lifecycleLock)
		{
			if (_activeOperations > 0)
			{
				_drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				drainTask = _drained.Task;
			}
		}

		if (drainTask != null)
			await drainTask;

		try
		{
			await Stream.DisposeAsync();
		}
		catch (Exception ex)
		{
			Util.WriteLineVerbose($"[warn] Error closing the host connection: {ex.Message}");
		}

		_client.Dispose();
		_sessionCts.Dispose();
		_writeLock.Dispose();
	}

	private sealed record PendingClipboardRequest(
		uint Id,
		TaskCompletionSource<ClipboardTextResult> Completion);

	private static async Task<Message> ReadHandshakeAsync(SslStream stream, CancellationToken ct)
	{
		using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeoutCts.CancelAfter(HANDSHAKE_TIMEOUT_MS);

		try
		{
			return await MessageReader.ReadAsync(stream, timeoutCts.Token);
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested)
		{
			throw new IOException("Timed out waiting for the host.");
		}
	}
}
