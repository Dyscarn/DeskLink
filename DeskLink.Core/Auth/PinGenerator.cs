using System.Security.Cryptography;

namespace DeskLink.Core;

public static class PinGenerator
{
	// 8 digit zero padded pin. only 100 million possibilities, but the attempt limit makes it survivable
	public static string Generate()
	{
		return RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8");
	}
}
