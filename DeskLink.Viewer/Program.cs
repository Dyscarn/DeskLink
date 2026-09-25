using System.Net.Sockets;
using System.Text;
using DeskLink.Core;

const string Host = "127.0.0.1";
const int Port = 5000;

Console.WriteLine("DeskLink Viewer");
Console.WriteLine("===============");
Console.WriteLine();

Console.WriteLine($"Connecting to {Host}:{Port}...");

TcpClient client = new();

await client.ConnectAsync(Host, Port);
NetworkStream stream = client.GetStream();

Console.WriteLine("Connected!");

Message challenge = await MessageReader.ReadAsync(stream);
if(challenge.Header.Type != MessageType.AuthChallenge)
{
	Console.Write("Auth challenge expected.");
	return;
}

Console.WriteLine();
Console.WriteLine("Input the host's PIN: ");

string? pin = Console.ReadLine();
if (string.IsNullOrWhiteSpace(pin))
{
	Console.WriteLine("No PIN has been input.");
	return;
}

await MessageWriter.WriteAsync(stream, MessageType.AuthResponse, Encoding.UTF8.GetBytes(pin));
Message result = await MessageReader.ReadAsync(stream);

switch (result.Header.Type)
{
	case MessageType.AuthSuccess:
		Console.WriteLine("Auth successful.");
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

