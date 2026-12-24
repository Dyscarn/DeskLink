using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeskLink.Core;
using DeskLink.Core.Capture;
using DeskLink.Core.Input;
using DeskLink.Core.Net;
using DeskLink.Core.Message;
using DeskLink.Host.Capture;
using DeskLink.Host.Input;
using SkiaSharp;
using DeskLink.Core.Clipboard;
using DeskLink.Host.Clipboard;

namespace DeskLink.Host.Session;

internal static class ViewerSession
{
	private const int WRITE_TIMEOUT_MS = 5_000;
	private const int CLIPBOARD_CHANGE_TIMEOUT_MS = 1_000;
	private const int CLIPBOARD_READ_TIMEOUT_MS = 300;
	private const int CLIPBOARD_POLL_MS = 15;

	public static async Task RunAsync(
		TcpListener listener,
		X509Certificate2 certificate,
		string pin,
		HostStatus status,
		CancellationToken ct)
	{
		using TcpClient client = await listener.AcceptTcpClientAsync(ct);
		client.NoDelay = true;
		SocketTuning.EnableTcpKeepAlive(client);
		status.ViewerConnected(client.Client.RemoteEndPoint?.ToString() ?? "unknown");
		Log.Info("session", "Viewer connected!");
		await using NetworkStream networkStream = client.GetStream();
		await using SslStream stream = new(networkStream);

		try
		{
			await stream.AuthenticateAsServerAsync(
				new SslServerAuthenticationOptions
				{
					ServerCertificate = certificate,

					EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,

					CertificateRevocationCheckMode = X509RevocationMode.NoCheck
				},
				ct
			);

			Log.Info("session", "TLS established.\n");
		}
		catch (Exception ex) when (ex is AuthenticationException or IOException)
		{
			status.SetError($"TLS authentication failed: {ex.Message}");
			return;
		}

		// send a random challenge plus our cert hash, the viewer has to prove it knows the pin
		byte[] challenge = RandomNumberGenerator.GetBytes(32);
		byte[] certHash = SHA256.HashData(certificate.RawData);

		byte[] payload = new byte[64];
		certHash.CopyTo(payload, 0);
		challenge.CopyTo(payload, 32);

		await MessageWriter.WriteAsync(stream, MessageType.AuthChallenge, payload, ct);
		Log.Info("session", "Auth challenge sent.");

		byte[] expectedResponse = AuthenticationUtil.ComputePinProof(pin, challenge, certHash);
		bool authenticated = false;

		// only 5 tries, with a delay, so brute forcing the pin isn't free
		for (int attempt = 1; attempt <= 5; attempt++)
		{
			Message response = await MessageReader.ReadAsync(stream, ct);
			if (response.Header.Type != MessageType.AuthResponse)
			{
				status.SetError($"Unexpected message. Expected {MessageType.AuthResponse}.");
				return;
			}

			if (response.Payload.Length != expectedResponse.Length)
			{
				status.SetError("Invalid authentication response.");
				continue;
			}

			// constant time compare so we don't leak the answer through timing
			if (CryptographicOperations.FixedTimeEquals(response.Payload, expectedResponse))
			{
				authenticated = true;
				break;
			}

			Log.Info("session", $"Invalid PIN attempt {attempt}/5.");

			await MessageWriter.WriteAsync(
				stream,
				MessageType.AuthFailure,
				Encoding.UTF8.GetBytes("Invalid PIN."),
				ct
			);

			await Task.Delay(500, ct);
		}

		CryptographicOperations.ZeroMemory(expectedResponse);

		if (!authenticated)
		{
			status.SetError("Authentication failed.");
			return;
		}

		Log.Info("session", "Successful authentication.");

		await MessageWriter.WriteAsync(stream, MessageType.AuthSuccess, Encoding.UTF8.GetBytes("Authentication successful."), ct);

		using DxgiScreenCapture capture = new();
		Win32InputInjector injector = new();
		IFrameEncoder encoder = CreateEncoder(status.Codec, status);

		try
		{
			IReadOnlyList<MonitorInfo> monitors = capture.Monitors;
			if (monitors.Count == 0)
			{
				status.SetError("No monitors available to capture.");
				return;
			}

			int selectedMonitor = HostOptions.MonitorIndex;
			if (selectedMonitor < 0 || selectedMonitor >= monitors.Count)
			{
				Log.Warn("session", $"[warn] Monitor {selectedMonitor} not found, falling back to 0.");
				selectedMonitor = 0;
			}

			await MessageWriter.WriteAsync(
				stream,
				MessageType.ScreenInfo,
				MonitorInfoCodec.Serialize(monitors, selectedMonitor),
				ct
			);
			status.Authenticated(monitors.Count, selectedMonitor);

			using CancellationTokenSource sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
			using SemaphoreSlim writeLock = new(1, 1);
			CursorSuppressionState cursorState = new();

			Task controlTask = ReadControlAsync(
				stream,
				writeLock,
				monitors,
				injector,
				cursorState,
				status,
				index => Volatile.Write(ref selectedMonitor, index),
				sessionCts
			);

			try
			{
				await SendFramesAsync(
					stream,
					writeLock,
					capture,
					encoder,
					status,
					() => Volatile.Read(ref selectedMonitor),
					cursorState,
					sessionCts.Token
				);
			}
			catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
			finally
			{
				if (ct.IsCancellationRequested)
					await TrySendDisconnectAsync(stream, writeLock);

				sessionCts.Cancel();

				try
				{
					await controlTask;
				}
				catch (OperationCanceledException) { }
			}
		}
		finally
		{
			encoder.Dispose();
			injector.ReleaseAll();
		}
	}

