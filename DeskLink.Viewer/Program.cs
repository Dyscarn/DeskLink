using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DeskLink.Core;
using DeskLink.Core.Capture;
using DeskLink.Core.Input;
using DeskLink.Viewer;

string? Host = null;
while (Host == null)
{
	Console.WriteLine("Insert the host's IP: ");
	string? answer = Console.ReadLine();
	if (answer == null)
	{
		Console.WriteLine("Empty answer.");
		continue;
	}
	Host = answer;
}

Util.WriteLines([
	"DeskLink Viewer",
	"===============",
	"",
	$"Connecting to {Host}:{ProtocolConstants.NET_PORT}..."
]);

TcpClient client = new TcpClient
{
	NoDelay = true,
};

await client.ConnectAsync(Host, ProtocolConstants.NET_PORT);

Console.WriteLine("Connected!");

string? pinnedFingerprint = AuthenticationUtil.LoadPinnedFingerprint(Host);
// first connection means trust on first use: accept the cert, then make the user eyeball the fingerprint
bool isFirstConnection = pinnedFingerprint == null;
string? pendingFingerprint = null;

if (isFirstConnection)
{
	Console.WriteLine("First connection -- auto-accepting certificate (TOFU)...");
}
else Console.WriteLine("Using previously pinned / cached certificate.");

await using NetworkStream networkStream = client.GetStream();
await using SslStream stream = new(
	networkStream,
	leaveInnerStreamOpen: false,
	userCertificateValidationCallback:
		(_, certificate, _, sslPolicyErrors) =>
		{
			if (certificate is not X509Certificate2 certificate2)
				return false;

			if (DateTime.UtcNow < certificate2.NotBefore.ToUniversalTime() ||
				DateTime.UtcNow > certificate2.NotAfter.ToUniversalTime())
				return false;

			string actualFingerprint = AuthenticationUtil.GetCertificateFingerprint(certificate2);
			pendingFingerprint = actualFingerprint;

			if (isFirstConnection)
			{
				// trust on first use, we remember the fingerprint after the user confirms it
				return true;
			}

			return string.Equals(actualFingerprint, pinnedFingerprint, StringComparison.OrdinalIgnoreCase);
		}
);

try
{
	await stream.AuthenticateAsClientAsync(
		new SslClientAuthenticationOptions
		{
			TargetHost = Host,
			EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
			CertificateRevocationCheckMode = X509RevocationMode.NoCheck
		}
	);

	Console.WriteLine("TLS established.");
}
catch (AuthenticationException)
{
	Util.WriteLines([
		"",
		"TLS authentication failed.",
		"If this is intentional, remove the stored pin and pair the host again."
	]);
	return;
}

if(isFirstConnection)
{
	Util.WriteLines([
		"Due to security reasons, as this is the first connection to this host,",
		"you must confirm that the fingerprint sent to you is the same as displayed",
		"in the host to check if an attacker is intercepting this signal.",
		"",
		"If you don't know what to do here, ask IT or read the usage manual.",
		"",
		$"Fingerprint: {pendingFingerprint}"
	]);
	bool confirmed = false;
	do
	{
		Console.WriteLine("Does this match the fingerprint on the host? (y/n): ");
		string? confirmation = Console.ReadLine();
		if (confirmation == null || (confirmation.ToLower() != "y" && confirmation.ToLower() != "n"))
		{
			Console.WriteLine("Invalid answer.");
			continue;
		}
		if (confirmation.ToLower() == "n")
		{
			Console.WriteLine("Invalid fingerprint, stopping program.");

			return;
		}
		confirmed = true;
	}
	while (!confirmed);
}

Message challengeMsg = await MessageReader.ReadAsync(stream);
if (challengeMsg.Header.Type != MessageType.AuthChallenge)
{
	Console.Write("Authentication challenge expected.");
	return;
}
if (challengeMsg.Payload.Length != 64)
{
	Console.WriteLine("Invalid authentication length.");
	return;
}

// first 32 bytes are the cert hash, the rest is the challenge
byte[] serverCertHash = challengeMsg.Payload[..32];
byte[] challenge = challengeMsg.Payload[32..];

