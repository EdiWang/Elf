using System.Security.Claims;

namespace Elf.App.Auth;

public static class LocalAccountPrincipalFactory
{
    internal const string SessionClaim = "elf:session";

    internal static ClaimsPrincipal CreateSession(LocalAccountSettings account)
    {
        var principal = Create(account.Username, ElfAuthSchemes.Local);
        var identity = (ClaimsIdentity)principal.Identity!;
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()));
        identity.AddClaim(new Claim(SessionClaim, Guid.NewGuid().ToString()));
        return principal;
    }

    public static ClaimsPrincipal Create(string username, string authenticationType)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, username),
            new(ClaimTypes.Role, "Administrator")
        };

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }
}
