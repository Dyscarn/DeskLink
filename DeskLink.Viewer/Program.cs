using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeskLink.Core;
using DeskLink.Core.Capture;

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

int frameCount = 0;
// int index = 0;
long bytesSinceReport = 0;
long lastReport = Environment.TickCount64;
// long lastSave = 0;

try
{
	while (true)
	{
		Message message = await MessageReader.ReadAsync(stream);
		
		if(message.Header.Type == MessageType.Disconnect)
		{
			Console.WriteLine("Host ended the session.");
			break;
		}
		
		if(message.Header.Type != MessageType.ScreenFrame)
		{
			Util.WriteLineVerbose($"Ignoring unexpected message {message.Header.Type}.");
			continue;
		}
		
		byte[] payload = message.Payload;
		const int prefix = ProtocolConstants.FramePrefixSize;
		
		if(payload.Length < prefix)
		{
			Console.WriteLine("Malformed frame: payload shorter than prefix");
			break;
		}
		
		FrameCodec codec = (FrameCodec)payload[0];
		int monitor = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2, 2));
		int width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(4, 4)));
		int height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(8, 4)));
		int jpegLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(12, 4)));
		
		if(codec != FrameCodec.Jpeg || width <= 0 || height <= 0 || jpegLength != payload.Length - prefix)
		{
			Console.WriteLine("Malformed frame header.");
			break;
		}
		
		ReadOnlySpan<byte> jpeg = payload.AsSpan(prefix);
		
		frameCount++;
		bytesSinceReport += jpeg.Length;
		
		long now = Environment.TickCount64;
		
		// if(lastSave == 0 || now - lastSave >= 1000)
		// {
		// 	index++;
		// 	File.WriteAllBytes($"latest{index}.jpg", jpeg);
		// 	lastSave = now;
		// }
		
		if(now - lastReport >= 1000)
		{
			Console.WriteLine($"{frameCount} fps | monitor {monitor} | {width}x{height} | {jpeg.Length / 1024} KB/frame | {bytesSinceReport / 1024} KB/s");
			frameCount = 0;
			bytesSinceReport = 0;
			lastReport = now;
		}
	}
}
catch(EndOfStreamException)
{
	Console.WriteLine("Host closed the connection.");
}
catch(IOException ex)
{
	Console.WriteLine($"Connection lost: {ex.Message}");
}
