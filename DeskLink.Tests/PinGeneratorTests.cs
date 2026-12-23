using DeskLink.Core;

namespace DeskLink.Tests;

public sealed class PinGeneratorTests
{
	[Fact]
	public void Generate_ReturnsEightDigitNumericPin()
	{
		for (int i = 0; i < 100; i++)
		{
			string pin = PinGenerator.Generate();

			Assert.Equal(8, pin.Length);
			Assert.All(pin, character => Assert.InRange(character, '0', '9'));
		}
	}
}
