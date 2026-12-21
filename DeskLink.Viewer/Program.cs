using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.WebSockets;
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

ViewerState state = new();

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
builder.WebHost.UseUrls("http://127.0.0.1:5080");

WebApplication app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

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

	ViewerStreamingSnapshot? snapshot = null;

	try
	{
		if (state.TryGetStreaming(out ViewerStreamingSnapshot streaming))
		{
			snapshot = streaming;

			await SendSessionStateAsync(ws, "streaming", null, 0, wsCts.Token);
			await SendMonitorsAsync(ws, streaming.Monitors, streaming.SelectedMonitor, wsCts.Token);

			// linked to the host session so a buffered stale frame can't drain after a drop
			using CancellationTokenSource sessionCts =
				CancellationTokenSource.CreateLinkedTokenSource(wsCts.Token, streaming.Connection.SessionToken);

			Task sendTask = SendFramesAsync(ws, streaming.Hub, sessionCts.Token);
			Task receiveTask = ReceiveControlAsync(ws, state, streaming, sessionCts.Token);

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
		}

		await SendCurrentSessionStateAsync(ws, state, cts.IsCancellationRequested);
	}
	catch (OperationCanceledException) { }
	catch (WebSocketException) { }
	catch (IOException) { }
	catch (ObjectDisposedException) { }
	finally
	{
		if (snapshot != null && state.State == ViewerSessionState.Streaming)
			await snapshot.Connection.TrySendReleaseInputsAsync();

		await TryCloseWebSocketAsync(ws);
	}
});

try
{
	await app.StartAsync();
	Process.Start(new ProcessStartInfo("http://127.0.0.1:5080") { UseShellExecute = true });

	await ViewerSessionRunner.RunAsync(Host, state, cts.Token);
}
catch(Exception ex)
{
	Console.WriteLine($"[error] {ex}");
}
finally
{
	using CancellationTokenSource stopCts = new(TimeSpan.FromSeconds(5));

	try
	{
		await app.StopAsync(stopCts.Token);
	}
	catch(Exception ex)
	{
		Console.WriteLine($"[warn] Viewer UI shutdown: {ex.Message}");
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
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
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
					await HandleSelectAsync(root, state, snapshot, ct);
					break;
				case "move":
					await HandleMoveAsync(root, state, snapshot, ct);
					break;
				case "button":
					await HandleButtonAsync(root, snapshot, ct);
					break;
				case "wheel":
					await HandleWheelAsync(root, snapshot, ct);
					break;
				case "key":
					await HandleKeyAsync(root, snapshot, ct);
					break;
				case "text":
					await HandleTextAsync(root, snapshot, ct);
					break;
				case "cursor":
					await HandleCursorAsync(root, snapshot, ct);
					break;
			}
		}
	}
}

static async Task HandleSelectAsync(
	JsonElement root,
	ViewerState state,
	ViewerStreamingSnapshot snapshot,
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
	await snapshot.Connection.TrySendAsync(MessageType.SelectMonitor, payload, ct);
}

static async Task HandleMoveAsync(
	JsonElement root,
	ViewerState state,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if(!root.TryGetProperty("x", out JsonElement xElement) || !xElement.TryGetInt32(out int x) ||
		!root.TryGetProperty("y", out JsonElement yElement) || !yElement.TryGetInt32(out int y))
		return;

	int selected = state.SelectedMonitor;
	MonitorInfo? monitor = snapshot.Monitors.FirstOrDefault(m => m.Index == selected);
	if(monitor is null)
		return;

	x = Math.Clamp(x, 0, monitor.Width - 1);
	y = Math.Clamp(y, 0, monitor.Height - 1);

	byte[] payload = InputCodec.SerializeMouseMove((ushort)selected, x, y);
	await snapshot.Connection.TrySendAsync(MessageType.MouseMove, payload, ct);
}

