using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeskLink.Core;

const string Host = "192.168.1.3";
const int Port = 5000;

Console.WriteLine("DeskLink Viewer");
Console.WriteLine("===============");
Console.WriteLine();

Console.WriteLine($"Connecting to {Host}:{Port}...");

TcpClient client = new();

await client.ConnectAsync(Host, Port);

Console.WriteLine("Connected!");

string? pinnedFingerprint = LoadPinnedFingerprint(Host);

if(pinnedFingerprint == null)
{
	Console.WriteLine();
	Console.WriteLine("This is the first connection to this host.");
	Console.WriteLine("Compare the certificate fingerprint below");
	Console.WriteLine("with the one displayed by the DeskLink Host.");
	
	Console.WriteLine();
	
	Console.Write("Host certificate fingerprint: ");
	string? input = Console.ReadLine();
	
	if(string.IsNullOrWhiteSpace(input))
	{
		Console.WriteLine("No certificate fingerprint entered.");
		return;
	}
	
	pinnedFingerprint = NormalizeFingerprint(input);
	
	Console.WriteLine();
}
else Console.WriteLine("Using previously pinned certificate.");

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
			
			string actualFingerprint = GetCertificateFingerprint(certificate2);
			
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
	Console.WriteLine();
	Console.WriteLine("TLS authentication failed.");
	Console.WriteLine("If this is intentional, remove the stored pin and pair the host again.");
	return;
}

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

byte[] proof = ComputePinProof(pin, challenge.Payload);

await MessageWriter.WriteAsync(stream, MessageType.AuthResponse, proof);
CryptographicOperations.ZeroMemory(proof);

Message result = await MessageReader.ReadAsync(stream);

switch (result.Header.Type)
{
	case MessageType.AuthSuccess:
		Console.WriteLine("Auth successful.");
		
		SavePinnedFingerprint(Host, pinnedFingerprint);
		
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

static byte[] ComputePinProof(string pin, ReadOnlySpan<byte> challenge)
{
	byte[] pinKey = SHA256.HashData(Encoding.UTF8.GetBytes(pin));
	byte[] prefix = "DeskLink/Auth/v1"u8.ToArray();
	byte[] data = new byte[prefix.Length + challenge.Length];
	
	prefix.CopyTo(data, 0);
	
	challenge.CopyTo(data.AsSpan(prefix.Length));
	
	byte[] result = HMACSHA256.HashData(pinKey, data);
	
	CryptographicOperations.ZeroMemory(pinKey);
	
	return result;
}

static string GetCertificateFingerprint(X509Certificate certificate)
{
	byte[] hash = SHA256.HashData(certificate.GetRawCertData());
	return NormalizeFingerprint(Convert.ToHexString(hash));
}

static string NormalizeFingerprint(string fingerprint)
{
	return new string(
		fingerprint
			.Where(Uri.IsHexDigit)
			.Select(char.ToUpperInvariant)
			.ToArray()
	);
}

static string GetPinFilePath(string host)
{
	string directory = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
		"DeskLink",
		"PinnedHosts"
	);
	
	Directory.CreateDirectory(directory);
	
	byte[] hostHash = SHA256.HashData(Encoding.UTF8.GetBytes(host));
	string fileName = Convert.ToHexString(hostHash) + ".fingerprint";
	return Path.Combine(directory, fileName);
}

static string? LoadPinnedFingerprint(string host)
{
	string path = GetPinFilePath(host);
	
	if(!File.Exists(path))
		return null;
	
	string value = File.ReadAllText(path);
	
	if(string.IsNullOrWhiteSpace(value))
		return null;
	
	return NormalizeFingerprint(value);
}

static void SavePinnedFingerprint(string host, string fingerprint)
{
	string path = GetPinFilePath(host);
	File.WriteAllText(path, NormalizeFingerprint(fingerprint));
}
