using System.Net.Sockets;
using System.Text;
using DeskLink.Core;

const string Host = "127.0.0.1";
const int Port = 5000;

Console.WriteLine("DeskLink Viewer");
Console.WriteLine("===============");
Console.WriteLine();

Console.WriteLine($"Conectando a {Host}:{Port}...");

TcpClient client = new();

await client.ConnectAsync(Host, Port);
NetworkStream stream = client.GetStream();

Console.WriteLine("Conectado!");

Message challenge = await MessageReader.ReadAsync(stream);
if(challenge.Header.Type != MessageType.AuthChallenge)
{
	Console.Write("Se esperó un reto de autenticación.");
	return;
}

Console.WriteLine();
Console.WriteLine("Inserte el PIN del Host: ");

string? pin = Console.ReadLine();
if (string.IsNullOrWhiteSpace(pin))
{
	Console.WriteLine("No se ha introducido un PIN.");
	return;
}

await MessageWriter.WriteAsync(stream, MessageType.AuthResponse, Encoding.UTF8.GetBytes(pin));
Message result = await MessageReader.ReadAsync(stream);

switch (result.Header.Type)
{
	case MessageType.AuthSuccess:
		Console.WriteLine("Autenticación exitosa.");
		break;
	
	case MessageType.AuthFailure:
		Console.WriteLine("Autenticación fallida.");
		break;
	
	default:
		Console.WriteLine($"Respuesta inesperada: {result.Header.Type}");
		break;
}

Console.WriteLine();
Console.WriteLine("Pulsa Enter para salir.");
Console.ReadLine();

