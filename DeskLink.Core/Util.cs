using System.Net;
using System.Net.Sockets;

namespace DeskLink.Core;

public class Util
{
	public static void WriteLines(string[] lines)
	{
		foreach(string line in lines)
			Console.WriteLine(line);
	}
	
	public static bool IsPrivateLanIpv4(IPAddress ip)
	{
		if(ip.AddressFamily != AddressFamily.InterNetwork)
			return false;
		
		byte[] bytes = ip.GetAddressBytes();
		
		// 10.0.0.0/8
		if(bytes[0] == 10)
			return true;
		
		// 172.16.0.0/12
		if(bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
			return true;
		
		// 192.168.0.0/16
		if(bytes[0] == 192 && bytes[1] == 168)
			return true;
		
		return false;
	}
	
	public static bool IsLinkLocalIpv4(IPAddress ip)
	{
		// 169.254.0.0/16, the "i couldn't get a dhcp lease" address
		byte[] bytes = ip.GetAddressBytes();
		return bytes[0] == 169 && bytes[1] == 254;
	}
}
