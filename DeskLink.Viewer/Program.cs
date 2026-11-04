using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeskLink.Core;

const string Host = "192.168.1.3";
const int Port = 5000;

Util.WriteLines([
	"DeskLink Viewer",
	"===============",
	"",
	$"Connecting to {Host}:{Port}..."
]);

TcpClient client = new();

await client.ConnectAsync(Host, Port);

Console.WriteLine("Connected!");

string? pinnedFingerprint = AuthenticationUtil.LoadPinnedFingerprint(Host);
bool isFirstConnection = pinnedFingerprint == null;
string? pendingFingerprint = null;

if(isFirstConnection)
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
			if(certificate is not X509Certificate2 certificate2)
				return false;
			
			if(DateTime.UtcNow < certificate2.NotBefore.ToUniversalTime() ||
				DateTime.UtcNow > certificate2.NotAfter.ToUniversalTime())
				return false;
			
			string actualFingerprint = AuthenticationUtil.GetCertificateFingerprint(certificate2);
			
			if(isFirstConnection)
			{
				//TOFU
				pendingFingerprint = actualFingerprint;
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

Util.WriteLines([
	"Due to security reasons, as this is the first connection to this host,",
	"you must confirm that the fingerprint sent to you is the same as displayed",
	"in the host to check if an attacker is intercepting this signal.",
	"",
	"If you don't know what to do here, ask IT or read the usage manual.",
	"",
	$"Fingerprint: {pendingFingerprint}"
]);
string? fingerprintConfirmation = null;
do
{
	Console.WriteLine("Does this match the fingerprint on the host? (y/n): ");
	string? confirmation = Console.ReadLine();
	if(confirmation == null || (confirmation.ToLower() != "y" && confirmation.ToLower() != "n"))
	{
		Console.WriteLine("Invalid answer.");
		continue;
	}
	if(confirmation.ToLower() == "n")
	{
		Console.WriteLine("Invalid fingerprint, stopping program.");
		
		
		return;
	}
}
while(fingerprintConfirmation == null);

Message challenge = await MessageReader.ReadAsync(stream);
if(challenge.Header.Type != MessageType.AuthChallenge)
{
	Console.Write("Authentication challenge expected.");
	return;
}
if(challenge.Payload.Length != 32)
{
	Console.WriteLine("Invalid authentication length.");
	return;
}

Console.WriteLine();
Console.WriteLine("Input the host's PIN: ");

string? pin = Console.ReadLine();
if (string.IsNullOrWhiteSpace(pin))
{
	Console.WriteLine("No PIN has been entered.");
	return;
}

byte[] proof = AuthenticationUtil.ComputePinProof(pin, challenge.Payload);

await MessageWriter.WriteAsync(stream, MessageType.AuthResponse, proof);
CryptographicOperations.ZeroMemory(proof);

Message result = await MessageReader.ReadAsync(stream);

switch (result.Header.Type)
{
	case MessageType.AuthSuccess:
		Console.WriteLine("Auth successful.");
		
		if(isFirstConnection)
		{
			pinnedFingerprint = pendingFingerprint!;
			AuthenticationUtil.SavePinnedFingerprint(Host, pinnedFingerprint);
		}
		
		break;
	
	case MessageType.AuthFailure:
		Console.WriteLine("Failed auth.");
		break;
	
	default:
		Console.WriteLine($"Unexpected response: {result.Header.Type}");
		break;
}

Console.WriteLine();
Console.WriteLine("Press Enter to exit.");
Console.ReadLine();
