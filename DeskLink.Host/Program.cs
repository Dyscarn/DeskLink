using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskLink.Core;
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

// pick a lan ip we can actually bind and listen on
IPAddress lanAddress = NetworkSelector.ChooseAddress();

TcpListener listener = new(new IPEndPoint(lanAddress, ProtocolConstants.NET_PORT));
try
{
	listener.Start();
}
catch (SocketException ex)
{
	Console.WriteLine($"Could not listen on {lanAddress}:{ProtocolConstants.NET_PORT}: {ex.Message}");
	return;
}

Console.WriteLine("Certificate fingerprint:");
Console.WriteLine(fingerprint);
Console.WriteLine();

Console.WriteLine($"Listening on {listener.LocalEndpoint}");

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

Console.WriteLine("Waiting for a viewer...");

HostStatus status = new();
status.Initialize(pin, fingerprint, listener.LocalEndpoint.ToString() ?? "", reachableAddresses);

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

bool uiStarted = false;
try
{
	await app.StartAsync();
	uiStarted = true;
	Console.WriteLine($"Host UI: http://127.0.0.1:{HostOptions.UiPort}");
	Console.WriteLine();
}
catch (Exception ex)
{
	Console.WriteLine($"[warn] Could not start Host UI on 127.0.0.1:{HostOptions.UiPort}: {ex.Message}");
}

using CancellationTokenSource cts = new();
DiscoveryResponder? discovery = DiscoveryResponder.TryStart(lanAddress, cts.Token);
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

NativeMethods.BeginHighResolutionTimers();
try
{
	while (!cts.IsCancellationRequested)
	{
		try
		{
			await ViewerSession.RunAsync(listener, certificate, pin, status, cts.Token);
		}
		catch (Exception ex) when (ex is AuthenticationException or IOException or InvalidDataException or OperationCanceledException)
		{
			Console.WriteLine($"Viewer disconnected: {ex.Message}");
			if (ex is OperationCanceledException)
				break;

			status.SetError(ex.Message);
		}
		finally
		{
			status.ViewerDisconnected();
		}
	}
}
finally
{
	discovery?.Dispose();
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

listener.Stop();

Console.WriteLine();
Console.WriteLine("Press Enter to exit.");
Console.ReadLine();