static async Task HandleButtonAsync(
	JsonElement root,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if(!root.TryGetProperty("button", out JsonElement buttonElement) ||
		!buttonElement.TryGetInt32(out int button) ||
		button < 0 || button > InputCodec.MAX_BUTTON ||
		!TryReadBool(root, "down", out bool down))
		return;

	byte[] payload = InputCodec.SerializeMouseButton((byte)button, down);
	await snapshot.Connection.TrySendAsync(MessageType.MouseButton, payload, ct);
}

static async Task HandleWheelAsync(
	JsonElement root,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if(!root.TryGetProperty("delta", out JsonElement deltaElement) ||
		!deltaElement.TryGetInt32(out int delta) || delta == 0)
		return;

	bool horizontal = root.TryGetProperty("horizontal", out JsonElement horizontalElement) && horizontalElement.ValueKind == JsonValueKind.True;

	byte[] payload = InputCodec.SerializeMouseWheel(delta, horizontal);
	await snapshot.Connection.TrySendAsync(MessageType.MouseWheel, payload, ct);
}

static async Task HandleKeyAsync(
	JsonElement root,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if(!root.TryGetProperty("key", out JsonElement keyElement) ||
		!keyElement.TryGetInt32(out int key) ||
		key <= 0 || key > 0xFF ||
		!TryReadBool(root, "down", out bool down))
		return;

	byte[] payload = InputCodec.SerializeKeyboard((ushort)key, down);
	await snapshot.Connection.TrySendAsync(MessageType.Keyboard, payload, ct);
}

static async Task HandleTextAsync(
	JsonElement root,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if(!root.TryGetProperty("text", out JsonElement textElement) ||
		textElement.ValueKind != JsonValueKind.String)
		return;

	string? text = textElement.GetString();
	if(string.IsNullOrEmpty(text) || text.Length > 64)
		return;

	byte[] payload = Encoding.UTF8.GetBytes(text);
	await snapshot.Connection.TrySendAsync(MessageType.TextInput, payload, ct);
}

static async Task HandleCursorAsync(
	JsonElement root,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if(!TryReadBool(root, "suppressWhileMoving", out bool suppress))
		return;

	byte[] payload = new byte[] { suppress ? (byte)1 : (byte)0 };
	await snapshot.Connection.TrySendAsync(MessageType.CursorMode, payload, ct);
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

static async Task SendSessionStateAsync(
	WebSocket ws,
	string sessionState,
	string? reason,
	int attempt,
	CancellationToken ct)
{
	if(ws.State != WebSocketState.Open)
		return;

	byte[] message = JsonSerializer.SerializeToUtf8Bytes(new
	{
		type = "session",
		state = sessionState,
		reason,
		attempt,
	});

	await ws.SendAsync(message, WebSocketMessageType.Text, true, ct);
}

static async Task SendMonitorsAsync(
	WebSocket ws,
	IReadOnlyList<MonitorInfo> monitors,
	int selected,
	CancellationToken ct)
{
	JsonSerializerOptions options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

	byte[] message = JsonSerializer.SerializeToUtf8Bytes(new
	{
		type = "monitors",
		monitors,
		selected,
	}, options);

	await ws.SendAsync(message, WebSocketMessageType.Text, true, ct);
}

static async Task SendCurrentSessionStateAsync(WebSocket ws, ViewerState state, bool viewerStopping)
{
	if(ws.State != WebSocketState.Open)
		return;

	using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(2));

	if(viewerStopping)
	{
		await SendSessionStateAsync(ws, "ended", "Viewer shut down.", 0, timeoutCts.Token);
		return;
	}

	switch(state.State)
	{
		case ViewerSessionState.Ended:
			await SendSessionStateAsync(ws, "ended", state.Reason ?? "Session ended.", 0, timeoutCts.Token);
			break;
		case ViewerSessionState.Connecting:
			await SendSessionStateAsync(ws, "connecting", state.Reason, 0, timeoutCts.Token);
			break;
		case ViewerSessionState.Streaming:
			// a new host session is already up; let the browser attach again
			break;
		default:
			await SendSessionStateAsync(ws, "reconnecting", state.Reason, state.Attempt, timeoutCts.Token);
			break;
	}
}

static async Task TryCloseWebSocketAsync(WebSocket ws)
{
	if(ws.State != WebSocketState.Open)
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