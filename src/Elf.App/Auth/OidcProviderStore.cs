#nullable enable
using Elf.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;

namespace Elf.App.Auth;

public sealed record OidcProviderSettings(
    Guid Revision, string DisplayName, string Authority, string ClientId, bool IsBound, string? AccountLabel);

internal sealed record OidcSignInBinding(
    Guid AccountId, Guid ProviderRevision, Guid SessionRevision, string DisplayName, string Issuer, string Subject);

internal sealed class OidcProviderCredentials(string authority, string clientId, string clientSecret)
{
    public string Authority { get; } = authority;
    public string ClientId { get; } = clientId;
    public string ClientSecret { get; } = clientSecret;
}

public sealed class OidcProviderStore(ElfDbContext dbContext, IDataProtectionProvider dataProtection)
{
    private readonly IDataProtector _protector = dataProtection.CreateProtector("Elf.OidcClientSecret.v1");

    public Task<OidcProviderSettings?> ReadAsync(Guid accountId, CancellationToken ct) =>
        dbContext.OidcProvider.AsNoTracking()
            .Where(row => row.LocalAccountId == accountId)
            .Select(row => new OidcProviderSettings(
                row.Revision, row.DisplayName, row.Authority, row.ClientId, row.SessionRevision.HasValue, row.AccountLabel))
            .SingleOrDefaultAsync(ct);

    internal Task<OidcSignInBinding?> ReadSignInBindingAsync(CancellationToken ct) =>
        dbContext.OidcProvider.AsNoTracking()
            .Where(row => row.SessionRevision.HasValue && row.Issuer != null && row.Subject != null)
            .Select(row => new OidcSignInBinding(row.LocalAccountId, row.Revision, row.SessionRevision!.Value,
                row.DisplayName, row.Issuer!, row.Subject!))
            .SingleOrDefaultAsync(ct);

    internal Task<bool> HasSessionRevisionAsync(Guid accountId, Guid revision, CancellationToken ct) =>
        dbContext.OidcProvider.AnyAsync(row => row.LocalAccountId == accountId && row.SessionRevision == revision, ct);

    internal async Task<OidcProviderCredentials?> ReadCredentialsAsync(Guid accountId, Guid revision, CancellationToken ct)
    {
        var row = await dbContext.OidcProvider.AsNoTracking().SingleOrDefaultAsync(
            row => row.LocalAccountId == accountId && row.Revision == revision, ct);
        if (row is null) return null;

        try
        {
            return new(row.Authority, row.ClientId, _protector.Unprotect(row.ProtectedSecret));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            throw new CryptographicException(
                "The OIDC client secret could not be decrypted. Restore the database key ring or sign in locally and save the client secret again.");
        }
    }

    public async Task<Guid> SaveAsync(
        Guid accountId, Guid? expectedRevision, string? displayName, string? authority, string? clientId,
        string? clientSecret, CancellationToken ct)
    {
        displayName = displayName?.Trim();
        authority = authority?.Trim();
        clientId = clientId?.Trim();
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > OidcProviderEntity.DisplayNameLimit ||
            !IsHttpsEndpoint(authority) ||
            string.IsNullOrWhiteSpace(clientId) || clientId.Length > OidcProviderEntity.ClientIdLimit ||
            clientSecret is { Length: > 4000 })
        {
            throw new ValidationException("Enter a valid display name, HTTPS authority, client ID, and client secret.");
        }

        var row = await ReadForWriteAsync(accountId, expectedRevision, ct);
        var providerChanged = row is not null && (row.Authority != authority || row.ClientId != clientId);
        var hasNewSecret = !string.IsNullOrWhiteSpace(clientSecret);
        if (providerChanged && row!.SessionRevision.HasValue)
        {
            throw new ValidationException("Unbind the external account before changing the authority or client ID.");
        }
        if ((row is null || providerChanged) && !hasNewSecret)
        {
            throw new ValidationException("Enter a client secret for this provider.");
        }

