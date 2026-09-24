namespace DeskLink.Core;

using System.Security.Cryptography;

public static class PinGenerator
{
	public static string Generate()
	{
		return RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString();
	}
}
