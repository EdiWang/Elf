namespace Elf.Shared;

public static class ShortGuidTokenGenerator
{
    private const int Length = 8;

    public static string GenerateToken() => Guid.NewGuid().ToString("N")[..Length];

    public static bool IsValidToken(string token) =>
        token is { Length: Length } && token.All(char.IsAsciiHexDigitLower);
}
