using System.Security.Claims;

namespace Elf.App.Auth;

public static class LocalAccountPrincipalFactory
{
    internal const string SessionClaim = "elf:session";
    internal const string OidcSessionRevisionClaim = "elf:oidc-session-revision";

    internal static ClaimsPrincipal CreateSession(LocalAccountSettings account, Guid? oidcSessionRevision = null)
    {
        var identity = CreateIdentity(account, ElfAuthSchemes.Local);
        identity.AddClaim(new Claim(ClaimTypes.Role, "Administrator"));
        identity.AddClaim(new Claim(SessionClaim, Guid.NewGuid().ToString()));
        if (oidcSessionRevision is { } revision)
            identity.AddClaim(new Claim(OidcSessionRevisionClaim, revision.ToString()));
        return new ClaimsPrincipal(identity);
    }

    internal static ClaimsPrincipal CreatePendingSession(LocalAccountSettings account, string scheme) =>
        new(CreateIdentity(account, scheme));

    internal static bool MatchesAccount(ClaimsPrincipal principal, LocalAccountSettings account, string scheme) =>
        account.Id != Guid.Empty && principal.Identity?.AuthenticationType == scheme &&
        principal.FindFirstValue(ClaimTypes.NameIdentifier) == account.Id.ToString();

    internal static Guid? ReadOidcSessionRevision(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(OidcSessionRevisionClaim), out var revision) && revision != Guid.Empty
            ? revision
            : null;

    private static ClaimsIdentity CreateIdentity(LocalAccountSettings account, string scheme) =>
        new([new(ClaimTypes.Name, account.Username), new(ClaimTypes.NameIdentifier, account.Id.ToString())], scheme);
}
