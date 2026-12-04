#nullable enable
using Elf.App.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;

namespace Elf.App.Pages.Auth;

[AllowAnonymous]
[AllowDuringAccountSetup]
[EnableRateLimiting(ElfRateLimitPolicies.Auth)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class SetupAccountModel(
    LocalAccountSetupService setup,
    LocalAccountStore accounts,
    ILocalAccountTotpService totp,
    IOptions<AuthenticationSettings> options) : PageModel
{
    private const string PendingClaim = "elf:pending-initial-account";
    private CancellationToken CancellationToken => HttpContext.RequestAborted;

    [BindProperty]
    [FromForm]
    public string? Username { get; set; }

    public string? SetupKey { get; private set; }
    public string? QrCodeImageUri { get; private set; }
    public bool IsVerifying => SetupKey is not null;

    public async Task<IActionResult> OnGetAsync()
    {
        var state = await accounts.ReadSetupStateAsync(CancellationToken);
        if (state.IsComplete)
        {
            await ClearPendingAsync();
            return RedirectToPage("/Index");
        }

        if (await ReadPendingAsync() is { } pending)
        {
            if (pending.ExpectedAccountId == state.AccountId)
                DisplayAuthenticator(pending);
            else
                await ClearPendingAsync();
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync([FromForm] string? password, [FromForm] string? confirmPassword)
    {
        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            return Reject("Passwords must match.");

        try
        {
            var pending = await setup.PrepareAsync(Username, password, CancellationToken);
            if (!pending.RequiresTotp)
                return await FinishAsync(await setup.CompleteAsync(pending, null, CancellationToken));

            var identity = new ClaimsIdentity([new Claim(PendingClaim, JsonSerializer.Serialize(pending))],
                ElfAuthSchemes.InitialAccountSetup);
            await HttpContext.SignInAsync(ElfAuthSchemes.InitialAccountSetup, new ClaimsPrincipal(identity),
                new AuthenticationProperties { ExpiresUtc = pending.ExpiresAt, AllowRefresh = false });
            return RedirectToPage("/Auth/SetupAccount");
        }
        catch (ValidationException ex)
        {
            return Reject(ex.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await HandleConflictAsync();
        }
    }

    public async Task<IActionResult> OnPostVerifyAsync([FromForm] string? authenticatorCode)
    {
        var pending = await ReadPendingAsync();
        if (pending is null)
            return Reject("Account setup has expired. Start again.");

        try
        {
            return await FinishAsync(await setup.CompleteAsync(pending, authenticatorCode, CancellationToken));
        }
        catch (ValidationException ex)
        {
            if (setup.IsCurrent(pending))
                DisplayAuthenticator(pending);
            else
                await ClearPendingAsync();
            return Reject(ex.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await HandleConflictAsync();
        }
    }

    public async Task<IActionResult> OnPostRestartAsync()
    {
        await ClearPendingAsync();
        return RedirectToPage("/Auth/SetupAccount");
    }

    private async Task<PendingLocalAccountSetup?> ReadPendingAsync()
    {
        var ticket = await HttpContext.AuthenticateAsync(ElfAuthSchemes.InitialAccountSetup);
        if (!ticket.Succeeded || ticket.Principal?.FindFirstValue(PendingClaim) is not { } value)
            return null;

        try
        {
            var pending = JsonSerializer.Deserialize<PendingLocalAccountSetup>(value);
            if (pending is { RequiresTotp: true } && setup.IsCurrent(pending))
                return pending;
        }
        catch (JsonException)
        {
            // Invalid tickets are discarded and setup can start again.
        }
        await ClearPendingAsync();
        return null;
    }

    private void DisplayAuthenticator(PendingLocalAccountSetup pending)
    {
        SetupKey = pending.TotpSecret!;
        var uri = totp.BuildAuthenticatorUri(options.Value.Totp.Issuer, pending.Username, SetupKey);
        QrCodeImageUri = AuthenticatorQrCode.Create(uri);
    }

    private async Task<IActionResult> FinishAsync(LocalAccountSettings account)
    {
        await ClearPendingAsync();
        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountSetup);
        await HttpContext.SignOutAsync(ElfAuthSchemes.LocalAccountTwoFactor);
        await HttpContext.SignInAsync(ElfAuthSchemes.Local, LocalAccountPrincipalFactory.CreateSession(account));
        return RedirectToPage("/Index");
    }

    private async Task<IActionResult> HandleConflictAsync()
    {
        await ClearPendingAsync();
        return (await accounts.ReadSetupStateAsync(CancellationToken)).IsComplete
            ? RedirectToPage("/Index")
            : Reject("Account setup changed. Start again.", StatusCodes.Status409Conflict);
    }

    private Task ClearPendingAsync() => HttpContext.SignOutAsync(ElfAuthSchemes.InitialAccountSetup);

    private PageResult Reject(string message, int statusCode = StatusCodes.Status400BadRequest)
    {
        ModelState.AddModelError(string.Empty, message);
        Response.StatusCode = statusCode;
        return Page();
    }
}