Util.WriteLines([
	"Make sure to verify that this challenge was also sent",
	"by the actual Host you want to connect to instead of a third-party.",
	$"Auth challenge sender fingerprint: {AuthenticationUtil.GetDisplayableFingerprint(serverCertHash)}",
	"",
	"Input the host's PIN: ",
]);

string? pin = Console.ReadLine();
if (string.IsNullOrWhiteSpace(pin))
{
	Console.WriteLine("No PIN has been entered.");
	return;
}

// never send the pin itself, only the proof derived from it
byte[] proof = AuthenticationUtil.ComputePinProof(pin, challenge, serverCertHash);

await MessageWriter.WriteAsync(stream, MessageType.AuthResponse, proof);
CryptographicOperations.ZeroMemory(proof);

Message result = await MessageReader.ReadAsync(stream);

switch (result.Header.Type)
{
	case MessageType.AuthSuccess:
		Console.WriteLine("Auth successful.");

		if (isFirstConnection)
		{
			pinnedFingerprint = pendingFingerprint!;
			AuthenticationUtil.SavePinnedFingerprint(Host, pinnedFingerprint);
		}

		break;

	case MessageType.AuthFailure:
		Console.WriteLine("Failed auth.");
		return;

	default:
		Console.WriteLine($"Unexpected response: {result.Header.Type}");
		return;
}

Message screenInfo = await MessageReader.ReadAsync(stream);

if(screenInfo.Header.Type != MessageType.ScreenInfo)
{
	Console.WriteLine($"Expected ScreenInfo, got {screenInfo.Header.Type}.");
	return;
}

MonitorList monitorList = MonitorInfoCodec.Deserialize(screenInfo.Payload);
IReadOnlyList<MonitorInfo> monitors = monitorList.Monitors;

if(monitors.Count == 0)
{
	Console.WriteLine("Host reported no monitors.");
	return;
}

int initialSelected = monitors.Any(m => m.Index == monitorList.SelectedMonitor) ? monitorList.SelectedMonitor : monitors[0].Index;

Console.WriteLine($"Host has {monitors.Count} monitor(s):");
foreach(MonitorInfo monitor in monitors)
	Console.WriteLine($"  [{monitor.Index}] {monitor.DeviceName} {monitor.Width}x{monitor.Height} at {monitor.X},{monitor.Y}{(monitor.IsPrimary ? " (primary)" : "")}");

Console.WriteLine($"Selected monitor: {initialSelected}");

ViewerState state = new(monitors, initialSelected);

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5080");

WebApplication app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

FrameHub hub = new();
SemaphoreSlim writeLock = new(1, 1);
JsonSerializerOptions jsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

using CancellationTokenSource cts = new();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

app.Map("/ws", async context =>
{
	if (!context.WebSockets.IsWebSocketRequest)
	{
		context.Response.StatusCode = StatusCodes.Status400BadRequest;
		return;
	}

	using WebSocket ws = await context.WebSockets.AcceptWebSocketAsync();
	using CancellationTokenSource wsCts =
		CancellationTokenSource.CreateLinkedTokenSource(cts.Token, context.RequestAborted);

	try
	{
		if (state.Ended)
		{
			await TrySendSessionEndedAsync(ws, state.EndReason ?? "Session ended.");
			return;
		}
		
		byte[] monitorListJson = JsonSerializer.SerializeToUtf8Bytes(
			new
			{
				type = "monitors",
				monitors = state.Monitors,
				selected = state.SelectedMonitor,
			},
			jsonOptions
		);

		await ws.SendAsync(monitorListJson, WebSocketMessageType.Text, true, wsCts.Token);

		Task sendTask = SendFramesAsync(ws, hub, wsCts.Token);
		Task receiveTask = ReceiveControlAsync(ws, state, stream, writeLock, wsCts.Token, cts.Token);

		await Task.WhenAny(sendTask, receiveTask);
		wsCts.Cancel();

		try
		{
			await Task.WhenAll(sendTask, receiveTask);
		}
		catch (OperationCanceledException) { }
		catch (WebSocketException) { }
		catch (IOException) { }
		catch (ObjectDisposedException) { }
		
		string? endedReason = state.Ended ? state.EndReason ?? "Session ended." : cts.IsCancellationRequested ? "Viewer shut down." : null;
		if(endedReason != null && ws.State == WebSocketState.Open)
			await TrySendSessionEndedAsync(ws, endedReason);
	}
	catch (OperationCanceledException) { }
	catch (WebSocketException) { }
	catch (IOException) { }
	catch (ObjectDisposedException) { }
	finally
	{
		if(!state.Ended && !cts.IsCancellationRequested)
			await TrySendReleaseInputsAsync(stream, writeLock);
		
		await TryCloseWebSocketAsync(ws);
	}
});

