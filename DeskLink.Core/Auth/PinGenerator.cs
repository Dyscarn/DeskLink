namespace DeskLink.Core;

using System.Security.Cryptography;

public static class PinGenerator
{
	public static string Generate()
	{
		return RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8");
	}
}
