using System.Net.Sockets;

const string Host = "127.0.0.1";
const int Port = 5000;

Console.WriteLine("DeskLink Viewer");
Console.WriteLine("===============");
Console.WriteLine();

Console.WriteLine($"Conectando a {Host}:{Port}...");

using var client = new TcpClient();

await client.ConnectAsync(Host, Port);

Console.WriteLine("Conectado!");

Console.WriteLine("Pulsa Enter para salir.");
Console.ReadLine();

