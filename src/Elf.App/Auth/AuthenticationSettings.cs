namespace Elf.App.Auth;

public class AuthenticationSettings
{
    public TotpAuthenticationSettings Totp { get; set; } = new();
}

public class TotpAuthenticationSettings
{
    public bool Enabled { get; set; } = true;

    public string Issuer { get; set; } = "Elf";
}
