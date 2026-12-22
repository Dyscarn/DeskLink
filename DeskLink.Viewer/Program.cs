using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DeskLink.Core;
using DeskLink.Core.Capture;
using DeskLink.Core.Clipboard;
using DeskLink.Core.Input;
using DeskLink.Core.Message;
using DeskLink.Viewer;

ViewerOptions.Init(args);

Util.WriteLines([
	"DeskLink Viewer",
	"===============",
	"",
	"Viewer UI: http://127.0.0.1:5080"
]);

ViewerState state = new();
ViewerPrompter prompter = new(state);

using CancellationTokenSource cts = new();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

ViewerController controller = new(state, prompter, cts.Token);
HostDiscovery? discovery = HostDiscovery.TryStart(cts.Token);

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
builder.WebHost.UseUrls("http://127.0.0.1:5080");

WebApplication app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

JsonSerializerOptions jsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

app.MapGet("/api/session", (HttpContext context) =>
{
	context.Response.Headers.CacheControl = "no-store";
	return Results.Json(state.Snapshot(), jsonOptions);
});

app.MapGet("/api/discovery", (HttpContext context) =>
{
	context.Response.Headers.CacheControl = "no-store";

	return Results.Json(new
	{
		hosts = discovery?.Snapshot() ?? [],
	}, jsonOptions);
});

app.MapPost("/api/session/connect", async (HttpContext context) =>
{
	JsonElement? body = await ReadJsonBodyAsync(context);

	if (body is not JsonElement root ||
		root.ValueKind != JsonValueKind.Object ||
		!root.TryGetProperty("host", out JsonElement hostElement) ||
		hostElement.ValueKind != JsonValueKind.String)
		return Results.Json(new { error = "Missing host." }, jsonOptions, statusCode: 400);

	string? host = hostElement.GetString();

	if (string.IsNullOrWhiteSpace(host) || !ViewerController.IsValidHost(host))
		return Results.Json(new { error = "Invalid host address." }, jsonOptions, statusCode: 400);

	bool started = await controller.ConnectAsync(host);

	if (!started)
		return Results.Json(new { error = "Could not start the session." }, jsonOptions, statusCode: 400);

	return Results.Json(state.Snapshot(), jsonOptions);
});

app.MapPost("/api/session/disconnect", async () =>
{
	await controller.DisconnectAsync();
	return Results.Json(state.Snapshot(), jsonOptions);
});

app.MapPost("/api/session/pin", async (HttpContext context) =>
{
	JsonElement? body = await ReadJsonBodyAsync(context);

	if (body is not JsonElement root ||
		root.ValueKind != JsonValueKind.Object ||
		!root.TryGetProperty("pin", out JsonElement pinElement) ||
		pinElement.ValueKind != JsonValueKind.String)
		return Results.Json(new { error = "Missing PIN." }, jsonOptions, statusCode: 400);

	string? pin = pinElement.GetString();

	if (string.IsNullOrWhiteSpace(pin) || pin.Length > 64)
		return Results.Json(new { error = "Invalid PIN." }, jsonOptions, statusCode: 400);

	if (!prompter.SubmitPin(pin))
		return Results.Json(new { error = "No PIN prompt is active." }, jsonOptions, statusCode: 409);

	return Results.Json(state.Snapshot(), jsonOptions);
});

