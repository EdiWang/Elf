#nullable enable
using Elf.App.Auth;
using Elf.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OtpNet;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Elf.App.Tests;

public class LocalAccountSetupServiceTests
{
    private const string Password = "New setup password";
    private const string PreviousPassword = "Old setup password";
    private const string Authority = "https://identity.example.test";
    private readonly LocalAccountPasswordService _passwords = new();
    private readonly TestClock _clock = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteAsync_CreatesTheAccountOnlyAfterRequiredProof(bool requireTotp)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = CreateDatabase();
        var (store, setup) = CreateServices(db, requireTotp);
        var abandoned = await setup.PrepareAsync("abandoned", Password, ct);
        var pending = await setup.PrepareAsync("  owner  ", Password, ct);

        Assert.Equal(new LocalAccountSetupState(null, false), await store.ReadSetupStateAsync(ct));
        Assert.Equal(requireTotp, pending.RequiresTotp);
        if (requireTotp)
        {
            await Assert.ThrowsAsync<ValidationException>(() => setup.CompleteAsync(pending, "invalid", ct));
            Assert.Empty(await db.ElfConfiguration.ToListAsync(ct));
        }

        var account = await setup.CompleteAsync(pending, CurrentCode(pending), ct);
        var persisted = await store.GetAsync(ct);
        Assert.Equal(account.Id, persisted.Id);
        Assert.Equal("owner", persisted.Username);
        Assert.True(_passwords.VerifyPassword(persisted, Password));
        Assert.Equal(requireTotp, persisted.IsTotpConfigured);
        Assert.Equal(pending.TotpSecret ?? string.Empty, persisted.TotpSecret);
        Assert.NotEqual(Guid.Empty, persisted.SetupRevision);
        Assert.Equal(new LocalAccountSetupState(account.Id, true), await store.ReadSetupStateAsync(ct));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => setup.CompleteAsync(abandoned, CurrentCode(abandoned), ct));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => setup.PrepareAsync("another", Password, ct));
        Assert.Single(await db.ElfConfiguration.ToListAsync(ct));
    }

    [Fact]
    public async Task CompleteAsync_RejectsExpiredSetupWithoutPersistingAnAccount()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = CreateDatabase();
        var (_, setup) = CreateServices(db, requireTotp: false);
        var pending = await setup.PrepareAsync("owner", Password, ct);

        _clock.Now = pending.ExpiresAt;

        await Assert.ThrowsAsync<ValidationException>(() => setup.CompleteAsync(pending, null, ct));
        Assert.Empty(await db.ElfConfiguration.ToListAsync(ct));
    }

    [Fact]
    public async Task CompleteAsync_RejectsProofPreparedUnderADifferentTotpPolicy()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = CreateDatabase();
        var (_, setupWithoutTotp) = CreateServices(db, requireTotp: false);
        var (_, setupWithTotp) = CreateServices(db, requireTotp: true);
        var pending = await setupWithoutTotp.PrepareAsync("owner", Password, ct);

        await Assert.ThrowsAsync<ValidationException>(() => setupWithTotp.CompleteAsync(pending, null, ct));
        Assert.Empty(await db.ElfConfiguration.ToListAsync(ct));
    }

    [Theory]
    [InlineData(" ", Password)]
    [InlineData("x", Password)]
    [InlineData("owner", "short")]
    [InlineData("owner", "        ")]
    public async Task PrepareAsync_RejectsInvalidCredentials(string username, string password)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = CreateDatabase();
        var (_, setup) = CreateServices(db, requireTotp: false);

        await Assert.ThrowsAsync<ValidationException>(() => setup.PrepareAsync(username, password, ct));
        Assert.Empty(await db.ElfConfiguration.ToListAsync(ct));
    }

    [Fact]
    public async Task PrepareAsync_CorruptAccountCannotBeClaimed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = CreateDatabase();
        var (_, setup) = CreateServices(db, requireTotp: false);
        db.ElfConfiguration.Add(new ElfConfigurationEntity
        {
            CfgKey = LocalAccountStore.ConfigurationKey,
            CfgValue = "{invalid json"
        });
        await db.SaveChangesAsync(ct);

        await Assert.ThrowsAsync<JsonException>(() => setup.PrepareAsync("owner", Password, ct));
        Assert.Equal("{invalid json", (await db.ElfConfiguration.SingleAsync(ct)).CfgValue);
    }

    [Fact]
    public async Task CompleteAsync_ResetsCredentialsAndBindingWhileKeepingProviderConfiguration()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = CreateDatabase();
        var (accounts, setup) = CreateServices(db, requireTotp: false);
        var providerStore = new OidcProviderStore(db, new EphemeralDataProtectionProvider());
        var oldAccount = new LocalAccountSettings
        {
            Username = "owner",
            TotpSecret = "ABCDEFGHIJKLMNOP",
            IsTotpEnabled = true
        };
        oldAccount.PasswordHash = _passwords.HashPassword(oldAccount, PreviousPassword);
        await accounts.SaveAsync(oldAccount, ct);
        var revision = await providerStore.SaveAsync(oldAccount.Id, null, "Provider", Authority, "client", "provider-secret", ct);
        await providerStore.BindAsync(oldAccount.Id, revision, Authority, "existing-subject", "Existing identity", ct);
        var existingProvider = await db.OidcProvider.AsNoTracking().SingleAsync(ct);
        var oldSession = LocalAccountPrincipalFactory.CreateSession(oldAccount);
        var oldOidcSession = LocalAccountPrincipalFactory.CreateSession(oldAccount, existingProvider.SessionRevision);
        var oldEnrollment = LocalAccountPrincipalFactory.CreatePendingSession(oldAccount, ElfAuthSchemes.LocalAccountSetup);
        var oldVerification = LocalAccountPrincipalFactory.CreatePendingSession(oldAccount, ElfAuthSchemes.LocalAccountTwoFactor);
        Assert.Equal(new LocalAccountSetupState(oldAccount.Id, false), await accounts.ReadSetupStateAsync(ct));

        var pending = await setup.PrepareAsync("owner", Password, ct);
        Assert.Null(await accounts.GetAsync(ct));
        Assert.Equal(new LocalAccountSetupState(oldAccount.Id, false), await accounts.ReadSetupStateAsync(ct));
        Assert.NotNull(await providerStore.ReadSignInBindingAsync(ct));
        var account = await setup.CompleteAsync(pending, null, ct);

        Assert.Equal(oldAccount.Id, account.Id);
        Assert.Equal(oldAccount.Username, account.Username);
        Assert.False(_passwords.VerifyPassword(account, PreviousPassword));
        Assert.True(_passwords.VerifyPassword(account, Password));
        Assert.False(account.IsTotpConfigured);
        Assert.Empty(account.TotpSecret);
        Assert.False(OidcBindingFlow.HasSession(oldSession, account));
        Assert.False(OidcBindingFlow.HasSession(oldOidcSession, account));
        Assert.False(LocalAccountPrincipalFactory.MatchesAccount(oldEnrollment, account, ElfAuthSchemes.LocalAccountSetup));
        Assert.False(LocalAccountPrincipalFactory.MatchesAccount(oldVerification, account, ElfAuthSchemes.LocalAccountTwoFactor));
        Assert.True(OidcBindingFlow.HasSession(LocalAccountPrincipalFactory.CreateSession(account), account));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => accounts.SaveAsync(oldAccount, ct));

        var savedProvider = await db.OidcProvider.AsNoTracking().SingleAsync(ct);
        Assert.Equal(existingProvider.LocalAccountId, savedProvider.LocalAccountId);
        Assert.Equal(existingProvider.DisplayName, savedProvider.DisplayName);
        Assert.Equal(existingProvider.Authority, savedProvider.Authority);
        Assert.Equal(existingProvider.ClientId, savedProvider.ClientId);
        Assert.Equal(existingProvider.ProtectedSecret, savedProvider.ProtectedSecret);
        Assert.NotEqual(existingProvider.Revision, savedProvider.Revision);
        Assert.Null(savedProvider.Issuer);
        Assert.Null(savedProvider.Subject);
        Assert.Null(savedProvider.AccountLabel);
        Assert.Null(savedProvider.SessionRevision);
        Assert.Null(await providerStore.ReadSignInBindingAsync(ct));
        Assert.Null(await providerStore.ReadCredentialsAsync(account.Id, existingProvider.Revision, ct));
        Assert.Equal("provider-secret", (await providerStore.ReadCredentialsAsync(account.Id, savedProvider.Revision, ct))?.ClientSecret);
    }

    private (LocalAccountStore Store, LocalAccountSetupService Setup) CreateServices(ElfDbContext db, bool requireTotp)
    {
        var options = Options.Create(new AuthenticationSettings { Totp = new() { Enabled = requireTotp } });
        var store = new LocalAccountStore(db, NullLogger<LocalAccountStore>.Instance);
        return (store, new LocalAccountSetupService(store, _passwords, new LocalAccountTotpService(), options, _clock));
    }

    private static ElfDbContext CreateDatabase() =>
        new(new DbContextOptionsBuilder<ElfDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static string? CurrentCode(PendingLocalAccountSetup pending) =>
        pending.TotpSecret is { } secret ? new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp() : null;

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
