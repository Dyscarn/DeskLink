using System.Net;

namespace DeskLink.Host;

internal static class NetworkSelector
{
	public static List<HostNetworkCandidate> GetCandidates()
	{
		List<AuthenticationUtil.LanCandidate> candidates = AuthenticationUtil.GetLanCandidates();
		List<HostNetworkCandidate> options = [];

		foreach (AuthenticationUtil.LanCandidate c in candidates)
		{
			options.Add(new HostNetworkCandidate(
				c.Address.ToString(),
				c.InterfaceName,
				c.Description,
				c.Type.ToString(),
				c.IsPrivate,
				c.IsLinkLocal,
				false));
		}

		// Keep the old --bind 0.0.0.0 capability available from the UI too.
		options.Add(new HostNetworkCandidate(
			IPAddress.Any.ToString(),
			"All network adapters",
			"Listen on every interface",
			"Any",
			false,
			false,
			true));

		return options;
	}

	public static bool TryResolveAddress(
		string requested,
		IReadOnlyList<HostNetworkCandidate> candidates,
		out IPAddress address,
		out string error)
	{
		error = "";
		address = IPAddress.None;

		if (!IPAddress.TryParse(requested, out IPAddress? parsed))
		{
			error = $"Invalid address: {requested}";
			return false;
		}

		if (parsed.Equals(IPAddress.Any))
		{
			address = parsed;
			return true;
		}

		if (!candidates.Any(c => !c.IsAny && c.Address == parsed.ToString()))
		{
			error = $"{parsed} is not an active LAN IPv4 address on this machine.";
			return false;
		}

		address = parsed;
		return true;
	}
}

internal sealed record HostNetworkCandidate(
	string Address,
	string InterfaceName,
	string Description,
	string Type,
	bool IsPrivate,
	bool IsLinkLocal,
	bool IsAny);
