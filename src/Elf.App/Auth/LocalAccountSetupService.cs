#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;

namespace Elf.App.Auth;

public sealed class LocalAccountSetupService(
    LocalAccountStore accounts,
    ILocalAccountPasswordService passwords,
    ILocalAccountTotpService totp,
    IOptions<AuthenticationSettings> options,
    TimeProvider clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    internal async Task<PendingLocalAccountSetup> PrepareAsync(
        string? username, string? password, CancellationToken ct = default)
    {
        username = username?.Trim();
        if (username is not { Length: >= 2 and <= 64 })
            throw new ValidationException("Enter a username between 2 and 64 characters.");
        if (string.IsNullOrWhiteSpace(password) || password.Length is < 8 or > 128)
            throw new ValidationException("Enter a password between 8 and 128 characters.");

        var state = await accounts.ReadSetupStateAsync(ct);
        if (state.IsComplete)
            throw new DbUpdateConcurrencyException("The administrator account has already been set up.");

        var account = new LocalAccountSettings { Username = username };
        return new PendingLocalAccountSetup
        {
            ExpectedAccountId = state.AccountId,
            Username = username,
            PasswordHash = passwords.HashPassword(account, password),
            TotpSecret = options.Value.Totp.Enabled ? totp.GenerateSecret() : null,
            ExpiresAt = clock.GetUtcNow().Add(Lifetime)
        };
    }

    internal Task<LocalAccountSettings> CompleteAsync(
        PendingLocalAccountSetup pending, string? code, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (!IsCurrent(pending))
            throw new ValidationException("Account setup has expired. Start again.");
        if (pending.RequiresTotp && !totp.VerifyCode(pending.TotpSecret!, code ?? string.Empty))
            throw new ValidationException("Invalid authenticator code.");

        var account = new LocalAccountSettings
        {
            Username = pending.Username,
            PasswordHash = pending.PasswordHash,
            IsTotpEnabled = pending.RequiresTotp,
            TotpSecret = pending.TotpSecret ?? string.Empty,
            SetupRevision = Guid.NewGuid()
        };

        return accounts.CompleteSetupAsync(account, pending.ExpectedAccountId, ct);
    }

    internal bool IsCurrent(PendingLocalAccountSetup pending) =>
        pending.ExpiresAt > clock.GetUtcNow() && pending.RequiresTotp == options.Value.Totp.Enabled;
}

internal sealed class PendingLocalAccountSetup
{
    public Guid? ExpectedAccountId { get; init; }
    public required string Username { get; init; }
    public required string PasswordHash { get; init; }
    public string? TotpSecret { get; init; }
    public bool RequiresTotp => TotpSecret is not null;
    public DateTimeOffset ExpiresAt { get; init; }
}

internal readonly record struct LocalAccountSetupState(Guid? AccountId, bool IsComplete);
