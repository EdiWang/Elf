using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System.ComponentModel.DataAnnotations;

namespace Elf.Data;

public class ElfConfigurationEntity
{
    [Key]
    [MaxLength(64)]
    public string CfgKey { get; set; }

    public string CfgValue { get; set; }

    public DateTime? LastModifiedTimeUtc { get; set; }

    public Guid LocalAccountId { get; init; } = Guid.NewGuid();
}

internal class ElfConfigurationEntityConfiguration(string providerName) : IEntityTypeConfiguration<ElfConfigurationEntity>
{
    public void Configure(EntityTypeBuilder<ElfConfigurationEntity> builder)
    {
        builder.ToTable("ElfConfiguration");
        builder.Property(e => e.CfgKey).HasMaxLength(64).IsUnicode(false);
        builder.Property(e => e.CfgValue).IsConcurrencyToken();
        builder.HasAlternateKey(e => e.LocalAccountId);
        builder.Property(e => e.LocalAccountId).IsConcurrencyToken();

        if (EfProviderNames.IsSqlServer(providerName))
        {
            builder.Property(e => e.LastModifiedTimeUtc).HasColumnType("datetime");
            builder.Property(e => e.LocalAccountId).HasDefaultValueSql("NEWID()");
        }
        else if (EfProviderNames.IsPostgreSql(providerName))
        {
            builder.Property(e => e.LastModifiedTimeUtc).HasColumnType("timestamp with time zone");
            builder.Property(e => e.LocalAccountId).HasDefaultValueSql("gen_random_uuid()");
        }
    }
}