bool appStarted = false;
try
{
	await app.StartAsync();
	appStarted = true;
	Process.Start(new ProcessStartInfo("http://127.0.0.1:5080") { UseShellExecute = true });
	
	string endReason = "Session ended.";
	try
	{
		endReason = await FrameReceiver.ReceiveAsync(stream, hub, cts.Token) ?? "Session ended.";
	}
	catch (OperationCanceledException) when (cts.IsCancellationRequested)
	{
		endReason = "Viewer shut down.";
	}
	catch (EndOfStreamException)
	{
		endReason = "Host closed the connection.";
		Console.WriteLine(endReason);
	}
	catch(IOException ex)
	{
		endReason = $"Connection lost: {ex.Message}";
		Console.WriteLine(endReason);
	}
	catch(InvalidDataException ex)
	{
		endReason = $"Protocol error: {ex.Message}";
		Console.WriteLine(endReason);
	}
	finally
	{
		if(cts.IsCancellationRequested)
			await TrySendDisconnectAsync(stream, writeLock);
		
		state.End(endReason);
		hub.Writer.TryComplete();
	}

	if (!cts.IsCancellationRequested)
	{
		Console.WriteLine("Session ended. Viewer UI is still available; press Ctrl+C to exit.");
		try
		{
			await Task.Delay(Timeout.Infinite, cts.Token);
		}
		catch(OperationCanceledException) {  }
	}
}
finally
{
	if (appStarted)
	{
		try
		{
			using CancellationTokenSource stopCts = new(TimeSpan.FromSeconds(5));
			await app.StopAsync(stopCts.Token);
		}
		catch(Exception ex)
		{
			Console.WriteLine($"[warn] Viewer UI shutdown: {ex.Message}");
		}
	}
	
	await app.DisposeAsync();
}

static async Task SendFramesAsync(WebSocket ws, FrameHub hub, CancellationToken ct)
{
	await foreach (byte[] jpeg in hub.Reader.ReadAllAsync(ct))
		await ws.SendAsync(jpeg, WebSocketMessageType.Binary, true, ct);
}

static async Task ReceiveControlAsync(
	WebSocket ws,
	ViewerState state,
	SslStream stream,
	SemaphoreSlim writeLock,
	CancellationToken ct,
	CancellationToken hostCt)
{
	byte[] buffer = new byte[1024];
	using MemoryStream messageBuffer = new();
	bool discarding = false;

	while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
	{
		WebSocketReceiveResult result = await ws.ReceiveAsync(
			new ArraySegment<byte>(buffer),
			ct
		);

		if (result.MessageType == WebSocketMessageType.Close)
		{
			await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
			return;
		}

		if (result.MessageType != WebSocketMessageType.Text)
		{
			messageBuffer.SetLength(0);
			discarding = false;
			continue;
		}

		if (discarding)
		{
			if(result.EndOfMessage)
				discarding = false;
			continue;
		}
		
		if(messageBuffer.Length + result.Count > 4096)
		{
			Console.WriteLine("[warn] Ignoring oversized WebSocket control message.");
			messageBuffer.SetLength(0);
			discarding = !result.EndOfMessage;
			continue;
		}

		messageBuffer.Write(buffer, 0, result.Count);

		if (!result.EndOfMessage)
			continue;

		string text = Encoding.UTF8.GetString(messageBuffer.ToArray());
		messageBuffer.SetLength(0);

		JsonDocument document;
		try
		{
			document = JsonDocument.Parse(text);
		}
		catch (JsonException)
		{
			Console.WriteLine($"[warn] Invalid WebSocket control message: {text}");
			continue;
		}

		using (document)
		{
			JsonElement root = document.RootElement;

			if (root.ValueKind != JsonValueKind.Object ||
				!root.TryGetProperty("type", out JsonElement typeElement) ||
				typeElement.ValueKind != JsonValueKind.String)
				continue;

			switch (typeElement.GetString())
			{
				case "select":
					await HandleSelectAsync(root, state, stream, writeLock, hostCt);
					break;
				case "move":
					await HandleMoveAsync(root, state, stream, writeLock, hostCt);
					break;
				case "button":
					await HandleButtonAsync(root, stream, writeLock, hostCt);
					break;
				case "wheel":
					await HandleWheelAsync(root, stream, writeLock, hostCt);
					break;
				case "key":
					await HandleKeyAsync(root, stream, writeLock, hostCt);
					break;
				case "text":
					await HandleTextAsync(root, stream, writeLock, hostCt);
					break;
				case "cursor":
					await HandleCursorAsync(root, stream, writeLock, hostCt);
					break;
			}
		}
	}
}