app.MapPost("/api/session/fingerprint", async (HttpContext context) =>
{
	JsonElement? body = await ReadJsonBodyAsync(context);

	if (body is not JsonElement root ||
		root.ValueKind != JsonValueKind.Object ||
		!root.TryGetProperty("accept", out JsonElement acceptElement) ||
		acceptElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
		return Results.Json(new { error = "Missing accept flag." }, jsonOptions, statusCode: 400);

	if (!prompter.SubmitFingerprint(acceptElement.GetBoolean()))
		return Results.Json(new { error = "No fingerprint prompt is active." }, jsonOptions, statusCode: 409);

	return Results.Json(state.Snapshot(), jsonOptions);
});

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
	using SemaphoreSlim wsSendLock = new(1, 1);

	ViewerStreamingSnapshot? snapshot = null;

	try
	{
		if (state.TryGetStreaming(out ViewerStreamingSnapshot streaming))
		{
			snapshot = streaming;

			await SendSessionStateAsync(ws, state, false, wsCts.Token);
			await SendMonitorsAsync(ws, streaming.Monitors, streaming.SelectedMonitor, wsCts.Token);

			// linked to the host session so a buffered stale frame can't drain after a drop
			using CancellationTokenSource sessionCts =
				CancellationTokenSource.CreateLinkedTokenSource(wsCts.Token, streaming.Connection.SessionToken);

			Task sendTask = SendFramesAsync(ws, streaming.Hub, wsSendLock, sessionCts.Token);
			Task receiveTask = ReceiveControlAsync(ws, state, streaming, wsSendLock, sessionCts.Token);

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

	if (ViewerOptions.Host is string initialHost)
	{
		if (ViewerController.IsValidHost(initialHost))
			await controller.ConnectAsync(initialHost);
		else
			Log.Warn("viewer", $"Ignoring invalid --host value: {initialHost}");
	}

	Process.Start(new ProcessStartInfo("http://127.0.0.1:5080") { UseShellExecute = true });

	await Task.Delay(Timeout.Infinite, cts.Token);
}
catch (OperationCanceledException)
{
	// Ctrl+C
}
catch (Exception ex)
{
	Console.WriteLine($"[error] {ex}");
}
finally
{
	await controller.DisposeAsync();
	discovery?.Dispose();

	using CancellationTokenSource stopCts = new(TimeSpan.FromSeconds(5));

	try
	{
		await app.StopAsync(stopCts.Token);
	}
	catch (Exception ex)
	{
		Console.WriteLine($"[warn] Viewer UI shutdown: {ex.Message}");
	}

	await app.DisposeAsync();
}

static async Task<JsonElement?> ReadJsonBodyAsync(HttpContext context)
{
	try
	{
		JsonElement element = await JsonSerializer.DeserializeAsync<JsonElement>(
			context.Request.Body,
			cancellationToken: context.RequestAborted
		);

		return element.ValueKind == JsonValueKind.Undefined ? null : element;
	}
	catch (JsonException)
	{
		return null;
	}
}

static async Task SendFramesAsync(
	WebSocket ws,
	FrameHub hub,
	SemaphoreSlim sendLock,
	CancellationToken ct)
{
	await foreach (byte[] jpeg in hub.Reader.ReadAllAsync(ct))
	{
		await sendLock.WaitAsync(ct);

		try
		{
			await ws.SendAsync(jpeg, WebSocketMessageType.Binary, true, ct);
		}
		finally
		{
			sendLock.Release();
		}

	}
}

const int MAX_CONTROL_MESSAGE_BYTES = 512 * 1024;
static async Task ReceiveControlAsync(
	WebSocket ws,
	ViewerState state,
	ViewerStreamingSnapshot snapshot,
	SemaphoreSlim sendLock,
	CancellationToken ct)
{
	byte[] buffer = new byte[1024];
	using MemoryStream messageBuffer = new();
	using CancellationTokenSource clipboardCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
	Task? clipboardTask = null;
	bool discarding = false;
	try
	{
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
				if (result.EndOfMessage)
					discarding = false;
				continue;
			}

			if (messageBuffer.Length + result.Count > MAX_CONTROL_MESSAGE_BYTES)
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
					case "clipboard-copy":
						if (clipboardTask == null || clipboardTask.IsCompleted)
							clipboardTask = HandleClipboardCopyAsync(
								ws,
								snapshot,
								sendLock,
								clipboardCts.Token
							);
						break;
					case "clipboard-paste":
						await HandleClipboardPasteAsync(root, snapshot, ct);
						break;
				}
			}
		}
	}
	finally
	{
		clipboardCts.Cancel();

		if (clipboardTask != null)
		{
			try
			{
				await clipboardTask;
			}
			catch (OperationCanceledException) { }
			catch (WebSocketException) { }
			catch (IOException) { }
			catch (ObjectDisposedException) { }
		}
	}
}

