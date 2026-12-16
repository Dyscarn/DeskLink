using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DeskLink.Core;

class AuthenticationUtil
{
	// derive a key from the pin, then hmac the prefix, challenge and cert hash. both sides must compute the exact same thing
	public static byte[] ComputePinProof(string pin, ReadOnlySpan<byte> challenge, ReadOnlySpan<byte> serverCertHash)
	{
		byte[] pinKey = SHA256.HashData(Encoding.UTF8.GetBytes(pin));
		byte[] protocolPrefix = "DeskLink/Auth/v1"u8.ToArray();
		byte[] data = new byte[protocolPrefix.Length + challenge.Length + serverCertHash.Length];
		
		protocolPrefix.CopyTo(data, 0);
		challenge.CopyTo(data.AsSpan(protocolPrefix.Length));
		serverCertHash.CopyTo(data.AsSpan(protocolPrefix.Length + challenge.Length));
		
		byte[] result = HMACSHA256.HashData(pinKey, data);
		CryptographicOperations.ZeroMemory(pinKey);
		return result;
	}
	
	public static IPAddress SelectLanAddress()
	{
		List<IPAddress> candidates = new();
		
		// gets all available & valid LAN IP addresses in every network interface of this device
		foreach(NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
		{
			if(ni.OperationalStatus != OperationalStatus.Up)
				continue;
			if(ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
				continue;
			
			IPInterfaceProperties props = ni.GetIPProperties();
			foreach(UnicastIPAddressInformation addr in props.UnicastAddresses)
			{
				IPAddress ip = addr.Address;
				if(ip.AddressFamily != AddressFamily.InterNetwork)
					continue;
				if(IPAddress.IsLoopback(ip))
					continue;
				if(ip.IsIPv6Multicast)
					continue;
				
				candidates.Add(ip);
			}
		}
		
		// gives priority to private IPs and links
		candidates.Sort((a, b) =>
		{
			int rank(IPAddress x) =>
				Util.IsPrivateLanIpv4(x) ? 0 :
				Util.IsLinkLocalIpv4(x) ? 1 : 2;
			return rank(a).CompareTo(rank(b));
		});
		
		// checks every IP based on priority and returns the first one that works
		foreach(IPAddress ip in candidates)
		{
			try
			{
				using TcpListener test = new(new IPEndPoint(ip, ProtocolConstants.NET_PORT));
				test.Start();
				test.Stop();
				return ip;
			}
			catch(SocketException) {  }
		}
		
		throw new InvalidOperationException("No available LAN IPv4 address could be bound for listening.");
	}
}