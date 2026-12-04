using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.Organizers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>orders</c> (data-model.md "Order" and "Check constraints"; DAT-05). The aggregate's lines, payments and tickets
/// are reached through backing fields. The tenant and soft-delete named query filters come from
/// <see cref="TicketingDbContext"/>. Indexes: the request key lookup (not unique, research R57), the active-orders partial
/// index for availability (R55) and the list indexes (R63).
/// </summary>
public sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public const string ActiveStatusesSql = "'awaiting_payment', 'paid'";

    private const int ActorMaxLength = 100;

    private const int StatusMaxLength = 20;

    private const int CurrencyLength = 3;

    public static readonly ValueConverter<OrderStatus, string> StatusConverter =
        new(status => OrderEnumText.ToStored(status), text => OrderEnumText.ParseStoredStatus(text));

    public void Configure(EntityTypeBuilder<Order> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("orders", table =>
        {
            table.HasCheckConstraint("ck_orders_status_values", "status IN ('awaiting_payment', 'paid', 'cancelled', 'expired', 'refunded')");
            table.HasCheckConstraint("ck_orders_total_range", "total >= 0");
            table.HasCheckConstraint("ck_orders_ticket_count_range", "ticket_count >= 1");
            table.HasCheckConstraint("ck_orders_declined_payment_count_range", "declined_payment_count >= 0");
            table.HasCheckConstraint("ck_orders_hold", "(total = 0) = (hold_expires_at IS NULL)");
        });

        builder.HasKey(o => o.Id).HasName("pk_orders");
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.TenantId).IsRequired();
        builder.Property(o => o.EventId).IsRequired();
        builder.Property(o => o.AttendeeId).HasMaxLength(Order.AttendeeIdMaxLength).IsRequired();
        builder.Property(o => o.BuyerName).HasMaxLength(Order.BuyerNameMaxLength).IsRequired();
        builder.Property(o => o.BuyerEmail).HasMaxLength(Order.BuyerEmailMaxLength).IsRequired();
        builder.Property(o => o.BuyerEmailNormalized).HasMaxLength(Order.BuyerEmailMaxLength).IsRequired();
        builder.Property(o => o.Status).HasConversion(StatusConverter).HasMaxLength(StatusMaxLength).IsRequired();
        builder.Property(o => o.Currency).HasMaxLength(CurrencyLength).IsFixedLength().IsRequired();
        builder.Property(o => o.Total).HasColumnType("numeric").IsRequired();
        builder.Property(o => o.TicketCount).IsRequired();
        builder.Property(o => o.HoldExpiresAt);
        builder.Property(o => o.PaymentGraceEndsAt);
        builder.Property(o => o.DeclinedPaymentCount).IsRequired();
        builder.Property(o => o.RequestKey).HasMaxLength(Order.RequestKeyMaxLength).IsRequired();
        builder.Property(o => o.PlacedAt).IsRequired();
        builder.Property(o => o.PaidAt);
        builder.Property(o => o.CancelledAt);
        builder.Property(o => o.ExpiredAt);
        builder.Property(o => o.RefundedAt);

        builder.Property(o => o.Version).IsRequired().IsConcurrencyToken();
        builder.Property(o => o.CreatedAt).IsRequired();
        builder.Property(o => o.CreatedBy).HasMaxLength(ActorMaxLength).IsRequired();
        builder.Property(o => o.UpdatedAt).IsRequired();
        builder.Property(o => o.UpdatedBy).HasMaxLength(ActorMaxLength).IsRequired();
        builder.Property(o => o.IsDeleted).IsRequired();
        builder.Property(o => o.DeletedAt);
        builder.Property(o => o.DeletedBy).HasMaxLength(ActorMaxLength);

        builder.Ignore(o => o.LatestCharge);
        builder.Ignore(o => o.SellsTickets);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(o => o.TenantId)
            .HasConstraintName("fk_orders_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        // An event with orders is soft-deleted, never removed (FR-326).
        builder.HasOne<Event>()
            .WithMany()
            .HasForeignKey(o => o.EventId)
            .HasConstraintName("fk_orders_events_event_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(o => o.Lines)
            .WithOne()
            .HasForeignKey(l => l.OrderId)
            .HasConstraintName("fk_order_lines_orders_order_id")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(o => o.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(o => o.Payments)
            .WithOne()
            .HasForeignKey(p => p.OrderId)
            .HasConstraintName("fk_payments_orders_order_id")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(o => o.Payments).HasField("_payments").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(o => o.Tickets)
            .WithOne()
            .HasForeignKey(t => t.OrderId)
            .HasConstraintName("fk_tickets_orders_order_id")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(o => o.Tickets).HasField("_tickets").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Defence in depth behind the idempotency claim; not unique, the claim excludes concurrent duplicates (R57).
        builder.HasIndex(o => new { o.TenantId, o.AttendeeId, o.RequestKey })
            .HasDatabaseName("ix_orders_tenant_id_attendee_id_request_key");

        // Availability counts only look at orders that can sell or hold tickets (R55).
        builder.HasIndex(o => o.EventId)
            .HasFilter($"status IN ({ActiveStatusesSql})")
            .HasDatabaseName("ix_orders_event_id_active");

        // The expiry job's discovery: only awaiting orders, oldest hold first (feature 005, data-model.md "Indexes").
        builder.HasIndex(o => new { o.HoldExpiresAt, o.Id })
            .HasFilter("status = 'awaiting_payment' AND is_deleted = false")
            .HasDatabaseName("ix_orders_hold_expires_at_awaiting");

        // List orders: newest first for the organizer and for one attendee; event and buyer email filters (R63).
        builder.HasIndex(o => new { o.TenantId, o.PlacedAt, o.Id })
            .IsDescending(false, true, true)
            .HasDatabaseName("ix_orders_tenant_id_placed_at_id");
        builder.HasIndex(o => new { o.TenantId, o.AttendeeId, o.PlacedAt, o.Id })
            .IsDescending(false, false, true, true)
            .HasDatabaseName("ix_orders_tenant_id_attendee_id_placed_at_id");
        builder.HasIndex(o => new { o.TenantId, o.EventId }).HasDatabaseName("ix_orders_tenant_id_event_id");
        builder.HasIndex(o => new { o.TenantId, o.BuyerEmailNormalized }).HasDatabaseName("ix_orders_tenant_id_buyer_email_normalized");
    }
}