static async Task HandleSelectAsync(
	JsonElement root,
	ViewerState state,
	SslStream stream,
	SemaphoreSlim writeLock,
	CancellationToken ct)
{
	if(!root.TryGetProperty("monitor", out JsonElement monitorElement) ||
		!monitorElement.TryGetInt32(out int index))
		return;
	
	if(!state.SelectMonitor(index))
	{
		Console.WriteLine($"[warn] Viewer selected invalid monitor {index}.");
		return;
	}
	
	byte[] payload = new byte[2];
	BinaryPrimitives.WriteUInt16BigEndian(payload, (ushort)index);
	await SendToHostAsync(stream, writeLock, MessageType.SelectMonitor, payload, ct);
}

static async Task HandleMoveAsync(
	JsonElement root,
	ViewerState state,
	SslStream stream,
	SemaphoreSlim writeLock,
	CancellationToken ct)
{
	if(!root.TryGetProperty("x", out JsonElement xElement) || !xElement.TryGetInt32(out int x) ||
		!root.TryGetProperty("y", out JsonElement yElement) || !yElement.TryGetInt32(out int y))
		return;
	
	MonitorInfo? monitor = state.Monitors.FirstOrDefault(m =>m.Index == state.SelectedMonitor);
	if(monitor is null)
		return;
	
	x = Math.Clamp(x, 0, monitor.Width - 1);
	y = Math.Clamp(y, 0, monitor.Height - 1);
	
	byte[] payload = InputCodec.SerializeMouseMove((ushort)state.SelectedMonitor, x, y);
	await SendToHostAsync(stream, writeLock, MessageType.MouseMove, payload, ct);
}

static async Task HandleButtonAsync(
	JsonElement root,
	SslStream stream,
	SemaphoreSlim writeLock,
	CancellationToken ct)
{
	if(!root.TryGetProperty("button", out JsonElement buttonElement) ||
		!buttonElement.TryGetInt32(out int button) ||
		button < 0 || button > InputCodec.MAX_BUTTON ||
		!TryReadBool(root, "down", out bool down))
		return;
	
	byte[] payload = InputCodec.SerializeMouseButton((byte)button, down);
	await SendToHostAsync(stream, writeLock, MessageType.MouseButton, payload, ct);
}

static async Task HandleWheelAsync(
	JsonElement root,
	SslStream stream,
	SemaphoreSlim writeLock,
	CancellationToken ct)
{
	if(!root.TryGetProperty("delta", out JsonElement deltaElement) ||
		!deltaElement.TryGetInt32(out int delta) || delta == 0)
		return;
	
	bool horizontal = root.TryGetProperty("horizontal", out JsonElement horizontalElement) && horizontalElement.ValueKind == JsonValueKind.True;
	
	byte[] payload = InputCodec.SerializeMouseWheel(delta, horizontal);
	await SendToHostAsync(stream, writeLock, MessageType.MouseWheel, payload, ct);
}

