using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Organizers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>Table <c>events</c> (data-model.md "Event" and "Constraints and indexes"; DAT-05).</summary>
public sealed class EventConfiguration : IEntityTypeConfiguration<Event>
{
    private const int ActorMaxLength = 100;

    public void Configure(EntityTypeBuilder<Event> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("events", table => table.HasCheckConstraint("ck_events_ends_after_starts", "ends_at > starts_at"));

        builder.HasKey(e => e.Id).HasName("pk_events");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.TenantId).IsRequired();

        builder.Property(e => e.Title).HasMaxLength(Event.TitleMaxLength).IsRequired();
        builder.Property(e => e.Description).HasMaxLength(Event.DescriptionMaxLength);
        builder.Property(e => e.StartsAt).IsRequired();
        builder.Property(e => e.EndsAt).IsRequired();

        builder.Property(e => e.Version).IsRequired().IsConcurrencyToken();
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.Property(e => e.CreatedBy).HasMaxLength(ActorMaxLength).IsRequired();
        builder.Property(e => e.UpdatedAt).IsRequired();
        builder.Property(e => e.UpdatedBy).HasMaxLength(ActorMaxLength).IsRequired();

        builder.Property(e => e.IsDeleted).IsRequired();
        builder.Property(e => e.DeletedAt);
        builder.Property(e => e.DeletedBy).HasMaxLength(ActorMaxLength);

        // Every event belongs to a known organizer, which can't be removed while it owns events (feature 002).
        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(e => e.TenantId)
            .HasConstraintName("fk_events_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        // Default list order / start-range filter, and sort by created time; ID is the tie-break.
        // No unique index on title: an organizer may repeat titles (clarification Q4).
        builder.HasIndex(e => new { e.TenantId, e.StartsAt, e.Id }).HasDatabaseName("ix_events_tenant_id_starts_at_id");
        builder.HasIndex(e => new { e.TenantId, e.CreatedAt, e.Id }).HasDatabaseName("ix_events_tenant_id_created_at_id");
    }
}
