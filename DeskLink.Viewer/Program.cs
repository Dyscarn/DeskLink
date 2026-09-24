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
Console.WriteLine("Conectado!");

NetworkStream stream = client.GetStream();

Message message = await MessageReader.ReadAsync(stream);
string text = Encoding.UTF8.GetString(message.Payload);

Console.WriteLine($"Recibido \"{text}\".");

Console.WriteLine("Pulsa Enter para salir.");
Console.ReadLine();

