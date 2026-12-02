using Elf.App.Auth;
using Elf.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;

namespace Elf.App.Tests;

public class OidcProviderStoreTests
{
    private const string Authority = "https://identity.example.com";
    private const string ClientSecret = "synthetic-provider-secret";

    [Fact]
    public async Task ProviderLifecycle_KeepsCredentialsProtectedAndRotatesTheCorrectRevision()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ElfDbContext(CreateOptions());
        var accountId = await CreateAccountAsync(db, ct);
        var store = new OidcProviderStore(db, new EphemeralDataProtectionProvider());

        var created = await store.SaveAsync(accountId, null, "Provider", Authority, "elf", ClientSecret, ct);
        var unbound = await db.OidcProvider.AsNoTracking().SingleAsync(ct);
        Assert.DoesNotContain(ClientSecret, unbound.ProtectedSecret);
        Assert.Null(unbound.SessionRevision);
        Assert.Equal(ClientSecret, (await store.ReadCredentialsAsync(accountId, created, ct))!.ClientSecret);

        await store.BindAsync(accountId, created, Authority, "subject", "External identity", ct);
        var bound = await db.OidcProvider.AsNoTracking().SingleAsync(ct);
        Assert.NotNull(bound.SessionRevision);
        Assert.NotEqual(created, bound.Revision);
        Assert.Null(await store.ReadCredentialsAsync(accountId, created, ct));
        Assert.Equal("External identity", (await store.ReadAsync(accountId, ct))!.AccountLabel);
        await Assert.ThrowsAsync<ValidationException>(() => store.SaveAsync(
            accountId, bound.Revision, "Provider", "https://other.example.com", "elf", ClientSecret, ct));

        var rotated = await store.SaveAsync(accountId, bound.Revision, "Renamed", Authority, "elf", "rotated-secret", ct);
        var afterRotation = await db.OidcProvider.AsNoTracking().SingleAsync(ct);
        Assert.NotEqual(bound.Revision, rotated);
        Assert.Equal(bound.SessionRevision, afterRotation.SessionRevision);
        Assert.Equal("rotated-secret", (await store.ReadCredentialsAsync(accountId, rotated, ct))!.ClientSecret);

        await store.UnbindAsync(accountId, rotated, ct);
        var afterUnbind = await db.OidcProvider.AsNoTracking().SingleAsync(ct);
        Assert.Null(afterUnbind.SessionRevision);
        Assert.Null(afterUnbind.Issuer);
        Assert.Null(afterUnbind.Subject);
        Assert.Null(afterUnbind.AccountLabel);
        Assert.Equal(afterRotation.ProtectedSecret, afterUnbind.ProtectedSecret);

        await store.BindAsync(accountId, afterUnbind.Revision, Authority, "subject", "External identity", ct);
        var rebound = await db.OidcProvider.AsNoTracking().SingleAsync(ct);
        Assert.NotEqual(bound.SessionRevision, rebound.SessionRevision);
        await store.DeleteAsync(accountId, rebound.Revision, ct);
        Assert.Null(await store.ReadAsync(accountId, ct));
    }

    [Fact]
    public async Task ReadCredentialsAsync_WrongKeyRingReportsRecoveryAndAllowsSecretReplacement()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ElfDbContext(CreateOptions());
        var accountId = await CreateAccountAsync(db, ct);
        var store = new OidcProviderStore(db, new EphemeralDataProtectionProvider());
        var revision = await store.SaveAsync(accountId, null, "Provider", Authority, "elf", ClientSecret, ct);
        var replacementStore = new OidcProviderStore(db, new EphemeralDataProtectionProvider());

        var error = await Assert.ThrowsAsync<CryptographicException>(
            () => replacementStore.ReadCredentialsAsync(accountId, revision, ct));
        Assert.Contains("sign in locally", error.Message);
        Assert.DoesNotContain(ClientSecret, error.Message);
        Assert.Equal("Provider", (await replacementStore.ReadAsync(accountId, ct))!.DisplayName);

        var replaced = await replacementStore.SaveAsync(accountId, revision, "Provider", Authority, "elf", "replacement-secret", ct);
        var credentials = await replacementStore.ReadCredentialsAsync(accountId, replaced, ct);
        Assert.Equal("replacement-secret", credentials!.ClientSecret);
    }

    [Fact]
    public async Task Edits_RejectStaleRevisionsAndUseDatabaseConcurrencyChecks()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = CreateOptions();
        await using var db = new ElfDbContext(options);
        await using var otherDb = new ElfDbContext(options);
        var accountId = await CreateAccountAsync(db, ct);
        var store = new OidcProviderStore(db, new EphemeralDataProtectionProvider());
        var first = await store.SaveAsync(accountId, null, "Provider", Authority, "elf", ClientSecret, ct);
        var competingRow = await otherDb.OidcProvider.SingleAsync(ct);

        var latest = await store.SaveAsync(accountId, first, "Updated", Authority, "elf", null, ct);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.UnbindAsync(accountId, first, ct));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.DeleteAsync(Guid.NewGuid(), latest, ct));
        Assert.Null(await store.ReadAsync(Guid.NewGuid(), ct));
        Assert.Equal(ClientSecret, (await store.ReadCredentialsAsync(accountId, latest, ct))!.ClientSecret);

        competingRow.DisplayName = "Stale";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => otherDb.SaveChangesAsync(ct));
        Assert.Equal("Updated", (await store.ReadAsync(accountId, ct))!.DisplayName);
    }

    [Theory]
    [InlineData("http://identity.example.com")]
    [InlineData("https://identity.example.com?query=value")]
    [InlineData("https://localhost")]
    public async Task SaveAsync_RejectsInvalidAuthority(string authority)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ElfDbContext(CreateOptions());
        var accountId = await CreateAccountAsync(db, ct);
        var store = new OidcProviderStore(db, new EphemeralDataProtectionProvider());

        await Assert.ThrowsAsync<ValidationException>(() => store.SaveAsync(accountId, null, "Provider", authority, "elf", ClientSecret, ct));
        Assert.Empty(await db.OidcProvider.ToArrayAsync(ct));
    }

    private static DbContextOptions<ElfDbContext> CreateOptions() =>
        new DbContextOptionsBuilder<ElfDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private static async Task<Guid> CreateAccountAsync(ElfDbContext db, CancellationToken ct)
    {
        var account = new ElfConfigurationEntity { CfgKey = LocalAccountStore.ConfigurationKey };
        db.ElfConfiguration.Add(account);
        await db.SaveChangesAsync(ct);
        return account.LocalAccountId;
    }
}
