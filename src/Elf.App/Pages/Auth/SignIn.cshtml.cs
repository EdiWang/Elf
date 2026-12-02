using Elf.App.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;

namespace Elf.App.Pages.Auth;

[AllowAnonymous]
[EnableRateLimiting(ElfRateLimitPolicies.Auth)]
public class SignInModel(
    IOptions<AuthenticationSettings> authSettings,
    ILocalAccountStore localAccountStore,
    ILocalAccountPasswordService passwordService,
    OidcProviderStore providers,
    OidcProtocol protocol,
    ILogger<SignInModel> logger) : PageModel
{
    private readonly AuthenticationSettings _authenticationSettings = authSettings.Value;

    [BindProperty]
    [Required]
    [Display(Name = "Username")]
    [MinLength(2)]
    [MaxLength(64)]
    public string Username { get; set; }

    [BindProperty]
    [Required]
    [Display(Name = "Password")]
    [DataType(DataType.Password)]
    [MinLength(8)]
    [MaxLength(128)]
    public string Password { get; set; }

    public string OidcProviderName { get; private set; }
    public bool OidcFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(bool oidcFailed = false)
    {
        OidcFailed = oidcFailed;
        if (!oidcFailed) await SignOutLocalCookiesAsync();
        return await LoadPageAsync();
    }

    public async Task<IActionResult> OnPostOidcAsync()
    {
        if (User.Identity?.IsAuthenticated == true) return RedirectToPage("/Index");
        return await protocol.StartSignInAsync(HttpContext)
            ? new EmptyResult()
            : RedirectToPage("/Auth/SignIn", new { oidcFailed = true });
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (string.IsNullOrWhiteSpace(Request.Headers.UserAgent.ToString()))
        {
            return Unauthorized();
        }

        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return await LoadPageAsync();
        }

        var account = await localAccountStore.GetOrCreateAsync(HttpContext.RequestAborted);
        if (account is null)
        {
            logger.LogWarning("Local account sign-in failed because the account is not initialized.");
            ModelState.AddModelError(string.Empty, "Local account is not initialized.");
            return await LoadPageAsync();
        }

        if (!string.Equals(account.Username, Username?.Trim(), StringComparison.Ordinal) ||
            !passwordService.VerifyPassword(account, Password))
        {
            logger.LogWarning("Login failed for local account '{Username}'", Username);
            ModelState.AddModelError(string.Empty, "Invalid login attempt.");
            return await LoadPageAsync();
        }

        if (!_authenticationSettings.Totp.Enabled)
        {
            await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountSetup);
            await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountTwoFactor);
            await SignInAdminAsync(account);
            return RedirectToPage("/Index");
        }

        if (!account.IsTotpConfigured)
        {
            await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountTwoFactor);
            await SignInPendingAsync(account, ElfAuthSchemes.LocalAccountSetup);
            return RedirectToPage("/Auth/SetupAuthenticator");
        }

        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountSetup);
        await SignInPendingAsync(account, ElfAuthSchemes.LocalAccountTwoFactor);
        return RedirectToPage("/Auth/VerifyAuthenticator");
    }

    private async Task<IActionResult> LoadPageAsync()
    {
        if (Request.IsHttps)
            OidcProviderName = (await providers.ReadSignInBindingAsync(HttpContext.RequestAborted))?.DisplayName;
        return Page();
    }

    private async Task SignOutLocalCookiesAsync()
    {
        await HttpContext.SignOutAsync(ElfAuthSchemes.Local);
        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountSetup);
        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountTwoFactor);
    }

    private async Task SignInPendingAsync(LocalAccountSettings account, string scheme)
    {
        var principal = LocalAccountPrincipalFactory.CreatePendingSession(account, scheme);
        await HttpContext.SignInAsync(scheme, principal);
    }

    private async Task SignInAdminAsync(LocalAccountSettings account)
    {
        var principal = LocalAccountPrincipalFactory.CreateSession(account);
        await HttpContext.SignInAsync(ElfAuthSchemes.Local, principal);
    }
}
