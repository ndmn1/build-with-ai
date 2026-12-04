using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Infrastructure.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>idempotency_records</c> (data-model.md "IdempotencyRecord"). One record per key, caller and organizer; the
/// <c>expires_at</c> index is for feature 005's purge job. The <c>Tenant</c> named query filter comes from
/// <see cref="TicketingDbContext"/>.
/// </summary>
public sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public const string UniqueKeyIndex = "ux_idempotency_records_tenant_id_caller_id_key";

    private const int ActorMaxLength = 100;

    private const int StateMaxLength = 12;

    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("idempotency_records", table =>
            table.HasCheckConstraint("ck_idempotency_records_state_values", "state IN ('in_progress', 'completed')"));

        builder.HasKey(r => r.Id).HasName("pk_idempotency_records");
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.TenantId).IsRequired();
        builder.Property(r => r.CallerId).HasMaxLength(IdempotencyRecord.CallerIdMaxLength).IsRequired();
        builder.Property(r => r.Key).HasMaxLength(IdempotencyRecord.KeyMaxLength).IsRequired();
        builder.Property(r => r.Fingerprint).HasColumnType("bytea").IsRequired();
        builder.Property(r => r.State).HasMaxLength(StateMaxLength).IsRequired();
        builder.Property(r => r.LeaseExpiresAt).IsRequired();
        builder.Property(r => r.ResponseStatus);
        builder.Property(r => r.ResponseBody).HasColumnType("text");
        builder.Property(r => r.ResponseLocation).HasMaxLength(IdempotencyRecord.LocationMaxLength);
        builder.Property(r => r.ExpiresAt).IsRequired();
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(r => r.TenantId)
            .HasConstraintName("fk_idempotency_records_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => new { r.TenantId, r.CallerId, r.Key }).IsUnique().HasDatabaseName(UniqueKeyIndex);
        builder.HasIndex(r => r.ExpiresAt).HasDatabaseName("ix_idempotency_records_expires_at");
    }
}
