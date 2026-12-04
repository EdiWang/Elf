using Elf.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using System.Text.Json;

namespace Elf.App.Auth;

public interface ILocalAccountStore
{
    Task<LocalAccountSettings> GetAsync(CancellationToken ct = default);

    Task<LocalAccountSettings> GetOrCreateAsync(CancellationToken ct = default);

    Task SaveAsync(LocalAccountSettings account, CancellationToken ct = default);
}

public class LocalAccountStore(
    ElfDbContext dbContext,
    IOptions<AuthenticationSettings> authenticationOptions,
    ILocalAccountPasswordService passwordService,
    ILogger<LocalAccountStore> logger) : ILocalAccountStore
{
    public const string ConfigurationKey = "LocalAccount";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly AuthenticationSettings _authenticationSettings = authenticationOptions.Value;

    public async Task<LocalAccountSettings> GetAsync(CancellationToken ct = default)
    {
        var entity = await dbContext.ElfConfiguration
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.CfgKey == ConfigurationKey, ct);
        if (string.IsNullOrWhiteSpace(entity?.CfgValue))
            return null;

        try
        {
            return ReadAccount(entity);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Invalid local account settings stored in ElfConfiguration key '{Key}'", ConfigurationKey);
            return null;
        }
    }

    internal async Task<LocalAccountSetupState> ReadSetupStateAsync(CancellationToken ct)
    {
        var entity = await dbContext.ElfConfiguration
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.CfgKey == ConfigurationKey, ct);
        return entity is null
            ? new(null, false)
            : new(entity.LocalAccountId, ReadSetupAccount(entity).SetupRevision != Guid.Empty);
    }

    internal async Task<LocalAccountSettings> CompleteSetupAsync(
        LocalAccountSettings account, Guid? expectedAccountId, CancellationToken ct)
    {
        var entity = await dbContext.ElfConfiguration.SingleOrDefaultAsync(c => c.CfgKey == ConfigurationKey, ct);
        if (entity?.LocalAccountId != expectedAccountId ||
            (entity is not null && ReadSetupAccount(entity).SetupRevision != Guid.Empty))
        {
            throw new DbUpdateConcurrencyException("The administrator account changed. Start account setup again.");
        }

        var inserting = entity is null;
        OidcProviderEntity provider = null;
        if (inserting)
        {
            entity = new ElfConfigurationEntity { CfgKey = ConfigurationKey };
            dbContext.ElfConfiguration.Add(entity);
        }
        else
        {
            provider = await dbContext.OidcProvider.SingleOrDefaultAsync(row => row.LocalAccountId == expectedAccountId, ct);
            if (provider is not null)
                OidcProviderStore.ClearBinding(provider);
        }

        WriteAccount(entity, account);
        try
        {
            // Save both changes together so a failed reset leaves the account and provider intact.
            await dbContext.SaveChangesAsync(ct);
            account.Id = entity.LocalAccountId;
            return account;
        }
        catch (DbUpdateException ex) when (inserting && IsDuplicateAccount(ex))
        {
            throw new DbUpdateConcurrencyException("The administrator account has already been set up.", ex);
        }
        finally
        {
            dbContext.Entry(entity).State = EntityState.Detached;
            if (provider is not null)
                dbContext.Entry(provider).State = EntityState.Detached;
        }
    }

    public async Task<LocalAccountSettings> GetOrCreateAsync(CancellationToken ct = default)
    {
        var existingAccount = await GetAsync(ct);
        if (existingAccount is not null)
        {
            return existingAccount;
        }

        var bootstrapPassword = _authenticationSettings.Local.BootstrapPassword;
        if (string.IsNullOrWhiteSpace(bootstrapPassword))
        {
            logger.LogWarning(
                "Local account is not initialized. Configure Authentication:Local:BootstrapPassword to create the first account.");
            return null;
        }

        var username = string.IsNullOrWhiteSpace(_authenticationSettings.Local.BootstrapUsername)
            ? "admin"
            : _authenticationSettings.Local.BootstrapUsername.Trim();

        var account = new LocalAccountSettings
        {
            Username = username
        };
        account.PasswordHash = passwordService.HashPassword(account, bootstrapPassword);

        await SaveAsync(account, ct);
        logger.LogInformation("Initialized local account '{Username}' from bootstrap configuration.", account.Username);

        return account;
    }

    public async Task SaveAsync(LocalAccountSettings account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);

        var entity = await dbContext.ElfConfiguration.SingleOrDefaultAsync(c => c.CfgKey == ConfigurationKey, ct);
        var currentId = entity?.LocalAccountId ?? Guid.Empty;
        if (account.Id != currentId || (entity is not null && account.SetupRevision != ReadAccount(entity).SetupRevision))
        {
            throw new DbUpdateConcurrencyException("The local account changed. Sign in again.");
        }

        account.Username = account.Username?.Trim() ?? string.Empty;
        if (entity is null)
        {
            entity = new ElfConfigurationEntity { CfgKey = ConfigurationKey };
            dbContext.ElfConfiguration.Add(entity);
        }

        WriteAccount(entity, account);
        await dbContext.SaveChangesAsync(ct);
        account.Id = entity.LocalAccountId;
    }

    private static LocalAccountSettings ReadAccount(ElfConfigurationEntity entity)
    {
        var account = JsonSerializer.Deserialize<LocalAccountSettings>(entity.CfgValue, JsonOptions)
            ?? throw new JsonException("The administrator record is empty.");
        account.Id = entity.LocalAccountId;
        return account;
    }

    private static LocalAccountSettings ReadSetupAccount(ElfConfigurationEntity entity)
    {
        if (string.IsNullOrWhiteSpace(entity.CfgValue))
            throw new InvalidOperationException("The administrator record is invalid.");

        var account = ReadAccount(entity);
        if (string.IsNullOrWhiteSpace(account.Username) || string.IsNullOrWhiteSpace(account.PasswordHash))
            throw new InvalidOperationException("The administrator record is invalid.");

        return account;
    }

    private static void WriteAccount(ElfConfigurationEntity entity, LocalAccountSettings account)
    {
        entity.CfgValue = JsonSerializer.Serialize(account, JsonOptions);
        entity.LastModifiedTimeUtc = DateTime.UtcNow;
    }

    private static bool IsDuplicateAccount(DbUpdateException exception) => exception.InnerException is
        SqlException { Number: 2627 } or
        PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_ElfConfiguration_CfgKey" };
}
