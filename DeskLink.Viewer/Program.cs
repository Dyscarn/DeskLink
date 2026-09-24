using System.Net.Sockets;
using System.Text;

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

byte[] buffer = new byte[1024];
int bytesRead = await stream.ReadAsync(buffer);
string message = Encoding.UTF8.GetString(buffer, 0, bytesRead);

Console.WriteLine($"Recibido \"{message}\".");

Console.WriteLine("Pulsa Enter para salir.");
Console.ReadLine();

