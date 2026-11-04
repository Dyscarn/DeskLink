using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeskLink.Core;
using DeskLink.Host.Security;

const int Port = 5000;

Console.WriteLine("DeskLink Host");
Console.WriteLine("=============");
Console.WriteLine();

string pin = PinGenerator.Generate();
Console.WriteLine($"PIN: {pin}");
Console.WriteLine();

X509Certificate2 certificate = HostCertificate.GetOrCreate();
string fingerprint = HostCertificate.GetFingerprint(certificate);

IPAddress lanAddress = GetLanAddress();

IPEndPoint ipEndPoint = new(lanAddress, Port);
TcpListener listener = new(ipEndPoint);
listener.Start();

Console.WriteLine("Certificate fingerprint:");
Console.WriteLine(fingerprint);
Console.WriteLine();

Console.WriteLine($"Listening on 127.0.0.1:{Port}");
Console.WriteLine("Waiting for a viewer...");

bool running = true;
while(running) {
	using TcpClient client = await listener.AcceptTcpClientAsync();
	Console.WriteLine("Viewer conectado!");
	await using NetworkStream networkStream = client.GetStream();
	await using SslStream stream = new(networkStream);

	try
	{
		await stream.AuthenticateAsServerAsync(
			new SslServerAuthenticationOptions
			{
				ServerCertificate = certificate,
				
				EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
				
				CertificateRevocationCheckMode = X509RevocationMode.NoCheck
			}
		);
		
		Console.WriteLine("TLS established.");
		Console.WriteLine();
	}
	catch(Exception ex) when (ex is AuthenticationException or IOException)
	{
		Console.WriteLine($"TLS authentication failed: {ex.Message}");
		return;
	}

	byte[] challenge = RandomNumberGenerator.GetBytes(32);

	await MessageWriter.WriteAsync(stream, MessageType.AuthChallenge, challenge);
	Console.WriteLine("Auth challenge sent.");

	byte[] expectedResponse = ComputePinProof(pin, challenge);
	bool authenticated = false;

	for(int attempt = 1; attempt <= 5; attempt++)
	{
		Message response = await MessageReader.ReadAsync(stream);
		if(response.Header.Type != MessageType.AuthResponse)
		{
			Console.WriteLine($"Unexpected message. Expected {MessageType.AuthResponse}.");
			return;
		}
		
		if(response.Payload.Length != expectedResponse.Length)
		{
			Console.WriteLine("Invalid authentication response.");
			continue;
		}
		
		if(CryptographicOperations.FixedTimeEquals(response.Payload, expectedResponse))
		{
			authenticated = true;
			break;
		}
		
		Console.WriteLine($"Invalid PIN attempt {attempt}/5.");
		
		await MessageWriter.WriteAsync(
			stream,
			MessageType.AuthFailure,
			Encoding.UTF8.GetBytes("Invalid PIN.")
		);
		
		await Task.Delay(500);
	}

	CryptographicOperations.ZeroMemory(expectedResponse);

	if(!authenticated)
	{
		Console.WriteLine("Authentication failed.");
		return;
	}

	Console.WriteLine("Successful authentication.");

	await MessageWriter.WriteAsync(stream, MessageType.AuthSuccess, Encoding.UTF8.GetBytes("Authentication successful."));
}

listener.Stop();

Console.WriteLine();
Console.WriteLine("Press Enter to exit.");
Console.ReadLine();

static byte[] ComputePinProof(string pin, ReadOnlySpan<byte> challenge)
{
	byte[] pinKey = SHA256.HashData(Encoding.UTF8.GetBytes(pin));
	byte[] protocolPrefix = "DeskLink/Auth/v1"u8.ToArray();
	byte[] data = new byte[protocolPrefix.Length + challenge.Length];
	
	protocolPrefix.CopyTo(data, 0);
	challenge.CopyTo(data.AsSpan(protocolPrefix.Length));
	
	byte[] result = HMACSHA256.HashData(pinKey, data);
	
	CryptographicOperations.ZeroMemory(pinKey);
	
	return result;
}

static IPAddress GetLanAddress()
{
	foreach(NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
	{
		if(networkInterface.OperationalStatus != OperationalStatus.Up ||
			(networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
			continue;
		
		IPInterfaceProperties properties = networkInterface.GetIPProperties();
		foreach(UnicastIPAddressInformation address in properties.UnicastAddresses)
		{
			IPAddress ip = address.Address;
			
			if(ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip))
				continue;
			
			// byte[] bytes = ip.GetAddressBytes();
			
			// if(bytes[0] == 192 && bytes[1] == 168)
				return ip;
		}
	}
	
	throw new InvalidOperationException("No active LAN IPv4 address was found.");
}
