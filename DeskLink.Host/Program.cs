using System.Net;
using System.Net.Sockets;
using System.Text;
using DeskLink.Core;

const int Port = 5000;

IPEndPoint ipEndPoint = new(IPAddress.Loopback, Port);
TcpListener listener = new(ipEndPoint);
listener.Start();

Console.WriteLine("DeskLink Host");
Console.WriteLine("=============");
Console.WriteLine();

string pin = PinGenerator.Generate();
Console.WriteLine($"PIN: {pin}");
Console.WriteLine();

Console.WriteLine($"Listening on 127.0.0.1:{Port}");
Console.WriteLine("Waiting for a viewer...");

using TcpClient client = await listener.AcceptTcpClientAsync();
Console.WriteLine("Viewer conectado!");
await using NetworkStream stream = client.GetStream();

await MessageWriter.WriteAsync(stream, MessageType.AuthChallenge, Encoding.UTF8.GetBytes(pin));
Console.WriteLine("Auth challenge sent.");

Message response = await MessageReader.ReadAsync(stream);

if(response.Header.Type != MessageType.AuthResponse)
{
	Console.WriteLine($"Unexpected message. Expected message: {MessageType.AuthResponse.ToString()}");
	return;
}

string receivedPin = Encoding.UTF8.GetString(response.Payload);
if(receivedPin != pin)
{
	Console.WriteLine("Failed auth.");
	
	await MessageWriter.WriteAsync(stream, MessageType.AuthFailure, Encoding.UTF8.GetBytes("Invalid PIN"));
	
	return;
}

Console.WriteLine("Successful auth.");

await MessageWriter.WriteAsync(stream, MessageType.AuthSuccess, Encoding.UTF8.GetBytes("Authentication successful"));

listener.Stop();

Console.WriteLine();
Console.WriteLine("Press Enter to exit.");
Console.ReadLine();