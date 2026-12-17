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
	
	public sealed record LanCandidate(IPAddress Address, string InterfaceName, string Description, NetworkInterfaceType Type)
	{
		public bool IsPrivate => Util.IsPrivateLanIpv4(Address);
		public bool IsLinkLocal => Util.IsLinkLocalIpv4(Address);
	}
	
	private static int Rank(LanCandidate c) => c.IsPrivate ? 0 : c.IsLinkLocal ? 1 : 2;
	public static List<LanCandidate> GetLanCandidates()
	{
		List<LanCandidate> candidates = new();
		
		foreach(NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
		{
			if(ni.OperationalStatus != OperationalStatus.Up)
				continue;
			if(ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
				continue;
			
			foreach(UnicastIPAddressInformation addr in ni.GetIPProperties().UnicastAddresses)
			{
				IPAddress ip = addr.Address;
				if(ip.AddressFamily != AddressFamily.InterNetwork)
					continue;
				if(IPAddress.IsLoopback(ip))
					continue;
				
				candidates.Add(new LanCandidate(ip, ni.Name, ni.Description, ni.NetworkInterfaceType));
			}
		}
		
		candidates.Sort((a, b) => Rank(a).CompareTo(Rank(b)));
		return candidates;
	}
}