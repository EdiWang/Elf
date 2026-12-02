#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elf.Data;

public class OidcProviderEntity
{
    public const int Slot = 1;
    public const int DisplayNameLimit = 100;
    public const int EndpointLimit = 500;
    public const int ClientIdLimit = 500;
    public const int IdentityValueLimit = 255;

    public int Id { get; init; } = Slot;
    public Guid LocalAccountId { get; init; }
    public Guid Revision { get; set; }
    public required string DisplayName { get; set; }
    public required string Authority { get; set; }
    public required string ClientId { get; set; }
    public required string ProtectedSecret { get; set; }
    public string? Issuer { get; set; }
    public string? Subject { get; set; }
    public string? AccountLabel { get; set; }
    public Guid? SessionRevision { get; set; }
}

internal sealed class OidcProviderEntityConfiguration(string providerName) : IEntityTypeConfiguration<OidcProviderEntity>
{
    public void Configure(EntityTypeBuilder<OidcProviderEntity> builder)
    {
        var idColumn = EfProviderNames.IsSqlServer(providerName) ? "[Id]" : "\"Id\"";
        builder.ToTable("OidcProvider", table => table.HasCheckConstraint("CK_OidcProvider_Slot", $"{idColumn} = {OidcProviderEntity.Slot}"));
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Revision).IsConcurrencyToken();
        builder.Property(e => e.DisplayName).HasMaxLength(OidcProviderEntity.DisplayNameLimit);
        builder.Property(e => e.Authority).HasMaxLength(OidcProviderEntity.EndpointLimit);
        builder.Property(e => e.ClientId).HasMaxLength(OidcProviderEntity.ClientIdLimit);
        builder.Property(e => e.Issuer).HasMaxLength(OidcProviderEntity.EndpointLimit);
        builder.Property(e => e.Subject).HasMaxLength(OidcProviderEntity.IdentityValueLimit);
        builder.Property(e => e.AccountLabel).HasMaxLength(OidcProviderEntity.IdentityValueLimit);
        builder.HasOne<ElfConfigurationEntity>()
            .WithMany()
            .HasForeignKey(e => e.LocalAccountId)
            .HasPrincipalKey(e => e.LocalAccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
