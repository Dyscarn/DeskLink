using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskLink.Core;
using DeskLink.Core.Capture;
using DeskLink.Core.Message;
using DeskLink.Host;
using DeskLink.Host.Capture;
using DeskLink.Host.Interop;
using DeskLink.Host.Security;
using DeskLink.Host.Session;
using HostOptions = DeskLink.Host.HostOptions;

NativeMethods.EnablePerMonitorDpiAwareness();

CoreOptions.Init(args);
HostOptions.Init(args);

// little side modes for testing capture and encoding without the whole network dance
if (HostOptions.CaptureTest)
{
	CaptureTest.Run();
	return;
}

if (HostOptions.EncodeTest)
{
	EncodingTest.Run();
	return;
}

Console.WriteLine("DeskLink Host");
Console.WriteLine("=============");
Console.WriteLine();

if (!HostOptions.SkipFirewall)
	FirewallBootstrapper.EnsureRules();

// the pin is what proves the viewer is really talking to you and not some middleman
string pin = HostOptions.Pin ?? PinGenerator.Generate();
Console.WriteLine($"PIN: {pin}");
Console.WriteLine();

// reuse the stored cert so the fingerprint stays the same across runs
X509Certificate2 certificate = HostCertificate.GetOrCreate();
string fingerprint = HostCertificate.GetFingerprint(certificate);

Console.WriteLine("Certificate fingerprint:");
Console.WriteLine(fingerprint);
Console.WriteLine();

List<HostNetworkCandidate> networkCandidates = NetworkSelector.GetCandidates();

HostStatus status = new();
status.InitializeSetup(pin, fingerprint, networkCandidates);

string ownWebRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");

WebApplicationBuilder builder = Directory.Exists(ownWebRoot)
	? WebApplication.CreateBuilder(new WebApplicationOptions
	{
		ContentRootPath = AppContext.BaseDirectory,
		WebRootPath = ownWebRoot,
	}
) : WebApplication.CreateBuilder();
builder.WebHost.UseUrls($"http://127.0.0.1:{HostOptions.UiPort}");
builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);

WebApplication app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
	OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

JsonSerializerOptions statusJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

app.MapGet("/api/status", (HttpContext context) =>
{
	context.Response.Headers.CacheControl = "no-store";
	return Results.Json(status.Snapshot(), statusJsonOptions);
});

app.MapPost("/api/settings", async (HttpContext context) =>
{
	try
	{
		using JsonDocument document = await JsonDocument.ParseAsync(context.Request.Body);

		if (document.RootElement.ValueKind != JsonValueKind.Object ||
			!document.RootElement.TryGetProperty("codec", out JsonElement codecElement) ||
			codecElement.ValueKind != JsonValueKind.String)
			return Results.Json(new { error = "Missing codec." }, statusJsonOptions, statusCode: 400);

		string value = (codecElement.GetString() ?? "").Trim().ToLowerInvariant();
		FrameCodec? codec = value switch
		{
			"h264" or "h.264" or "avc" => FrameCodec.H264,
			"jpeg" or "jpg" => FrameCodec.Jpeg,
			_ => null,
		};

		if (codec is null)
			return Results.Json(new { error = "Unknown codec. Use h264 or jpeg." }, statusJsonOptions, statusCode: 400);

		status.SetCodec(codec.Value);
		return Results.Json(status.Snapshot(), statusJsonOptions);
	}
	catch (JsonException)
	{
		return Results.Json(new { error = "Invalid JSON body." }, statusJsonOptions, statusCode: 400);
	}
});

app.MapPost("/api/listen", async (HttpContext context) =>
{
	try
	{
		using JsonDocument document = await JsonDocument.ParseAsync(context.Request.Body);

		if (document.RootElement.ValueKind != JsonValueKind.Object ||
			!document.RootElement.TryGetProperty("address", out JsonElement addressElement) ||
			addressElement.ValueKind != JsonValueKind.String)
			return Results.Json(new { error = "Missing address." }, statusJsonOptions, statusCode: 400);

		string address = addressElement.GetString() ?? "";

		if (!status.TryRequestListen(address, out string error))
			return Results.Json(new { error }, statusJsonOptions, statusCode: 400);

		return Results.Json(status.Snapshot(), statusJsonOptions);
	}
	catch (JsonException)
	{
		return Results.Json(new { error = "Invalid JSON body." }, statusJsonOptions, statusCode: 400);
	}
});