	private static IFrameEncoder CreateEncoder(FrameCodec requested, HostStatus status)
	{
		if (requested == FrameCodec.H264)
		{
			try
			{
				H264FrameEncoder h264 = new(HostOptions.TargetFps, HostOptions.BitrateKbps);
				status.AddEvent("info", "Encoding frames with H.264 (Media Foundation).");
				return h264;
			}
			catch (Exception ex)
			{
				string warn = $"H.264 encoder unavailable, using JPEG: {ex.Message}";
				Log.Warn("session", warn);
				status.AddEvent("warn", warn);
			}
		}
	
		status.AddEvent("info", "Encoding frames with JPEG.");
		return new JpegFrameEncoder(HostOptions.Quality);
	}

	private static async Task ReadControlAsync(
		SslStream stream,
		SemaphoreSlim writeLock,
		IReadOnlyList<MonitorInfo> monitors,
		Win32InputInjector injector,
		CursorSuppressionState cursorState,
		HostStatus status,
		Action<int> selectMonitor,
		CancellationTokenSource sessionCts)
	{
		CancellationToken ct = sessionCts.Token;
		Task? clipboardCopyTask = null;

		try
		{
			while (!ct.IsCancellationRequested)
			{
				Message message = await MessageReader.ReadAsync(stream, ct);

				switch (message.Header.Type)
				{
					case MessageType.Disconnect:
						Log.Info("session", "Viewer ended the session.");
						sessionCts.Cancel();
						return;
					case MessageType.SelectMonitor:
						if (message.Payload.Length < 2)
						{
							Util.WriteLineVerbose("[warn] Malformed SelectMonitor payload.");
							break;
						}

						int index = BinaryPrimitives.ReadUInt16BigEndian(message.Payload);
						if (index < 0 || index >= monitors.Count)
						{
							Log.Info("warn", $"[warn] Viewer selected unknown monitor {index}.");
							break;
						}

						Log.Info("warn", $"Viewer selected monitor {index}.");
						selectMonitor(index);
						status.SelectMonitor(index);
						break;
					case MessageType.MouseMove:
						if (!InputCodec.TryReadMouseMove(
							message.Payload,
							out int monitorIndex,
							out int localX,
							out int localY))
							break;

						MonitorInfo? monitor = FindMonitor(monitors, monitorIndex);
						if (monitor is null)
							break;

						int x = Math.Clamp(localX, 0, monitor.Width - 1);
						int y = Math.Clamp(localY, 0, monitor.Height - 1);

						injector.MoveMouse(monitor.X + x, monitor.Y + y);
						cursorState.NotifyViewerMove();
						break;
					case MessageType.MouseButton:
						if (!InputCodec.TryReadMouseButton(message.Payload, out byte button, out bool down))
							break;

						injector.MouseButton((MouseButton)button, down);
						break;
					case MessageType.MouseWheel:
						if (!InputCodec.TryReadMouseWheel(message.Payload, out int delta, out bool horizontal))
							break;

						injector.MouseWheel(delta, horizontal);
						break;
					case MessageType.Keyboard:
						if (!InputCodec.TryReadKeyboard(message.Payload, out int virtualKey, out bool pressed))
							break;

						injector.Key(virtualKey, pressed);
						break;
					case MessageType.TextInput:
						if (message.Payload.Length == 0 || message.Payload.Length > 256)
							break;

						string text = Encoding.UTF8.GetString(message.Payload);
						injector.Text(text);
						break;
					case MessageType.ClipboardCopy:
						if (!ClipboardCodec.TryDeserializeCopyRequest(message.Payload, out uint requestId))
							break;

						if (clipboardCopyTask == null || clipboardCopyTask.IsCompleted)
							clipboardCopyTask = HandleClipboardCopyAsync(stream, writeLock, injector, sessionCts, requestId);
						break;
					case MessageType.ClipboardPaste:
						if (!ClipboardCodec.TryDecodeText(message.Payload, out string? clipboardText) || clipboardText is null)
						{
							Util.WriteLineVerbose("[warn] Invalid ClipboardPaste payload.");
							break;
						}

						if (Win32Clipboard.TrySetText(clipboardText))
							injector.Paste();
						else
							Util.WriteLineVerbose("[warn] Could not set Host clipboard for paste.");
						break;
					case MessageType.CursorMode:
						if (message.Payload.Length != 1)
							break;

						cursorState.SetSuppressWhileMoving(message.Payload[0] != 0);
						break;
					case MessageType.ReleaseInputs:
						Util.WriteLineVerbose("Viewer released all inputs.");
						injector.ReleaseAll();
						break;
					default:
						Util.WriteLineVerbose($"Ignoring unexpected control message {message.Header.Type}.");
						break;
				}
			}
		}
		catch (OperationCanceledException) { }
		catch (EndOfStreamException)
		{
			sessionCts.Cancel();
		}
		catch (IOException)
		{
			sessionCts.Cancel();
		}
		catch (InvalidDataException ex)
		{
			status.SetError($"Protocol error: {ex.Message}");
			sessionCts.Cancel();
		}
		finally
		{
			if (clipboardCopyTask != null)
			{
				try
				{
					await clipboardCopyTask;
				}
				catch (OperationCanceledException) { }
			}
			injector.ReleaseAll();
		}
	}

