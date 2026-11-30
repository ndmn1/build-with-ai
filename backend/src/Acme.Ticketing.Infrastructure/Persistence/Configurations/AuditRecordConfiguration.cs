using System.Text.Json;
using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.Organizers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>audit_records</c> (data-model.md "AuditRecord"; DAT-05, SEC-07). The <c>Tenant</c> named query
/// filter comes from <see cref="TicketingDbContext"/> because the record is tenant-owned; there is no
/// soft-delete filter because records are never deleted. The migration adds the append-only triggers.
/// </summary>
public sealed class AuditRecordConfiguration : IEntityTypeConfiguration<AuditRecord>
{
    private const int ActorMaxLength = 100;
    private const int OutcomeMaxLength = 20;

    /// <summary>camelCase keys <c>field</c>, <c>oldValue</c>, <c>newValue</c>; nulls kept as JSON null.</summary>
    private static readonly JsonSerializerOptions ChangesJson = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<AuditRecord> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("audit_records");

        builder.HasKey(a => a.Id).HasName("pk_audit_records");
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.TenantId).IsRequired();
        builder.Property(a => a.OccurredAt).IsRequired();
        builder.Property(a => a.ActorId).HasMaxLength(AuditRecord.ActorIdMaxLength).IsRequired();
        builder.Property(a => a.ActorName).HasMaxLength(AuditRecord.ActorNameMaxLength);
        builder.Property(a => a.Action).HasMaxLength(AuditRecord.ActionMaxLength).IsRequired();
        builder.Property(a => a.ItemType).HasMaxLength(AuditRecord.ItemTypeMaxLength).IsRequired();
        builder.Property(a => a.ItemId).IsRequired();
        builder.Property(a => a.Outcome).HasConversion<string>().HasMaxLength(OutcomeMaxLength).IsRequired();
        builder.Property(a => a.CorrelationId).HasMaxLength(AuditRecord.CorrelationIdMaxLength).IsRequired();
        builder.Property(a => a.Changes)
            .HasColumnType("jsonb")
            .HasConversion(
                changes => JsonSerializer.Serialize(changes, ChangesJson),
                json => (IReadOnlyList<AuditChange>)(JsonSerializer.Deserialize<List<AuditChange>>(json, ChangesJson) ?? new List<AuditChange>()),
                new ValueComparer<IReadOnlyList<AuditChange>>(
                    (left, right) => left!.SequenceEqual(right!),
                    changes => changes.Aggregate(0, (hash, change) => HashCode.Combine(hash, change.GetHashCode())),
                    changes => changes.ToList()))
            .IsRequired();

        builder.Property(a => a.Version).IsRequired().IsConcurrencyToken();
        builder.Property(a => a.CreatedAt).IsRequired();
        builder.Property(a => a.CreatedBy).HasMaxLength(ActorMaxLength).IsRequired();
        builder.Property(a => a.UpdatedAt).IsRequired();
        builder.Property(a => a.UpdatedBy).HasMaxLength(ActorMaxLength).IsRequired();

        // Every record belongs to a known organizer, which can't be removed while it owns records.
        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(a => a.TenantId)
            .HasConstraintName("fk_audit_records_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        // Default list order, time range and action filter; history of one item; what one user did (research R31).
        builder.HasIndex(a => new { a.TenantId, a.OccurredAt, a.Id })
            .IsDescending(false, true, true)
            .HasDatabaseName("ix_audit_records_tenant_id_occurred_at_id");
        builder.HasIndex(a => new { a.TenantId, a.ItemType, a.ItemId, a.OccurredAt })
            .IsDescending(false, false, false, true)
            .HasDatabaseName("ix_audit_records_tenant_id_item_type_item_id_occurred_at");
        builder.HasIndex(a => new { a.TenantId, a.ActorId, a.OccurredAt })
            .IsDescending(false, false, true)
            .HasDatabaseName("ix_audit_records_tenant_id_actor_id_occurred_at");
    }
}
