using System.Buffers.Binary;
using System.Net.Sockets;
using DeskLink.Core;

namespace DeskLink.Viewer;

internal static class ViewerSessionRunner
{
	private const int MAX_BACKOFF_MS = 10_000;

	public static async Task RunAsync(string host, ViewerState state, CancellationToken ct)
	{
		string? pin = null;
		string? pinnedFingerprint = AuthenticationUtil.LoadPinnedFingerprint(host);
		int attempt = 0;

		state.SetConnecting();

		while(!ct.IsCancellationRequested)
		{
			HostConnection? connection = null;
			FrameHub? hub = null;

			bool gracefulShutdown = false;
			bool terminal = false;
			bool authFailed = false;
			int retryDelayMs = -1;

			try
			{
				connection = await HostConnection.ConnectAsync(host, pin, pinnedFingerprint, ct);
				pin = connection.Pin;
				pinnedFingerprint = connection.PinnedFingerprint ?? pinnedFingerprint;

				int selected = state.ChooseMonitor(connection.Monitors, connection.HostSelectedMonitor);

				if(selected != connection.HostSelectedMonitor)
				{
					byte[] payload = new byte[2];
					BinaryPrimitives.WriteUInt16BigEndian(payload, (ushort)selected);

					bool sent = await connection.TrySendAsync(MessageType.SelectMonitor, payload, ct);
					if(!sent)
						selected = connection.HostSelectedMonitor;
				}

				hub = new FrameHub();
				state.SetStreaming(connection.Monitors, selected, hub, connection);
				attempt = 0;

				Console.WriteLine($"Streaming from {host} (monitor {selected}).");

				string? endReason = await FrameReceiver.ReceiveAsync(
					connection.Stream,
					hub,
					connection.SessionToken
				);

				throw new IOException(endReason ?? "Session ended.");
			}
			catch(OperationCanceledException) when (ct.IsCancellationRequested)
			{
				state.SetEnded("Viewer shut down.");
				gracefulShutdown = true;
			}
			catch(AuthFailedException)
			{
				state.SetReconnecting("Authentication failed.", attempt + 1);
				authFailed = true;
			}
			catch(ViewerFatalException ex)
			{
				state.SetEnded(ex.Message);
				terminal = true;
			}
			catch(Exception ex) when (IsRetryable(ex))
			{
				attempt++;
				string reason = Describe(ex);

				state.SetReconnecting(reason, attempt);
				retryDelayMs = Math.Min(MAX_BACKOFF_MS, 1_000 * (1 << Math.Min(attempt - 1, 4)));

				Log.Warn("viewer", $"[reconnect] {reason} Retrying in {retryDelayMs / 1000.0:0.#}s (attempt {attempt})...");
			}
			catch(Exception ex)
			{
				Console.WriteLine($"[error] Unexpected failure: {ex}");
				state.SetEnded($"Unexpected failure: {ex.Message}");
				terminal = true;
			}
			finally
			{
				if(connection != null)
				{
					if(gracefulShutdown)
						await connection.TrySendDisconnectAsync();
					else
						await connection.TrySendReleaseInputsAsync();

					await connection.DisposeAsync();
				}

				hub?.Writer.TryComplete();
			}

			if(gracefulShutdown || terminal)
				break;

			if(authFailed)
			{
				if(!PromptForNewPin(ref pin))
				{
					state.SetEnded("Authentication failed.");
					break;
				}

				// retry immediately with the new pin
				state.SetConnecting();
				continue;
			}

			if(retryDelayMs < 0)
				break;

			try
			{
				await Task.Delay(retryDelayMs, ct);
			}
			catch(OperationCanceledException)
			{
				state.SetEnded("Viewer shut down.");
				break;
			}
		}
	}

	private static bool PromptForNewPin(ref string? pin)
	{
		Console.WriteLine();
		Console.WriteLine("Authentication failed. The Host may have restarted with a new PIN.");
		Console.WriteLine("Enter the new PIN (empty to stop): ");

		string? answer = Console.ReadLine();

		if(string.IsNullOrWhiteSpace(answer))
			return false;

		pin = answer.Trim();
		return true;
	}

	private static bool IsRetryable(Exception ex)
		=> ex is IOException or SocketException or EndOfStreamException or TimeoutException or ObjectDisposedException;

	private static string Describe(Exception ex)
	{
		if(ex is EndOfStreamException)
			return "Host closed the connection.";

		if(ex is IOException)
			return $"Connection lost: {ex.Message}";

		return ex.Message;
	}
}