	private static MonitorInfo? FindMonitor(IReadOnlyList<MonitorInfo> monitors, int index)
	{
		for (int i = 0; i < monitors.Count; i++)
			if (monitors[i].Index == index)
				return monitors[i];

		return null;
	}

	private static async Task HandleClipboardCopyAsync(
		SslStream stream,
		SemaphoreSlim writeLock,
		Win32InputInjector injector,
		CancellationTokenSource sessionCts,
		uint requestId)
	{
		CancellationToken ct = sessionCts.Token;
		ClipboardStatus status;
		string? text = null;

		try
		{
			uint sequence = Win32Clipboard.GetSequenceNumber();
			injector.Copy();

			if (!await WaitForClipboardChangeAsync(sequence, ct))
			{
				status = ClipboardStatus.Unchanged;
			}
			else
			{
				var (Status, Text) = await WaitForClipboardTextAsync(ct);
				status = Status;
				text = Text;
			}
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch (Exception ex)
		{
			Util.WriteLineVerbose($"[warn] Clipboard copy failed: {ex.Message}");
			status = ClipboardStatus.Unavailable;
			text = null;
		}

		if (ct.IsCancellationRequested)
			return;

		byte[] payload = ClipboardCodec.SerializeText(requestId, status, text);
		using CancellationTokenSource writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
		bool lockTaken = false;
		bool writeStarted = false;

		try
		{
			writeCts.CancelAfter(WRITE_TIMEOUT_MS);
			await writeLock.WaitAsync(writeCts.Token);
			lockTaken = true;

			ct.ThrowIfCancellationRequested();
			writeStarted = true;
			await MessageWriter.WriteAsync(stream, MessageType.ClipboardText, payload, writeCts.Token);
			writeStarted = false;
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			return;
		}
		catch (OperationCanceledException)
		{
			if (writeStarted)
			{
				Util.WriteLineVerbose("[warn] Timed out sending clipboard text to Viewer; ending the session.");
				sessionCts.Cancel();
			}
			else
			{
				Util.WriteLineVerbose("[warn] Timed out waiting to send clipboard text to Viewer.");
			}
		}
		catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
		{
			Util.WriteLineVerbose($"[warn] Could not send clipboard text to Viewer: {ex.Message}");
			sessionCts.Cancel();
		}
		finally
		{
			if (lockTaken)
				writeLock.Release();
		}
	}

	private static async Task<bool> WaitForClipboardChangeAsync(uint previousSequence, CancellationToken ct)
	{
		long deadline = Environment.TickCount64 + CLIPBOARD_CHANGE_TIMEOUT_MS;

		while (Environment.TickCount64 < deadline)
		{
			if (Win32Clipboard.GetSequenceNumber() != previousSequence)
				return true;

			await Task.Delay(CLIPBOARD_POLL_MS, ct);
		}

		return Win32Clipboard.GetSequenceNumber() != previousSequence;
	}

	private static async Task<(ClipboardStatus Status, string? Text)> WaitForClipboardTextAsync(CancellationToken ct)
	{
		long deadline = Environment.TickCount64 + CLIPBOARD_READ_TIMEOUT_MS;

		ClipboardStatus status;
		while (true)
		{
			status = Win32Clipboard.TryReadText(out string? text);

			if (status is ClipboardStatus.Ok or ClipboardStatus.TooLarge)
				return (status, text);

			if (Environment.TickCount64 >= deadline)
				break;

			await Task.Delay(CLIPBOARD_POLL_MS, ct);
		}

		return (status, null);
	}

	private static async Task TrySendDisconnectAsync(SslStream stream, SemaphoreSlim writeLock)
	{
		using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(1));

		try
		{
			await writeLock.WaitAsync(timeoutCts.Token);

			try
			{
				await MessageWriter.WriteAsync(
					stream,
					MessageType.Disconnect,
					ReadOnlyMemory<byte>.Empty,
					timeoutCts.Token
				);
			}
			finally
			{
				writeLock.Release();
			}
		}
		catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
		{
			Log.Warn("session", $"[warn] Could not send Disconnect to Viewer: {ex.Message}");
		}
	}

