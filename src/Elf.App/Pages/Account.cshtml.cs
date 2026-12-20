#nullable enable
using Elf.App.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Elf.App.Pages;

[Authorize(Policy = ElfAuthorizationPolicies.Admin)]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class AccountModel(
    ILocalAccountStore accounts,
    IOptions<AuthenticationSettings> authentication,
    OidcProviderStore providers) : PageModel
{
    public string Username { get; private set; } = string.Empty;
    public bool TotpEnabled => authentication.Value.Totp.Enabled;
    public bool TotpConfigured { get; private set; }
    public OidcProviderSettings? Provider { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null || !OidcBindingFlow.HasSession(User, account))
            return NotFound();

        Username = account.Username;
        TotpConfigured = account.IsTotpConfigured;
        Provider = await providers.ReadAsync(account.Id, ct);
        return Page();
    }
}
