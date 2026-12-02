using Elf.App.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using System.ComponentModel.DataAnnotations;

namespace Elf.App.Pages.Auth;

[Authorize(AuthenticationSchemes = ElfAuthSchemes.LocalAccountTwoFactor)]
[EnableRateLimiting(ElfRateLimitPolicies.Auth)]
public class VerifyAuthenticatorModel(
    ILocalAccountStore localAccountStore,
    ILocalAccountTotpService totpService,
    ILogger<VerifyAuthenticatorModel> logger) : PageModel
{
    [BindProperty]
    [Required]
    [Display(Name = "Authenticator code")]
    [StringLength(6, MinimumLength = 6)]
    [RegularExpression("[0-9]{6}")]
    public string AuthenticatorCode { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var account = await localAccountStore.GetAsync(HttpContext.RequestAborted);
        if (account is null || !account.IsTotpConfigured ||
            !LocalAccountPrincipalFactory.MatchesAccount(User, account, ElfAuthSchemes.LocalAccountTwoFactor))
        {
            return RedirectToPage("/Auth/SignIn");
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var account = await localAccountStore.GetAsync(HttpContext.RequestAborted);
        if (account is null || !account.IsTotpConfigured ||
            !LocalAccountPrincipalFactory.MatchesAccount(User, account, ElfAuthSchemes.LocalAccountTwoFactor))
        {
            return RedirectToPage("/Auth/SignIn");
        }

        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        if (!totpService.VerifyCode(account.TotpSecret, AuthenticatorCode))
        {
            ModelState.AddModelError(nameof(AuthenticatorCode), "Invalid authenticator code.");
            return Page();
        }

        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountTwoFactor);
        await SignInAdminAsync(account);

        logger.LogInformation("Authentication success for local account '{Username}'", account.Username);

        return RedirectToPage("/Index");
    }

    private async Task SignInAdminAsync(LocalAccountSettings account)
    {
        var principal = LocalAccountPrincipalFactory.CreateSession(account);
        await HttpContext.SignInAsync(ElfAuthSchemes.Local, principal);
    }
}