static async Task HandleSelectAsync(
	JsonElement root,
	ViewerState state,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if (!root.TryGetProperty("monitor", out JsonElement monitorElement) ||
		!monitorElement.TryGetInt32(out int index))
		return;

	if (!state.SelectMonitor(index))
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
	if (!root.TryGetProperty("x", out JsonElement xElement) || !xElement.TryGetInt32(out int x) ||
		!root.TryGetProperty("y", out JsonElement yElement) || !yElement.TryGetInt32(out int y))
		return;

	int selected = state.SelectedMonitor;
	MonitorInfo? monitor = snapshot.Monitors.FirstOrDefault(m => m.Index == selected);
	if (monitor is null)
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
	if (!root.TryGetProperty("button", out JsonElement buttonElement) ||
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
	if (!root.TryGetProperty("delta", out JsonElement deltaElement) ||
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
	if (!root.TryGetProperty("key", out JsonElement keyElement) ||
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
	if (!root.TryGetProperty("text", out JsonElement textElement) ||
		textElement.ValueKind != JsonValueKind.String)
		return;

	string? text = textElement.GetString();
	if (string.IsNullOrEmpty(text) || text.Length > 64)
		return;

	byte[] payload = Encoding.UTF8.GetBytes(text);
	await snapshot.Connection.TrySendAsync(MessageType.TextInput, payload, ct);
}

static async Task HandleClipboardCopyAsync(
	WebSocket ws,
	ViewerStreamingSnapshot snapshot,
	SemaphoreSlim sendLock,
	CancellationToken ct)
{
	ClipboardTextResult result;

	try
	{
		result = await snapshot.Connection.RequestClipboardCopyAsync(ct);
	}
	catch (OperationCanceledException)
	{
		return;
	}
	catch (Exception ex)
	{
		Console.WriteLine($"[warn] Clipboard copy failed: {ex.Message}");
		return;
	}

	if (ws.State != WebSocketState.Open || ct.IsCancellationRequested)
		return;

	byte[] message = JsonSerializer.SerializeToUtf8Bytes(new
	{
		type = "clipboard",
		status = ClipboardCodec.ToWire(result.Status),
		text = result.Text,
	});

	try
	{
		await sendLock.WaitAsync(ct);

		try
		{
			await ws.SendAsync(message, WebSocketMessageType.Text, true, ct);
		}
		finally
		{
			sendLock.Release();
		}
	}
	catch (Exception ex) when (
		ex is OperationCanceledException or
			WebSocketException or
			IOException or
			ObjectDisposedException or
			InvalidOperationException)
	{
		// The browser connection is closing.
	}
}

static async Task HandleClipboardPasteAsync(
	JsonElement root,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if (!root.TryGetProperty("text", out JsonElement textElement) ||
		textElement.ValueKind != JsonValueKind.String)
		return;

	string? text = textElement.GetString();
	if (string.IsNullOrEmpty(text))
		return;

	bool sent = await snapshot.Connection.TrySendClipboardPasteAsync(text, ct);
	if (!sent)
		Util.WriteLineVerbose("[warn] Clipboard paste was not sent.");
}

static async Task HandleCursorAsync(
	JsonElement root,
	ViewerStreamingSnapshot snapshot,
	CancellationToken ct)
{
	if (!TryReadBool(root, "suppressWhileMoving", out bool suppress))
		return;

	byte[] payload = [suppress ? (byte)1 : (byte)0];
	await snapshot.Connection.TrySendAsync(MessageType.CursorMode, payload, ct);
}

static bool TryReadBool(JsonElement root, string property, out bool value)
{
	value = false;
	if (!root.TryGetProperty(property, out JsonElement element))
		return false;

	if (element.ValueKind == JsonValueKind.True)
	{
		value = true;
		return true;
	}

	return element.ValueKind == JsonValueKind.False;
}

static async Task SendSessionStateAsync(
	WebSocket ws,
	ViewerState state,
	bool viewerStopping,
	CancellationToken ct)
{
	if (ws.State != WebSocketState.Open)
		return;

	ViewerStateSnapshot current = state.Snapshot();

	ViewerStateSnapshot snapshot = viewerStopping
		? new ViewerStateSnapshot("ended", current.Host, "Viewer shut down.", 0, null)
		: current;

	byte[] message = JsonSerializer.SerializeToUtf8Bytes(new
	{
		type = "session",
		state = snapshot.State,
		host = snapshot.Host,
		reason = snapshot.Reason,
		attempt = snapshot.Attempt,
		fingerprint = snapshot.Fingerprint,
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
	if (ws.State != WebSocketState.Open)
		return;

	using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(2));

	if (viewerStopping)
	{
		await SendSessionStateAsync(ws, state, true, timeoutCts.Token);
		return;
	}

	if (state.State == ViewerSessionState.Streaming)
		return;

	await SendSessionStateAsync(ws, state, false, timeoutCts.Token);
}

static async Task TryCloseWebSocketAsync(WebSocket ws)
{
	if (ws.State != WebSocketState.Open)
		return;

	using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(1));
	try
	{
		await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeoutCts.Token);
	}
	catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
	{
		Util.WriteLineVerbose($"[warn] Could not close browser WebSocket: {ex.Message}");
	}
}
