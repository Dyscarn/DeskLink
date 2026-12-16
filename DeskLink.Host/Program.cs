using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeskLink.Core;
using DeskLink.Host.Capture;
using DeskLink.Host.Interop;
using DeskLink.Host.Security;

NativeMethods.EnablePerMonitorDpiAwareness();

if(args.Contains("--capture-test"))
{
	CaptureTest.Run();
	return;
}

if (args.Contains("--encode-test"))
{
	EncodingTest.Run();
	return;
}

Console.WriteLine("DeskLink Host");
Console.WriteLine("=============");
Console.WriteLine();

string pin = PinGenerator.Generate();
Console.WriteLine($"PIN: {pin}");
Console.WriteLine();

X509Certificate2 certificate = HostCertificate.GetOrCreate();
string fingerprint = HostCertificate.GetFingerprint(certificate);

IPAddress lanAddress = AuthenticationUtil.SelectLanAddress();

IPEndPoint ipEndPoint = new(lanAddress, ProtocolConstants.NET_PORT);
TcpListener listener = new(ipEndPoint);
listener.Start();

Console.WriteLine("Certificate fingerprint:");
Console.WriteLine(fingerprint);
Console.WriteLine();

Console.WriteLine($"Listening on 127.0.0.1:{ProtocolConstants.NET_PORT}");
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
	byte[] certHash = SHA256.HashData(certificate.RawData);
	
	byte[] payload = new byte[64];
	certHash.CopyTo(payload, 0);
	challenge.CopyTo(payload, 32);

	await MessageWriter.WriteAsync(stream, MessageType.AuthChallenge, payload);
	Console.WriteLine("Auth challenge sent.");
	
	byte[] expectedResponse = AuthenticationUtil.ComputePinProof(pin, challenge, certHash);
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
