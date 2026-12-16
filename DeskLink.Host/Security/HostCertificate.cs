using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeskLink.Host.Security;

public static class HostCertificate
{
	private const string CertificateName = "DeskLink Host";
	
	private static readonly string AppDirectory =
		Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"DeskLink"
		);
	
	private static readonly string ThumbprintFile =
		Path.Combine(AppDirectory, "host-certificate.txt");
	
	// reuse the cert from last time so the fingerprint doesn't change, otherwise the viewer has to re-pair on every launch
	public static X509Certificate2 GetOrCreate()
	{
		Directory.CreateDirectory(AppDirectory);

		if (File.Exists(ThumbprintFile))
		{
			string? thumbprint = File.ReadAllText(ThumbprintFile)
				.Trim()
				.Replace(" ", "")
				.Replace(":", "");

			if (!string.IsNullOrWhiteSpace(thumbprint))
			{
				X509Certificate2? existing = FindCertificate(thumbprint);
				
				if(existing != null &&
					existing.HasPrivateKey &&
					DateTime.UtcNow >= existing.NotBefore.ToUniversalTime() &&
					DateTime.UtcNow <= existing.NotAfter.ToUniversalTime())
					return existing;
				
				existing?.Dispose();
			}
		}
		
		return CreateAndStore();
	}
	
	private static X509Certificate2? FindCertificate(string thumbprint)
	{
		using X509Store store = new(StoreName.My, StoreLocation.CurrentUser);
		
		store.Open(OpenFlags.ReadOnly);
		
		X509Certificate2Collection certificates = store.Certificates.Find(
			X509FindType.FindByThumbprint,
			thumbprint,
			validOnly: false
		);
		
		foreach (X509Certificate2 certificate in certificates)
		{
			Console.WriteLine($"Subject: {certificate.Subject}");
			Console.WriteLine($"Thumbprint: {certificate.Thumbprint}");
			Console.WriteLine($"HasPrivateKey: {certificate.HasPrivateKey}");

			// just logging here, the real lookup happens in the loop below
		}
		
		foreach(X509Certificate2 certificate in certificates)
		{
			if(certificate.HasPrivateKey && certificate.Subject.Contains(CertificateName, StringComparison.OrdinalIgnoreCase))
				return certificate;
			
			certificate.Dispose();
		}
		
		return null;
	}
	
	private static X509Certificate2 CreateAndStore()
	{
		using RSA rsa = RSA.Create(3072);
		
		CertificateRequest request = new(
			$"CN={CertificateName}",
			rsa,
			HashAlgorithmName.SHA256,
			RSASignaturePadding.Pkcs1
		);
		
		request.CertificateExtensions.Add(
			new X509BasicConstraintsExtension(
				certificateAuthority: false,
				hasPathLengthConstraint: false,
				pathLengthConstraint: 0,
				critical: true
			)
		);
		request.CertificateExtensions.Add(
			new X509KeyUsageExtension(
				X509KeyUsageFlags.DigitalSignature |
				X509KeyUsageFlags.KeyEncipherment,
				critical: true
			)
		);
		request.CertificateExtensions.Add(
			new X509EnhancedKeyUsageExtension(
				new OidCollection
				{
					new Oid("1.3.6.1.5.5.7.3.1")
				},
				critical: true
			)
		);
		
		// subject alternative names let the cert be valid for the machine name and every local ip
		SubjectAlternativeNameBuilder san = new();
		
		san.AddDnsName(Environment.MachineName);
		
		foreach(IPAddress ip in GetLocalAddresses())
			san.AddIpAddress(ip);
		
		request.CertificateExtensions.Add(san.Build());
		
		using X509Certificate2 certificate = request.CreateSelfSigned(
			DateTimeOffset.UtcNow.AddMinutes(-5),
			DateTimeOffset.UtcNow.AddYears(5)
		);
		Console.WriteLine($"Created HasPrivateKey: {certificate.HasPrivateKey}");
		// certificate.FriendlyName = CertificateName;
		
		// export and reload so the private key gets persisted to the windows store instead of just living in memory
		byte[] pfxBytes = certificate.Export(X509ContentType.Pkcs12);
		using X509Certificate2 finalCertificate = X509CertificateLoader.LoadPkcs12(pfxBytes, "", X509KeyStorageFlags.PersistKeySet);
		Console.WriteLine($"Created certificate with persistent key: {finalCertificate.HasPrivateKey}");
		
		using X509Store store = new(StoreName.My, StoreLocation.CurrentUser);
		
		store.Open(OpenFlags.ReadWrite);
		store.Add(finalCertificate);
		
		foreach (X509Certificate2 cert in store.Certificates)
		{
			if (cert.Thumbprint == certificate.Thumbprint)
			{
				Console.WriteLine($"Found immediately: {cert.HasPrivateKey}");
			}
		}
		
		File.WriteAllText(ThumbprintFile, certificate.Thumbprint!);
		
		X509Certificate2? stored = FindCertificate(certificate.Thumbprint!);
		
		if(stored == null)
			throw new CryptographicException("The DeskLink certificate was created but could not be loaded from the Windows Certificate store.");
		
		return stored;
	}
	
	public static string GetFingerprint(X509Certificate2 certificate)
	{
		byte[] hash = SHA256.HashData(certificate.RawData);
		return FormatFingerprint(hash);
	}
	
	public static string FormatFingerprint(ReadOnlySpan<byte> hash)
	{
		return Convert
			.ToHexString(hash)
			.Chunk(2)
			.Select(x => new string(x))
			.Aggregate((current, next) => $"{current}:{next}");
	}
	
	private static IEnumerable<IPAddress> GetLocalAddresses()
	{
		foreach(NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
		{
			if(networkInterface.OperationalStatus != OperationalStatus.Up ||
				networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
				continue;
			
			IPInterfaceProperties properties = networkInterface.GetIPProperties();
			
			foreach(UnicastIPAddressInformation address in properties.UnicastAddresses)
			{
				IPAddress ip = address.Address;
				if(ip.AddressFamily == AddressFamily.InterNetwork)
					yield return ip;
			}
		}
	}
}