app.MapPost("/api/listen/stop", () =>
{
	if (!status.TryRequestStopListen(out string error))
		return Results.Json(new { error }, statusJsonOptions, statusCode: 409);

	return Results.Json(status.Snapshot(), statusJsonOptions);
});

bool uiStarted = false;
try
{
	await app.StartAsync();
	uiStarted = true;

	string uiUrl = $"http://127.0.0.1:{HostOptions.UiPort}";
	Console.WriteLine($"Host UI: {uiUrl}");
	Console.WriteLine();

	if (!HostOptions.NoBrowser)
	{
		try
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = uiUrl,
				UseShellExecute = true,
			});
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[warn] Could not open Host UI in browser: {ex.Message}");
		}
	}
}
catch (Exception ex)
{
	Console.WriteLine($"[warn] Could not start Host UI on 127.0.0.1:{HostOptions.UiPort}: {ex.Message}");
}

if (!uiStarted && HostOptions.BindAddress is null)
{
	Console.WriteLine("[error] Host UI failed to start and no --bind address was supplied.");
	await app.DisposeAsync();
	return;
}

// --bind still works as before, but without it the address is chosen in the UI.
if (HostOptions.BindAddress is string bindAddress &&
	!status.TryRequestListen(bindAddress, out string bindError))
{
	Console.WriteLine($"[warn] {bindError} Choose an address in the Host UI.");
}

using CancellationTokenSource cts = new();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

NativeMethods.BeginHighResolutionTimers();

try
{
	while (!cts.IsCancellationRequested)
	{
		IPAddress lanAddress;

		try
		{
			lanAddress = await status.WaitForListenRequestAsync(cts.Token);
		}
		catch (OperationCanceledException)
		{
			break;
		}

		TcpListener listener = new(new IPEndPoint(lanAddress, ProtocolConstants.NET_PORT));

		try
		{
			listener.Start();
		}
		catch (SocketException ex)
		{
			listener.Stop();
			status.ListenFailed($"Could not listen on {lanAddress}:{ProtocolConstants.NET_PORT}: {ex.Message}");
			continue;
		}

		using CancellationTokenSource listenCts =
			CancellationTokenSource.CreateLinkedTokenSource(cts.Token);

		DiscoveryResponder? discovery = null;

		try
		{
			List<string> reachableAddresses = [];

			if (lanAddress.Equals(IPAddress.Any))
			{
				Console.WriteLine("Reachable on:");
				foreach (AuthenticationUtil.LanCandidate c in AuthenticationUtil.GetLanCandidates())
				{
					string entry = $"{c.Address}:{ProtocolConstants.NET_PORT} ({c.InterfaceName})";
					reachableAddresses.Add(entry);
					Console.WriteLine($"  {entry}");
				}
			}
			else
			{
				reachableAddresses.Add($"{lanAddress}:{ProtocolConstants.NET_PORT}");
			}

			Console.WriteLine($"Listening on {listener.LocalEndpoint}");
			Console.WriteLine("Waiting for a viewer...");
			Console.WriteLine();

			discovery = DiscoveryResponder.TryStart(lanAddress, listenCts.Token);

			if (discovery is null)
				status.AddEvent("warn", "LAN discovery failed to start on UDP 5001.");

			status.ListenStarted(
				listener.LocalEndpoint.ToString() ?? "",
				reachableAddresses,
				listenCts.Cancel);

			while (!listenCts.IsCancellationRequested)
			{
				try
				{
					await ViewerSession.RunAsync(listener, certificate, pin, status, listenCts.Token);
				}
				catch (OperationCanceledException) when (listenCts.IsCancellationRequested)
				{
					break;
				}
				catch (Exception ex) when (ex is AuthenticationException or IOException or InvalidDataException)
				{
					Console.WriteLine($"Viewer disconnected: {ex.Message}");

					if (listenCts.IsCancellationRequested)
						break;

					status.SetError(ex.Message);
				}
				finally
				{
					if (!listenCts.IsCancellationRequested)
						status.ViewerDisconnected();
				}
			}
		}
		finally
		{
			discovery?.Dispose();
			listener.Stop();

			if (!cts.IsCancellationRequested)
				status.ListenStopped();
		}
	}
}
finally
{
	NativeMethods.EndHighResolutionTimers();
	status.SetStopped();

	if (uiStarted)
	{
		try
		{
			await app.StopAsync();
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[warn] Host UI shutdown: {ex.Message}");
		}
	}

	await app.DisposeAsync();
}

// Console.WriteLine();
// Console.WriteLine("Press Enter to exit.");
// Console.ReadLine();