	const int CURSOR_SUPPRESS_MS = 400;
	private static async Task SendFramesAsync(
		SslStream stream,
		SemaphoreSlim writeLock,
		DxgiScreenCapture capture,
		IFrameEncoder encoder,
		HostStatus status,
		Func<int> getMonitor,
		CursorSuppressionState cursorState,
		CancellationToken ct)
	{
		CapturedFrame? lastSent = null;
		bool? lastDrewCursor = null;
		int activeMonitor = -1;
		bool forceKeyframe = true;
		IFrameEncoder current = encoder;
		List<EncodedFrame> encodedFrames = [];
		FrameCodec requestedCodec = status.Codec;

		Stopwatch sw = Stopwatch.StartNew();
		long lastStats = Environment.TickCount64;

		int sent = 0, skipped = 0;
		long captureMs = 0, encodeMs = 0, writeMs = 0;

		double maxFps = HostOptions.TargetFps;
		double targetFps = maxFps;
		StreamTuner tuner = new(HostOptions.Quality, maxFps);

		long nextFrameAt = Stopwatch.GetTimestamp();
		long sentBytes = 0;

		try
		{
			while (!ct.IsCancellationRequested)
			{
				FrameCodec wantedCodec = status.Codec;
				if (wantedCodec != requestedCodec)
				{
					requestedCodec = wantedCodec;
				
					IFrameEncoder replacement = CreateEncoder(wantedCodec, status);
					current.Dispose();
					current = replacement;
				
					// Force a new keyframe and make sure a static screen still sends a frame
					// with the new codec immediately.
					forceKeyframe = true;
					lastSent = null;
				
					status.AddEvent("info", $"Encoding switched to {(current.Codec == FrameCodec.H264 ? "H.264" : "JPEG")}.");
				}

				int monitor = getMonitor();

				if (monitor != activeMonitor)
				{
					if (activeMonitor != -1)
					{
						Log.Info("session", $"Switching capture to monitor {monitor}.");
						capture.ResetMonitor(monitor);
					}

					activeMonitor = monitor;
					lastSent = null;
					lastDrewCursor = false;
					forceKeyframe = true;
				}

				long frameTicks = (long)(Stopwatch.Frequency / targetFps);
				long t0 = sw.ElapsedMilliseconds;
				int suppressRemaining = cursorState.GetSuppressionRemainingMs(CURSOR_SUPPRESS_MS);
				int captureTimeout = suppressRemaining > 0 ? Math.Min(1000, suppressRemaining + 1) : 1000;
				CapturedFrame? frame = capture.CaptureAsync(monitor, captureTimeout);
				long t1 = sw.ElapsedMilliseconds;

				bool drawCursor = cursorState.GetSuppressionRemainingMs(CURSOR_SUPPRESS_MS) == 0;
				bool cursorVisibilityChanged = lastDrewCursor != drawCursor;

				if (frame is null || (ReferenceEquals(frame, lastSent) && cursorVisibilityChanged))
					skipped++;
				else
				{
					CapturedFrame encodedFrame = drawCursor ? frame : frame with { Cursor = null };
					bool hostCursorVisible = drawCursor && frame.Cursor is { Visible: true };

					encodedFrames.Clear();
					try
					{
						current.Encode(encodedFrame, forceKeyframe, encodedFrames);
					}
					catch (Exception ex) when (current is H264FrameEncoder && !ct.IsCancellationRequested)
					{
						string warn = $"H.264 encoding failed, falling back to JPEG: {ex.Message}";
						Log.Warn("session", warn);
						status.AddEvent("warn", warn);
						current.Dispose();
						current = new JpegFrameEncoder(HostOptions.Quality);
						encodedFrames.Clear();
						current.Encode(encodedFrame, true, encodedFrames);
					}

					forceKeyframe = false;
					long t2 = sw.ElapsedMilliseconds;

					try
					{
						using CancellationTokenSource writeCts =
							CancellationTokenSource.CreateLinkedTokenSource(ct);
						writeCts.CancelAfter(WRITE_TIMEOUT_MS);

						await writeLock.WaitAsync(writeCts.Token);

						try
						{
							foreach (EncodedFrame encoded in encodedFrames)
							{
								await MessageWriter.WriteFrameAsync(
									stream,
									frame,
									encoded.Data,
									encoded.Codec,
									encoded.Keyframe,
									hostCursorVisible,
									writeCts.Token);

								sent++;
								sentBytes += encoded.Data.Length;
							}
						}
						finally
						{
							writeLock.Release();
						}
					}
					catch (OperationCanceledException) when (!ct.IsCancellationRequested)
					{
						status.AddEvent("warn", "Frame writes stalled; ending the session.");
						Log.Info("session", $"Viewer stopped reading frames; no write completed in {WRITE_TIMEOUT_MS / 1000}s. Ending the session.");
						throw;
					}

					long t3 = sw.ElapsedMilliseconds;

					captureMs += t1 - t0;
					encodeMs += t2 - t1;
					writeMs += t3 - t2;
					lastSent = frame;
					lastDrewCursor = drawCursor;
				}

				nextFrameAt += frameTicks;
				long nowTicks = Stopwatch.GetTimestamp();
				long behind = nowTicks - nextFrameAt;

				if (behind > frameTicks * 2)
					nextFrameAt = nowTicks;
				else if (nextFrameAt > nowTicks)
					await Task.Delay(TimeSpan.FromMilliseconds((nextFrameAt - nowTicks) * 1000.0 / Stopwatch.Frequency), ct);

				long now = Environment.TickCount64;
				if (now - lastStats >= 1000)
				{
					double elapsedSec = (now - lastStats) / 1000.0;
					double avgWorkMs = sent > 0 ? (double)(encodeMs + writeMs) / sent : 0;

					tuner.Update(new StreamSample(
						avgWorkMs,
						sentBytes / elapsedSec,
						10,
						(int)maxFps,
						30,
						HostOptions.Quality,
						HostOptions.BitrateKbps
					));

					double actualFps = sent / elapsedSec;

					status.UpdateStream(new HostStreamStats(
						current.Codec == FrameCodec.H264 ? "h264" : "jpeg",
						tuner.Quality,
						actualFps,
						sentBytes / elapsedSec,
						sent,
						skipped,
						avgWorkMs));

					targetFps = tuner.TargetFps;
					if (current is JpegFrameEncoder jpegEncoder && jpegEncoder.Quality != tuner.Quality)
						jpegEncoder.Quality = tuner.Quality;

					Util.WriteLineVerbose($"sent {sent} skipped {skipped} | monitor {activeMonitor} | codec {current.Codec} | q {tuner.Quality} | target {targetFps:0} fps | {sentBytes / elapsedSec / 1024:0} KB/s | capture {captureMs} ms, encode {encodeMs} ms, write {writeMs} ms");

					sent = skipped = 0;
					sentBytes = 0;
					captureMs = encodeMs = writeMs = 0;
					lastStats = now;
				}
			}
		}
		finally
		{
			if (!ReferenceEquals(current, encoder))
				current.Dispose();
		}
	}

	private sealed class CursorSuppressionState
	{
		private int _suppressWhileMoving;
		private long _lastViewerMove;

		public void SetSuppressWhileMoving(bool suppress) => Volatile.Write(ref _suppressWhileMoving, suppress ? 1 : 0);

		public void NotifyViewerMove() => Volatile.Write(ref _lastViewerMove, Environment.TickCount64);

		public int GetSuppressionRemainingMs(int windowMs)
		{
			if (Volatile.Read(ref _suppressWhileMoving) == 0)
				return 0;

			long last = Volatile.Read(ref _lastViewerMove);
			if (last == 0)
				return 0;

			long elapsed = Environment.TickCount64 - last;
			return elapsed >= windowMs ? 0 : (int)(windowMs - elapsed);
		}
	}
}
