using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

class AuthenticationUtil
{
	public static byte[] ComputePinProof(string pin, ReadOnlySpan<byte> challenge, ReadOnlySpan<byte> serverCertHash)
	{
		byte[] pinKey = SHA256.HashData(Encoding.UTF8.GetBytes(pin));
		byte[] prefix = "DeskLink/Auth/v1"u8.ToArray();

		byte[] data = new byte[prefix.Length + challenge.Length + serverCertHash.Length];
		prefix.CopyTo(data, 0);
		challenge.CopyTo(data.AsSpan(prefix.Length));
		serverCertHash.CopyTo(data.AsSpan(prefix.Length + challenge.Length));

		byte[] result = HMACSHA256.HashData(pinKey, data);
		CryptographicOperations.ZeroMemory(pinKey);
		return result;
	}

	public static string FormatFingerprint(string fingerprint)
	{
		string normalized = NormalizeFingerprint(fingerprint);
		return string.Join(":", normalized.Chunk(2).Select(chars => new string(chars)));
	}

	public static string GetDisplayableFingerprint(byte[] hash)
	{
		return Convert
			.ToHexString(hash)
			.Chunk(2)
			.Select(x => new string(x))
			.Aggregate((current, next) => $"{current}:{next}");
	}

	public static string GetCertificateFingerprint(X509Certificate certificate)
	{
		byte[] hash = SHA256.HashData(certificate.GetRawCertData());
		return NormalizeFingerprint(GetDisplayableFingerprint(hash));
	}

	// strip everything that isn't a hex digit and uppercase it, so comparisons don't depend on formatting
	private static string NormalizeFingerprint(string fingerprint)
	{
		return new string(
			fingerprint
				.Where(Uri.IsHexDigit)
				.Select(char.ToUpperInvariant)
				.ToArray()
		);
	}

	// one file per host, named by the hash of the host string so weird hostnames don't break the filesystem
	private static string GetPinFilePath(string host)
	{
		string directory = Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"DeskLink",
			"PinnedHosts"
		);

		Directory.CreateDirectory(directory);

		byte[] hostHash = SHA256.HashData(Encoding.UTF8.GetBytes(host));
		string fileName = Convert.ToHexString(hostHash) + ".fingerprint";
		return Path.Combine(directory, fileName);
	}

	public static string? LoadPinnedFingerprint(string host)
	{
		string path = GetPinFilePath(host);

		if (!File.Exists(path))
			return null;

		string value = File.ReadAllText(path);

		if (string.IsNullOrWhiteSpace(value))
			return null;

		return NormalizeFingerprint(value);
	}

	public static void SavePinnedFingerprint(string host, string fingerprint)
	{
		if (string.IsNullOrEmpty(fingerprint))
			return;

		string path = GetPinFilePath(host);
		File.WriteAllText(path, NormalizeFingerprint(fingerprint));
	}
}
