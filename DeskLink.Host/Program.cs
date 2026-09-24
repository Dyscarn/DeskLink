using System.Net;
using System.Net.Sockets;
using System.Text;
using DeskLink.Core;

const int Port = 5000;

Console.WriteLine("DeskLink Host");
Console.WriteLine("=============");
Console.WriteLine();

IPEndPoint ipEndPoint = new(IPAddress.Loopback, Port);
TcpListener listener = new(ipEndPoint);
listener.Start();

Console.WriteLine($"Escuchando en 127.0.0.1:{Port}");
Console.WriteLine("Esperando a un viewer...");

using TcpClient client = await listener.AcceptTcpClientAsync();
Console.WriteLine("Viewer conectado!");
await using NetworkStream stream = client.GetStream();

string message = "😭son";
byte[] bytes = Encoding.UTF8.GetBytes(message);
await MessageWriter.WriteAsync(stream, MessageType.Welcome, bytes);

Console.WriteLine($"Mensaje \"{message}\" enviado.");

listener.Stop();

Console.WriteLine("Pulsa Enter para salir.");
Console.ReadLine();