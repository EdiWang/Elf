namespace Elf.Shared.Tests;

public class ShortGuidTokenGeneratorTests
{
    [Fact]
    public void GenerateToken_ProducesLowercaseGuidPrefixes()
    {
        var tokens = new HashSet<string>();
        for (var i = 0; i < 1000; i++)
        {
            var token = ShortGuidTokenGenerator.GenerateToken();
            Assert.Matches("^[0-9a-f]{8}$", token);
            Assert.True(ShortGuidTokenGenerator.IsValidToken(token));
            tokens.Add(token);
        }

        Assert.True(tokens.Count > 990);
    }

    [Theory]
    [InlineData("12345678")]
    [InlineData("abcdef12")]
    [InlineData("abc123ef")]
    [InlineData("12ab34cd")]
    [InlineData("a1b2c3d4")]
    [InlineData("ffffffff")]
    public void IsValidToken_AcceptsLowercaseHex(string token) =>
        Assert.True(ShortGuidTokenGenerator.IsValidToken(token));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("123456789012345")]
    [InlineData("ABCDEF12")]
    [InlineData("AbCdEf12")]
    [InlineData("abcdefgh")]
    [InlineData("!@#$%^&*")]
    [InlineData("        ")]
    [InlineData("１２３４５６７８")]
    [InlineData("abc1234١")]
    public void IsValidToken_RejectsInvalidInput(string token) =>
        Assert.False(ShortGuidTokenGenerator.IsValidToken(token));
}
