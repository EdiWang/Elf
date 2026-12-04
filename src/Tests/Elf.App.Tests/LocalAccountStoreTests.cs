using Elf.App.Auth;
using Elf.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

namespace Elf.App.Tests;

public class LocalAccountStoreTests
{
    [Fact]
    public async Task GetAsync_WhenAccountDoesNotExist_ReturnsNull()
    {
        await using var dbContext = CreateDbContext();
        var store = CreateStore(dbContext);

        var account = await store.GetAsync(TestContext.Current.CancellationToken);

        Assert.Null(account);
    }

    [Fact]
    public async Task SaveAsync_WritesAccountToElfConfiguration()
    {
        await using var dbContext = CreateDbContext();
        var store = CreateStore(dbContext);
        var account = new LocalAccountSettings
        {
            Username = " admin ",
            SetupRevision = Guid.NewGuid(),
            PasswordHash = "hash",
            TotpSecret = "ABCDEF234567",
            IsTotpEnabled = true
        };

        await store.SaveAsync(account, TestContext.Current.CancellationToken);

        var entity = Assert.Single(await dbContext.ElfConfiguration.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(LocalAccountStore.ConfigurationKey, entity.CfgKey);
        Assert.NotNull(entity.LastModifiedTimeUtc);
        Assert.NotEqual(Guid.Empty, account.Id);
        Assert.Equal(entity.LocalAccountId, account.Id);

        var savedAccount = JsonSerializer.Deserialize<LocalAccountSettings>(
            entity.CfgValue,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(savedAccount);
        Assert.Equal("admin", savedAccount.Username);
        Assert.Equal(account.SetupRevision, savedAccount.SetupRevision);
        Assert.Equal("hash", savedAccount.PasswordHash);
        Assert.Equal("ABCDEF234567", savedAccount.TotpSecret);
        Assert.True(savedAccount.IsTotpEnabled);
        Assert.Equal(Guid.Empty, savedAccount.Id);
        Assert.DoesNotContain("isTotpConfigured", entity.CfgValue);
    }

    [Fact]
    public async Task SaveAsync_PreservesTheRecordIdWhenCredentialsChange()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var dbContext = CreateDbContext();
        var store = CreateStore(dbContext);
        var account = new LocalAccountSettings { Username = "original", PasswordHash = "original-hash", SetupRevision = Guid.NewGuid() };
        await store.SaveAsync(account, ct);
        var id = account.Id;

        account.Username = "renamed";
        account.PasswordHash = "replacement-hash";
        await store.SaveAsync(account, ct);

        var stored = await store.GetAsync(ct);
        Assert.NotNull(stored);
        Assert.Equal(id, stored.Id);
        Assert.Equal(account.SetupRevision, stored.SetupRevision);
        Assert.Equal("renamed", stored.Username);
        Assert.Equal("replacement-hash", stored.PasswordHash);
    }

    [Fact]
    public async Task SaveAsync_RejectsUpdatesFromTheAccountThatWasReplaced()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var dbContext = CreateDbContext();
        var store = CreateStore(dbContext);
        var original = new LocalAccountSettings { Username = "admin", PasswordHash = "original-hash", SetupRevision = Guid.NewGuid() };
        await store.SaveAsync(original, ct);
        dbContext.ElfConfiguration.Remove(await dbContext.ElfConfiguration.SingleAsync(ct));
        await dbContext.SaveChangesAsync(ct);
        var replacement = new LocalAccountSettings { Username = original.Username, PasswordHash = "replacement-hash", SetupRevision = Guid.NewGuid() };
        await store.SaveAsync(replacement, ct);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.SaveAsync(original, ct));
        var stored = await store.GetAsync(ct);
        Assert.Equal(replacement.Id, stored.Id);
        Assert.Equal(replacement.PasswordHash, stored.PasswordHash);
    }

    [Fact]
    public async Task GetAsync_WhenAccountRequiresFirstRunSetup_ReturnsNull()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var dbContext = CreateDbContext();
        var store = CreateStore(dbContext);
        await store.SaveAsync(new LocalAccountSettings { Username = "admin", PasswordHash = "legacy-hash" }, ct);

        Assert.Null(await store.GetAsync(ct));
        Assert.False((await store.ReadSetupStateAsync(ct)).IsComplete);
        Assert.Single(await dbContext.ElfConfiguration.ToListAsync(ct));
    }


    [Fact]
    public async Task GetAsync_WhenStoredJsonIsInvalid_ReturnsNull()
    {
        await using var dbContext = CreateDbContext();
        dbContext.ElfConfiguration.Add(new ElfConfigurationEntity
        {
            CfgKey = LocalAccountStore.ConfigurationKey,
            CfgValue = "{not-json"
        });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        var store = CreateStore(dbContext);

        var account = await store.GetAsync(TestContext.Current.CancellationToken);

        Assert.Null(account);
    }

    private static LocalAccountStore CreateStore(ElfDbContext dbContext) =>
        new(dbContext, NullLogger<LocalAccountStore>.Instance);

    private static ElfDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ElfDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new ElfDbContext(options);
    }
}
