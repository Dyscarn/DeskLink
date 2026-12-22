using System.Net.Sockets;

namespace DeskLink.Core.Net;

public static class SocketTuning
{
	public static void EnableTcpKeepAlive(TcpClient client)
	{
		Socket socket = client.Client;
		socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);

		try
		{
			socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);
			socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 3);
			socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
		}
		catch (SocketException)
		{
			// older platforms don't expose per-socket keepalive tuning; OS defaults still apply
		}
	}
}
