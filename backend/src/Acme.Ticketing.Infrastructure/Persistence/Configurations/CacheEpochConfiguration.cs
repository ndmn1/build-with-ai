using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// The one row that makes every kept cache answer unusable when raised (feature 011 data-model.md <c>cache_epoch</c>, research R101).
/// Infrastructure bookkeeping like <c>JobLease</c>, not a domain entity: no tenant, stamps, version, soft delete or audit row.
/// </summary>
public sealed class CacheEpochRow
{
    public const short SingleId = 1;

    public short Id { get; set; }

    public long Epoch { get; set; }
}

/// <summary>Table <c>cache_epoch</c>: exactly one row, <c>(1, 0)</c> from the migration, only ever raised.</summary>
public sealed class CacheEpochConfiguration : IEntityTypeConfiguration<CacheEpochRow>
{
    public void Configure(EntityTypeBuilder<CacheEpochRow> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("cache_epoch", table => table.HasCheckConstraint("ck_cache_epoch_single_row", "id = 1"));
        builder.HasKey(row => row.Id).HasName("pk_cache_epoch");
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.Epoch).IsRequired();
        builder.HasData(new CacheEpochRow { Id = CacheEpochRow.SingleId, Epoch = 0 });
    }
}
