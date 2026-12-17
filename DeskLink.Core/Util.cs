using System.Net;
using System.Net.Sockets;

namespace DeskLink.Core;

public class Util
{
	private static object _LogLock = new();
	/// <summary>
	/// Prints a line to the console ONLY if the program has been executed with <c>--verbose</c>.
	/// <br/>
	/// This prints in a different format than normal printing.
	/// </summary>
	/// <param name="line">The line to print.</param>
	public static void WriteLineVerbose(string line)
	{
		if(!CoreOptions.Verbose)
			return;

		lock (_LogLock)
		{
			Console.ForegroundColor = ConsoleColor.Green;
			Console.WriteLine(line);
			Console.ResetColor();
		}
	}

	/// <summary>
	/// Prints multiple lines to the console.
	/// </summary>
	/// <param name="lines">Array containing all the lines to print.</param>
	/// <param name="verbose">If <c>true</c>, these lines will only print if the program has been started with <c>--verbose</c> and in a different format.</param>
	public static void WriteLines(string[] lines, bool verbose = false)
	{
		if(verbose)
			foreach(string line in lines)
				WriteLineVerbose(line);
		else
			foreach(string line in lines)
				Console.WriteLine(line);
	}
	
	/// <summary>
	/// Checks if an IP address is a local IPv4 address.
	/// </summary>
	/// <param name="ip">The IP address to check.</param>
	/// <returns>If the provided IP address is a local IPv4 address.</returns>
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
	
	/// <summary>
	/// Checks if an IP address is a link-local IPv4 address.
	/// </summary>
	/// <param name="ip">The IP address to check.</param>
	/// <returns>If the provided IP address is a link-local IPv4 address.</returns>
	public static bool IsLinkLocalIpv4(IPAddress ip)
	{
		// 169.254.0.0/16, the "i couldn't get a dhcp lease" address
		byte[] bytes = ip.GetAddressBytes();
		return bytes[0] == 169 && bytes[1] == 254;
	}
}