static async Task HandleKeyAsync(
	JsonElement root,
	SslStream stream,
	SemaphoreSlim writeLock,
	CancellationToken ct)
{
	if(!root.TryGetProperty("key", out JsonElement keyElement) ||
		!keyElement.TryGetInt32(out int key) ||
		key <= 0 || key > 0xFF ||
		!TryReadBool(root, "down", out bool down))
		return;
	
	byte[] payload = InputCodec.SerializeKeyboard((ushort)key, down);
	await SendToHostAsync(stream, writeLock, MessageType.Keyboard, payload, ct);
}

static async Task HandleTextAsync(
	JsonElement root,
	SslStream stream,
	SemaphoreSlim writeLock,
	CancellationToken ct)
{
	if(!root.TryGetProperty("text", out JsonElement textElement) ||
		textElement.ValueKind != JsonValueKind.String)
		return;

	string? text = textElement.GetString();
	if(string.IsNullOrEmpty(text) || text.Length > 64)
		return;

	byte[] payload = Encoding.UTF8.GetBytes(text);
	await SendToHostAsync(stream, writeLock, MessageType.TextInput, payload, ct);
}

static async Task HandleCursorAsync(
	JsonElement root,
	SslStream stream,
	SemaphoreSlim writeLock,
	CancellationToken ct)
{
	if(!TryReadBool(root, "suppressWhileMoving", out bool suppress))
		return;
	
	byte[] payload = new byte[] { suppress ? (byte)1 : (byte)0 };
	await SendToHostAsync(stream, writeLock, MessageType.CursorMode, payload, ct);
}

static bool TryReadBool(JsonElement root, string property, out bool value)
{
	value = false;
	if(!root.TryGetProperty(property, out JsonElement element))
		return false;
	
	if(element.ValueKind == JsonValueKind.True)
	{
		value = true;
		return true;
	}
	
	return element.ValueKind == JsonValueKind.False;
}

static async Task SendToHostAsync(
	SslStream stream,
	SemaphoreSlim writeLock,
	MessageType type,
	ReadOnlyMemory<byte> payload,
	CancellationToken ct)
{
	await writeLock.WaitAsync(ct);
	try
	{
		await MessageWriter.WriteAsync(stream, type, payload, ct);
	}
	finally
	{
		writeLock.Release();
	}
}

static async Task TrySendDisconnectAsync(SslStream stream, SemaphoreSlim writeLock)
{
	using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(2));
	try
	{
		await writeLock.WaitAsync(timeoutCts.Token);
		try
		{
			await MessageWriter.WriteAsync(stream, MessageType.Disconnect, ReadOnlyMemory<byte>.Empty, timeoutCts.Token);
		}
		finally
		{
			writeLock.Release();
		}
	}
	catch(Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
	{
		Console.WriteLine($"[warn] Could not send Disconnect to Host: {ex.Message}");
	}
}

static async Task TrySendReleaseInputsAsync(SslStream stream, SemaphoreSlim writeLock)
{
	using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(2));
	try
	{
		await writeLock.WaitAsync(timeoutCts.Token);
		try
		{
			await MessageWriter.WriteAsync(stream, MessageType.ReleaseInputs, ReadOnlyMemory<byte>.Empty, timeoutCts.Token);
		}
		finally
		{
			writeLock.Release();
		}
	}
	catch(Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
	{
		Console.WriteLine($"[warn] Could not send ReleaseInputs: {ex.Message}");
	}
}

static async Task TrySendSessionEndedAsync(WebSocket ws, string reason)
{
	if(ws.State != WebSocketState.Open)
		return;
	
	using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(2));
	try
	{
		byte[] message = JsonSerializer.SerializeToUtf8Bytes(new
		{
			type = "session",
			state = "ended",
			reason,
		});
		
		await ws.SendAsync(message, WebSocketMessageType.Text, true, timeoutCts.Token);
		await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Session ended", timeoutCts.Token);
	}
	catch(Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
	{
		Util.WriteLineVerbose($"[warn] Could not notify browser of session end: {ex.Message}");
	}
}

static async Task TryCloseWebSocketAsync(WebSocket ws)
{
	if(ws.State != WebSocketState.None)
		return;
	
	using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(1));
	try
	{
		await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeoutCts.Token);
	}
	catch(Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
	{
		Util.WriteLineVerbose($"[warn] Could not close browser WebSocket: {ex.Message}");
	}
}
