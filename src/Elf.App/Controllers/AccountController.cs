using Elf.App.Auth;
using Elf.App.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Elf.App.Controllers;

[ApiController]
[Authorize(Policy = ElfAuthorizationPolicies.Admin)]
[Route("api/account")]
public class AccountController(
    ILocalAccountStore localAccountStore,
    ILocalAccountPasswordService passwordService,
    ILogger<AccountController> logger) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<LocalAccountProfile>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var account = await localAccountStore.GetAsync(ct);
        if (account is null || !OidcBindingFlow.HasSession(User, account))
            return NotFound("Local account is not initialized.");

        return Ok(new LocalAccountProfile
        {
            Username = account.Username,
            IsTotpConfigured = account.IsTotpConfigured
        });
    }

    [HttpPut]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(UpdateLocalAccountRequest request, CancellationToken ct)
    {
        var account = await localAccountStore.GetAsync(ct);
        if (account is null || !OidcBindingFlow.HasSession(User, account))
            return NotFound("Local account is not initialized.");

        if (!passwordService.VerifyPassword(account, request.CurrentPassword))
        {
            logger.LogWarning("Local account update rejected because current password verification failed.");
            return BadRequest("Current password is invalid.");
        }

        account.Username = request.Username.Trim();
        if (!string.IsNullOrWhiteSpace(request.NewPassword))
        {
            account.PasswordHash = passwordService.HashPassword(account, request.NewPassword);
        }

        await localAccountStore.SaveAsync(account, ct);
        await SignInLocalAccountAsync(account);

        logger.LogInformation("Local account settings updated for '{Username}'.", account.Username);
        return NoContent();
    }

    [HttpPost("reset-authenticator")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResetAuthenticator(ResetLocalAuthenticatorRequest request, CancellationToken ct)
    {
        var account = await localAccountStore.GetAsync(ct);
        if (account is null || !OidcBindingFlow.HasSession(User, account))
            return NotFound("Local account is not initialized.");

        if (!passwordService.VerifyPassword(account, request.CurrentPassword))
        {
            logger.LogWarning("Local account authenticator reset rejected because current password verification failed.");
            return BadRequest("Current password is invalid.");
        }

        account.TotpSecret = string.Empty;
        account.IsTotpEnabled = false;
        await localAccountStore.SaveAsync(account, ct);

        await SignOutLocalCookiesAsync();

        logger.LogInformation("Local account authenticator was reset for '{Username}'.", account.Username);
        return NoContent();
    }

    private async Task SignInLocalAccountAsync(LocalAccountSettings account)
    {
        var principal = LocalAccountPrincipalFactory.CreateSession(account,
            LocalAccountPrincipalFactory.ReadOidcSessionRevision(User));
        await HttpContext.SignInAsync(ElfAuthSchemes.Local, principal);
    }

    private async Task SignOutLocalCookiesAsync()
    {
        await HttpContext.SignOutAsync(ElfAuthSchemes.Local);
        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountSetup);
        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountTwoFactor);
    }
}
