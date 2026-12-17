using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeskLink.Core;
using DeskLink.Host;
using DeskLink.Host.Capture;
using DeskLink.Host.Interop;
using DeskLink.Host.Security;
using DeskLink.Host.Session;

NativeMethods.EnablePerMonitorDpiAwareness();

CoreOptions.init(args);
HostOptions.init(args);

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

// the pin is what proves the viewer is really talking to you and not some middleman
string pin = PinGenerator.Generate();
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

if (lanAddress.Equals(IPAddress.Any))
{
	Console.WriteLine("Reachable on:");
	foreach(AuthenticationUtil.LanCandidate c in AuthenticationUtil.GetLanCandidates())
		Console.WriteLine($"  {c.Address}:{ProtocolConstants.NET_PORT} ({c.InterfaceName})");
}

Console.WriteLine("Waiting for a viewer...");

using CancellationTokenSource cts = new();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

NativeMethods.BeginHighResolutionTimers();
try
{
	while (!cts.IsCancellationRequested)
	{
		try
		{
			await ViewerSession.RunAsync(listener, certificate, pin, cts.Token);
		}
		catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException)
		{
			Console.WriteLine($"Viewer disconnected: {ex.Message}");
			if (ex is OperationCanceledException)
				break;
		}
	}
}
finally
{
	NativeMethods.EndHighResolutionTimers();
}

listener.Stop();

Console.WriteLine();
Console.WriteLine("Press Enter to exit.");
Console.ReadLine();
