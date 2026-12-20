using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Elf.App.Auth;

internal sealed class LocalAccountCookieEvents(
    ILocalAccountStore accounts, OidcProviderStore providers, OidcBindingFlow flow) : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        // Browsers also send the root cookie on public requests. Skip account lookups there.
        if (Program.IsPublicRequest(context.HttpContext))
        {
            context.RejectPrincipal();
            return;
        }

        var ct = context.HttpContext.RequestAborted;
        var principal = context.Principal;
        var account = await accounts.GetAsync(ct);
        if (account is not null && OidcBindingFlow.HasSession(principal, account) &&
            (!principal.HasClaim(claim => claim.Type == LocalAccountPrincipalFactory.OidcSessionRevisionClaim) ||
             (LocalAccountPrincipalFactory.ReadOidcSessionRevision(principal) is { } revision &&
              await providers.HasSessionRevisionAsync(account.Id, revision, ct))))
        {
            return;
        }

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(context.Scheme.Name);
    }

    public override Task SigningOut(CookieSigningOutContext context)
    {
        flow.Cancel(context.HttpContext.User);
        return Task.CompletedTask;
    }
}