        var protectedSecret = hasNewSecret ? _protector.Protect(clientSecret!) : row!.ProtectedSecret;
        if (row is null)
        {
            row = new OidcProviderEntity
            {
                LocalAccountId = accountId,
                DisplayName = displayName,
                Authority = authority!,
                ClientId = clientId,
                ProtectedSecret = protectedSecret
            };
            dbContext.OidcProvider.Add(row);
        }
        else
        {
            dbContext.OidcProvider.Attach(row);
            row.DisplayName = displayName;
            row.Authority = authority!;
            row.ClientId = clientId;
            row.ProtectedSecret = protectedSecret;
        }

        return await SaveRevisionAsync(row, ct);
    }

    public async Task BindAsync(Guid accountId, Guid expectedRevision, string issuer, string subject, string accountLabel, CancellationToken ct)
    {
        if (!IsHttpsEndpoint(issuer) ||
            string.IsNullOrWhiteSpace(subject) || subject.Length > OidcProviderEntity.IdentityValueLimit ||
            string.IsNullOrWhiteSpace(accountLabel) || accountLabel.Length > OidcProviderEntity.IdentityValueLimit)
        {
            throw new ValidationException("The provider returned an invalid external identity.");
        }

        var row = await ReadForWriteAsync(accountId, expectedRevision, ct);
        if (row is not { SessionRevision: null })
        {
            throw new DbUpdateConcurrencyException("The OIDC binding changed. Reload the provider settings.");
        }

        dbContext.OidcProvider.Attach(row);
        row.Issuer = issuer;
        row.Subject = subject;
        row.AccountLabel = accountLabel;
        row.SessionRevision = Guid.NewGuid();
        await SaveRevisionAsync(row, ct);
    }

    public async Task UnbindAsync(Guid accountId, Guid expectedRevision, CancellationToken ct)
    {
        var row = (await ReadForWriteAsync(accountId, expectedRevision, ct))!;
        dbContext.OidcProvider.Attach(row);
        ClearBinding(row);
        await SaveChangesAsync(row, ct);
    }

    internal static void ClearBinding(OidcProviderEntity row)
    {
        row.Issuer = null;
        row.Subject = null;
        row.AccountLabel = null;
        row.SessionRevision = null;
        row.Revision = Guid.NewGuid();
    }

    public async Task DeleteAsync(Guid accountId, Guid expectedRevision, CancellationToken ct)
    {
        var row = (await ReadForWriteAsync(accountId, expectedRevision, ct))!;
        dbContext.OidcProvider.Remove(row);
        await SaveChangesAsync(row, ct);
    }

    private async Task<OidcProviderEntity?> ReadForWriteAsync(Guid accountId, Guid? expectedRevision, CancellationToken ct)
    {
        var row = await dbContext.OidcProvider.AsNoTracking().SingleOrDefaultAsync(ct);
        if (row?.Revision != expectedRevision || (row is not null && row.LocalAccountId != accountId))
        {
            throw new DbUpdateConcurrencyException("The OIDC provider changed. Reload the provider settings.");
        }
        if (row is null && !await dbContext.ElfConfiguration.AnyAsync(
                entry => entry.CfgKey == LocalAccountStore.ConfigurationKey && entry.LocalAccountId == accountId, ct))
        {
            throw new DbUpdateConcurrencyException("The local account changed. Sign in again.");
        }
        return row;
    }

    private async Task<Guid> SaveRevisionAsync(OidcProviderEntity row, CancellationToken ct)
    {
        row.Revision = Guid.NewGuid();
        await SaveChangesAsync(row, ct);
        return row.Revision;
    }

    private async Task SaveChangesAsync(OidcProviderEntity row, CancellationToken ct)
    {
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        finally
        {
            dbContext.Entry(row).State = EntityState.Detached;
        }
    }

    private static bool IsHttpsEndpoint(string? value) =>
        value is { Length: <= OidcProviderEntity.EndpointLimit } &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        OidcPublicEndpoints.IsPublicHttpsUri(uri) &&
        uri.Query.Length == 0;
}
