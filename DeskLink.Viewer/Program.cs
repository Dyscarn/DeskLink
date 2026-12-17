using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeskLink.Core;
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

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5080");

WebApplication app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

FrameHub hub = new();

app.Map("/ws", async context =>
{
	if (!context.WebSockets.IsWebSocketRequest)
	{
		context.Response.StatusCode = StatusCodes.Status400BadRequest;
		return;
	}
	
	using WebSocket ws = await context.WebSockets.AcceptWebSocketAsync();
	try
	{
		await foreach(byte[] jpeg in hub.Reader.ReadAllAsync(context.RequestAborted))
			await ws.SendAsync(jpeg, WebSocketMessageType.Binary, true, context.RequestAborted);
	}
	catch(OperationCanceledException) {  }
	catch(WebSocketException) {  }
});

using CancellationTokenSource cts = new();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

await app.StartAsync();

Process.Start(new ProcessStartInfo("http://127.0.0.1:5080") { UseShellExecute = true });
try
{
	await FrameReceiver.ReceiveAsync(stream, hub, cts.Token);
}
catch (OperationCanceledException) {  }
catch (EndOfStreamException)
{
	Console.WriteLine("Host closed the connection.");
}
catch(IOException ex)
{
	Console.WriteLine($"Connection lost: {ex.Message}");
}
catch(InvalidDataException ex)
{
	Console.WriteLine($"Protocol error: {ex.Message}");
}
finally
{
	hub.Writer.TryComplete();
}

await app.StopAsync();
