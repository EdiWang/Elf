#nullable enable
using Elf.App.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;

namespace Elf.App.Pages;

public enum OidcSettingsStep
{
    Configure,
    Bind,
    Review,
    Manage
}

[Authorize(Policy = ElfAuthorizationPolicies.Admin)]
[EnableRateLimiting(ElfRateLimitPolicies.Auth)]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AccountOidcModel(
    ILocalAccountStore accounts,
    ILocalAccountPasswordService passwords,
    ILocalAccountTotpService totp,
    IOptions<AuthenticationSettings> authentication,
    OidcProviderStore store,
    OidcBindingFlow flow,
    OidcProtocol protocol,
    ILogger<AccountOidcModel> logger) : PageModel
{
    private bool _editProvider;

    [BindProperty] public Guid? Revision { get; set; }
    [BindProperty] public Guid? AttemptId { get; set; }
    [BindProperty] public string? DisplayName { get; set; }
    [BindProperty] public string? Authority { get; set; }
    [BindProperty] public string? ClientId { get; set; }
    [BindProperty] public string? ClientSecret { get; set; }
    [BindProperty] public string? CurrentPassword { get; set; }
    [BindProperty] public string? AuthenticatorCode { get; set; }
    [BindProperty] public bool ConfirmDelete { get; set; }

    public OidcProviderSettings? Settings { get; private set; }
    public OidcBindingIdentity? PendingIdentity { get; private set; }
    public bool CanManage { get; private set; }
    public bool RequireTotp { get; private set; }
    public bool IsTotpConfigured { get; private set; }
    public string? RequestedAction { get; private set; }
    public OidcSettingsStep Step => PendingIdentity is not null ? OidcSettingsStep.Review
        : Settings is null || (_editProvider && AttemptId is null) ? OidcSettingsStep.Configure
        : !Settings.IsBound ? OidcSettingsStep.Bind
        : OidcSettingsStep.Manage;
    public string CallbackUrl => UriHelper.BuildAbsolute("https", Request.Host, Request.PathBase, OidcBindingFlow.CallbackPath);
    private CancellationToken Ct => HttpContext.RequestAborted;

    public async Task OnGetAsync(bool bindingFailed = false, bool editProvider = false)
    {
        _editProvider = editProvider;
        if (bindingFailed)
            ModelState.AddModelError(string.Empty, "The binding could not be completed. Check the provider settings and try again.");

        await LoadAsync();
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        _editProvider = true;
        var account = await GetManagedAccountAsync();
        if (account is null) return await ShowErrorAsync();

        var settings = await store.ReadAsync(account.Id, Ct);
        if (!ModelState.IsValid || settings?.Revision != Revision)
            return await ShowErrorAsync("The provider settings changed. Review the current settings and try again.");

        if (settings is { IsBound: true } && !VerifyProof(account)) return await ShowErrorAsync();

        return await ApplyChangeAsync(() => store.SaveAsync(account.Id, Revision, DisplayName, Authority, ClientId, ClientSecret, Ct));
    }

    public async Task<IActionResult> OnPostBindAsync()
    {
        var account = await VerifyAsync();
        if (account is null) return await ShowErrorAsync();

        var settings = await store.ReadAsync(account.Id, Ct);
        if (settings is not { IsBound: false } || settings.Revision != Revision)
            return await ShowErrorAsync("The provider settings changed. Review the current settings and try again.");

        if (!Request.IsHttps)
            return await ShowErrorAsync("Open Elf over HTTPS to bind an external account.");

        return await protocol.StartBindingAsync(HttpContext, account, settings.Revision)
            ? new EmptyResult()
            : await ShowErrorAsync("The provider could not start binding. Check its settings and client secret, then try again.");
    }

    public async Task<IActionResult> OnPostConfirmAsync()
    {
        var account = await accounts.GetAsync(Ct);
        var attempt = account is not null ? flow.Read(User, account) : null;
        if (!ModelState.IsValid || attempt?.Identity is not { } identity || attempt.Id != AttemptId ||
            attempt.ProviderRevision != Revision || !flow.Clear(attempt))
        {
            return await ShowErrorAsync("The binding request expired or changed. Start binding again.");
        }

        return await ApplyChangeAsync(() => store.BindAsync(
            attempt.AccountId, attempt.ProviderRevision, identity.Issuer, identity.Subject, identity.Label, Ct));
    }

    public async Task<IActionResult> OnPostCancelAsync()
    {
        var account = await accounts.GetAsync(Ct);
        var attempt = account is not null ? flow.Read(User, account) : null;
        if (attempt is not null && attempt.Id == AttemptId) flow.Clear(attempt);
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostUnbindAsync()
    {
        RequestedAction = "Unbind";
        return Revision is { } revision
            ? ChangeAsync(account => store.UnbindAsync(account.Id, revision, Ct), allowAuthenticatorOnly: true)
            : ShowErrorAsync("Review the current settings and try again.");
    }

    public Task<IActionResult> OnPostDeleteAsync()
    {
        RequestedAction = "Delete";
        return ConfirmDelete && Revision is { } revision
            ? ChangeAsync(account => store.DeleteAsync(account.Id, revision, Ct), allowAuthenticatorOnly: true)
            : ShowErrorAsync("Confirm deletion before removing the provider.");
    }

    private async Task<IActionResult> ChangeAsync(Func<LocalAccountSettings, Task> change, bool allowAuthenticatorOnly = false)
    {
        var account = await VerifyAsync(allowAuthenticatorOnly);
        if (account is null) return await ShowErrorAsync();

        return await ApplyChangeAsync(() => change(account));
    }

    private async Task<IActionResult> ApplyChangeAsync(Func<Task> change)
    {
        try
        {
            await change();
            flow.Cancel(User);
            return RedirectToPage();
        }
        catch (ValidationException exception)
        {
            return await ShowErrorAsync(exception.Message);
        }
        catch (Exception exception) when (exception is DbUpdateException or CryptographicException)
        {
            logger.LogWarning("The OIDC settings change could not be saved ({ErrorType}).", exception.GetType().Name);
            return await ShowErrorAsync("The change could not be saved. Review the current settings and try again.");
        }
    }

    private async Task<LocalAccountSettings?> GetManagedAccountAsync()
    {
        var account = await accounts.GetAsync(Ct);
        if (account is not null && OidcBindingFlow.HasSession(User, account)) return account;

        ModelState.AddModelError(string.Empty, "Sign in again to manage your provider.");
        return null;
    }

    private async Task<LocalAccountSettings?> VerifyAsync(bool allowAuthenticatorOnly = false)
    {
        var account = await GetManagedAccountAsync();
        return account is not null && VerifyProof(account, allowAuthenticatorOnly) ? account : null;
    }

    private bool VerifyProof(LocalAccountSettings account, bool allowAuthenticatorOnly = false)
    {
        var requirePassword = !allowAuthenticatorOnly || !account.IsTotpConfigured;
        var requireAuthenticator = allowAuthenticatorOnly ? account.IsTotpConfigured : NeedsTotp(account);
        var verified = ModelState.IsValid &&
            (!requirePassword || CurrentPassword is { Length: >= 8 and <= 128 } && passwords.VerifyPassword(account, CurrentPassword)) &&
            (!requireAuthenticator || account.IsTotpConfigured && AuthenticatorCode is { Length: <= 16 } &&
                totp.VerifyCode(account.TotpSecret, AuthenticatorCode));
        if (verified) return true;

        ModelState.Clear();
        var message = !allowAuthenticatorOnly
            ? "Verify your local password and applicable authenticator code."
            : requirePassword ? "Enter your current local password." : "Enter a valid authenticator code.";
        ModelState.AddModelError(string.Empty, message);
        return false;
    }

    private async Task<IActionResult> ShowErrorAsync(string? message = null)
    {
        if (message is not null)
        {
            ModelState.Clear();
            ModelState.AddModelError(string.Empty, message);
        }
        ClientSecret = CurrentPassword = AuthenticatorCode = null;
        await LoadAsync();
        return Page();
    }

    private async Task LoadAsync()
    {
        AttemptId = null;
        var account = await accounts.GetAsync(Ct);
        CanManage = account is not null && OidcBindingFlow.HasSession(User, account);
        if (!CanManage) return;

        RequireTotp = NeedsTotp(account!);
        IsTotpConfigured = account!.IsTotpConfigured;
        Settings = await store.ReadAsync(account!.Id, Ct);
        var attempt = flow.Read(User, account);
        if (Settings is { IsBound: false } && attempt is not null && Settings.Revision == attempt.ProviderRevision)
        {
            AttemptId = attempt.Id;
            PendingIdentity = attempt.Identity;
        }
    }

    private bool NeedsTotp(LocalAccountSettings account) => authentication.Value.Totp.Enabled || account.IsTotpConfigured;
}
