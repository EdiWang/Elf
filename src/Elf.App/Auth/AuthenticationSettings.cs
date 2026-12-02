namespace Elf.App.Auth;

public class AuthenticationSettings
{
    public LocalAuthenticationSettings Local { get; set; } = new();

    public TotpAuthenticationSettings Totp { get; set; } = new();
}

public class LocalAuthenticationSettings
{
    public string BootstrapUsername { get; set; } = "admin";

    public string BootstrapPassword { get; set; } = string.Empty;
}

public class TotpAuthenticationSettings
{
    public bool Enabled { get; set; } = true;

    public string Issuer { get; set; } = "Elf";
}
