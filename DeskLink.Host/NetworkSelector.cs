using System.Net;
using DeskLink.Core;

namespace DeskLink.Host;

internal static class NetworkSelector
{
	public static IPAddress ChooseAddress()
	{
		List<AuthenticationUtil.LanCandidate> candidates = AuthenticationUtil.GetLanCandidates();
		
		if(HostOptions.BindAddress is string requested)
		{
			if(!IPAddress.TryParse(requested, out IPAddress? parsed))
				throw new InvalidOperationException($"Invalid --bind address: {requested}");
			
			if(parsed.Equals(IPAddress.Any))
				return parsed;
			
			if(!candidates.Any(c => c.Address.Equals(parsed)))
				throw new InvalidOperationException($"{parsed} is not an active LAN IPv4 address on this machine. Available: {string.Join(", ", candidates.Select(c => c.Address))}");
			
			return parsed;
		}
		
		if(candidates.Count == 0)
			throw new InvalidOperationException("No active LAN IPv4 address found. Connect an adapter or pass --bind 0.0.0.0");
		
		if(candidates.Count == 1 || Console.IsInputRedirected)
			return candidates[0].Address;
		
		Log.Info("network_selector", "Select the network to host DeskLink on:");
		for(int i = 0; i < candidates.Count; i++)
		{
			AuthenticationUtil.LanCandidate c = candidates[i];
			string kind = c.IsPrivate ? "private" : c.IsLinkLocal ? "link-local" : "other";
			Console.WriteLine($"  [{i + 1}] {c.Address,-15} {c.InterfaceName} ({c.Type}, {kind})");
		}

		while (true)
		{
			Console.Write($"Choice [1-{candidates.Count}] (Enter = 1): ");
			string? line = Console.ReadLine();
			if(string.IsNullOrWhiteSpace(line))
				return candidates[0].Address;
			
			if(int.TryParse(line, out int pick) && pick >= 1 && pick <= candidates.Count)
				return candidates[pick - 1].Address;
			
			Log.Info("network_selector", "Invalid choice.");
		}
	}
}