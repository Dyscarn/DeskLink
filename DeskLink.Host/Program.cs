using System.Net;
using System.Net.Sockets;

const int Port = 5000;

Console.WriteLine("DeskLink Host");
Console.WriteLine("=============");
Console.WriteLine();

var listener = new TcpListener(IPAddress.Loopback, Port);
listener.Start();

Console.WriteLine($"Escuchando en 127.0.0.1:{Port}");
Console.WriteLine("Esperando a un viewer...");

using TcpClient client = await listener.AcceptTcpClientAsync();

Console.WriteLine("Viewer conectado!");

listener.Stop();

Console.WriteLine("Pulsa Enter para salir.");
Console.ReadLine();