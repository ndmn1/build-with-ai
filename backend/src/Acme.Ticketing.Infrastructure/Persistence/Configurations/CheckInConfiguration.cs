using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Domain.TicketTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>check_ins</c> (data-model.md "CheckIn", feature 006 research R92; DAT-05). One row per ticket, enforced by the
/// unique index on <c>ticket_id</c>, which is the backstop behind the write path's row lock. The table is append-only: the
/// migration adds a trigger that refuses <c>UPDATE</c> and <c>DELETE</c>. The ticket type is a snapshot, set to <c>NULL</c>
/// if the type is hard-deleted. The tenant named query filter comes from <see cref="TicketingDbContext"/>.
/// </summary>
public sealed class CheckInConfiguration : IEntityTypeConfiguration<CheckIn>
{
    public const string UniqueTicketIndex = "ux_check_ins_ticket_id";

    public const string HistoryIndex = "ix_check_ins_tenant_id_event_id_checked_in_at_id";

    private const int ActorMaxLength = 100;

    public void Configure(EntityTypeBuilder<CheckIn> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("check_ins", table =>
        {
            table.HasCheckConstraint("ck_check_ins_gate_not_blank", "gate IS NULL OR length(btrim(gate)) > 0");
            table.HasCheckConstraint("ck_check_ins_staff_id_not_blank", "length(btrim(staff_id)) > 0");
        });

        builder.HasKey(c => c.Id).HasName("pk_check_ins");
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.TenantId).IsRequired();
        builder.Property(c => c.EventId).IsRequired();
        builder.Property(c => c.TicketId).IsRequired();
        builder.Property(c => c.TicketTypeId);
        builder.Property(c => c.TicketTypeName).HasMaxLength(CheckIn.TicketTypeNameMaxLength).IsRequired();
        builder.Property(c => c.CheckedInAt).IsRequired();
        builder.Property(c => c.Gate).HasMaxLength(CheckIn.GateMaxLength);
        builder.Property(c => c.StaffId).HasMaxLength(CheckIn.StaffIdMaxLength).IsRequired();
        builder.Property(c => c.StaffName).HasMaxLength(CheckIn.StaffNameMaxLength);
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(c => c.TenantId)
            .HasConstraintName("fk_check_ins_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Event>()
            .WithMany()
            .HasForeignKey(c => c.EventId)
            .HasConstraintName("fk_check_ins_events_event_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Ticket>()
            .WithMany()
            .HasForeignKey(c => c.TicketId)
            .HasConstraintName("fk_check_ins_tickets_ticket_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<TicketType>()
            .WithMany()
            .HasForeignKey(c => c.TicketTypeId)
            .HasConstraintName("fk_check_ins_ticket_types_ticket_type_id")
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(c => c.TicketId).IsUnique().HasDatabaseName(UniqueTicketIndex);
        builder.HasIndex(c => new { c.TenantId, c.EventId, c.CheckedInAt, c.Id })
            .IsDescending(false, false, true, true)
            .HasDatabaseName(HistoryIndex);
        builder.HasIndex(c => c.TicketTypeId).HasDatabaseName("ix_check_ins_ticket_type_id");
    }
}
