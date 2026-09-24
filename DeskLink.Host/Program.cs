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

Console.WriteLine($"Escuchando en 127.0.0.1:{Port}");
Console.WriteLine("Esperando a un viewer...");

using TcpClient client = await listener.AcceptTcpClientAsync();
Console.WriteLine("Viewer conectado!");
await using NetworkStream stream = client.GetStream();

await MessageWriter.WriteAsync(stream, MessageType.AuthChallenge, Encoding.UTF8.GetBytes(pin));
Console.WriteLine("Reto de autenticación enviado.");

Message response = await MessageReader.ReadAsync(stream);

if(response.Header.Type != MessageType.AuthResponse)
{
	Console.WriteLine($"Mensaje inesperado. Mensaje esperado: {MessageType.AuthResponse.ToString()}");
	return;
}

string receivedPin = Encoding.UTF8.GetString(response.Payload);
if(receivedPin != pin)
{
	Console.WriteLine("Autenticación fallida.");
	
	await MessageWriter.WriteAsync(stream, MessageType.AuthFailure, Encoding.UTF8.GetBytes("Invalid PIN"));
	
	return;
}

Console.WriteLine("Autenticación exitosa.");

await MessageWriter.WriteAsync(stream, MessageType.AuthSuccess, Encoding.UTF8.GetBytes("Authentication successful"));

listener.Stop();

Console.WriteLine();
Console.WriteLine("Pulsa Enter para salir.");
Console.ReadLine();