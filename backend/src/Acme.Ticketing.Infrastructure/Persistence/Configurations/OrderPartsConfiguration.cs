using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Domain.TicketTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>order_lines</c> (data-model.md "OrderLine"). The ticket type reference is set to <c>NULL</c> when the ticket
/// type is hard-deleted; the name and price snapshot stay (research R56). The relationship to the order is configured in
/// <see cref="OrderConfiguration"/>.
/// </summary>
public sealed class OrderLineConfiguration : IEntityTypeConfiguration<OrderLine>
{
    private const int ActorMaxLength = 100;

    public void Configure(EntityTypeBuilder<OrderLine> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("order_lines", table =>
        {
            table.HasCheckConstraint("ck_order_lines_quantity_range", "quantity >= 1");
            table.HasCheckConstraint("ck_order_lines_unit_price_range", "unit_price >= 0");
            table.HasCheckConstraint("ck_order_lines_line_total", "line_total = unit_price * quantity");
        });

        builder.HasKey(l => l.Id).HasName("pk_order_lines");
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.TenantId).IsRequired();
        builder.Property(l => l.OrderId).IsRequired();
        builder.Property(l => l.TicketTypeId);
        builder.Property(l => l.TicketTypeName).HasMaxLength(TicketType.NameMaxLength).IsRequired();
        builder.Property(l => l.UnitPrice).HasColumnType("numeric").IsRequired();
        builder.Property(l => l.Quantity).IsRequired();
        builder.Property(l => l.LineTotal).HasColumnType("numeric").IsRequired();
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(l => l.TenantId)
            .HasConstraintName("fk_order_lines_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<TicketType>()
            .WithMany()
            .HasForeignKey(l => l.TicketTypeId)
            .HasConstraintName("fk_order_lines_ticket_types_ticket_type_id")
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(l => new { l.OrderId, l.TicketTypeId }).IsUnique().HasDatabaseName("ux_order_lines_order_id_ticket_type_id");
        builder.HasIndex(l => l.TicketTypeId).HasDatabaseName("ix_order_lines_ticket_type_id");
    }
}

/// <summary>
/// Table <c>payments</c> (data-model.md "Payment"). A request key is used once per order and kind, except by declined
/// attempts, so a declined refund can be retried with the same key (research R60).
/// </summary>
public sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public const string UniqueRequestKeyIndex = "ux_payments_order_id_kind_request_key";

    private const int ActorMaxLength = 100;

    private const int KindMaxLength = 10;

    private const int OutcomeMaxLength = 10;

    private const int CurrencyLength = 3;

    private static readonly ValueConverter<PaymentKind, string> KindConverter =
        new(kind => OrderEnumText.ToText(kind), text => OrderEnumText.ParseKind(text));

    private static readonly ValueConverter<PaymentOutcome, string> OutcomeConverter =
        new(outcome => OrderEnumText.ToText(outcome), text => OrderEnumText.ParseOutcome(text));

    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("payments", table =>
        {
            table.HasCheckConstraint("ck_payments_kind_values", "kind IN ('charge', 'refund')");
            table.HasCheckConstraint("ck_payments_outcome_values", "outcome IN ('pending', 'succeeded', 'declined', 'failed', 'unknown')");
            table.HasCheckConstraint("ck_payments_amount_range", "amount >= 0");
        });

        builder.HasKey(p => p.Id).HasName("pk_payments");
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.TenantId).IsRequired();
        builder.Property(p => p.OrderId).IsRequired();
        builder.Property(p => p.Kind).HasConversion(KindConverter).HasMaxLength(KindMaxLength).IsRequired();
        builder.Property(p => p.Outcome).HasConversion(OutcomeConverter).HasMaxLength(OutcomeMaxLength).IsRequired();
        builder.Property(p => p.Amount).HasColumnType("numeric").IsRequired();
        builder.Property(p => p.Currency).HasMaxLength(CurrencyLength).IsFixedLength().IsRequired();
        builder.Property(p => p.ProviderReference).HasMaxLength(Payment.ProviderReferenceMaxLength);
        builder.Property(p => p.ProviderKey).HasMaxLength(Payment.ProviderKeyMaxLength).IsRequired();
        builder.Property(p => p.RequestKey).HasMaxLength(Payment.RequestKeyMaxLength);
        builder.Property(p => p.DeclineReason).HasMaxLength(Payment.DeclineReasonMaxLength);
        builder.Property(p => p.AttemptedAt).IsRequired();
        builder.Property(p => p.CompletedAt);
        builder.Property(p => p.ChargePaymentId);
        builder.Ignore(p => p.IsInFlight);
        builder.Ignore(p => p.IsReversal);
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(p => p.TenantId)
            .HasConstraintName("fk_payments_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.OrderId, p.Kind, p.RequestKey })
            .IsUnique()
            .HasFilter("request_key IS NOT NULL AND outcome <> 'declined'")
            .HasDatabaseName(UniqueRequestKeyIndex);
        builder.HasIndex(p => p.OrderId).HasDatabaseName("ix_payments_order_id");

        // The settlement job's discovery: only attempts whose outcome is still open (feature 005, data-model.md "Indexes").
        builder.HasIndex(p => new { p.AttemptedAt, p.Id })
            .HasFilter("outcome IN ('pending', 'unknown')")
            .HasDatabaseName("ix_payments_in_flight");
    }
}

/// <summary>
/// Table <c>tickets</c> (data-model.md "Ticket"). The code is unique across every organizer; lookups by code still go
/// through the tenant filter (research R61).
/// </summary>
public sealed class TicketConfiguration : IEntityTypeConfiguration<Ticket>
{
    public const string UniqueCodeIndex = "ux_tickets_code";

    private const int ActorMaxLength = 100;

    private const int StatusMaxLength = 10;

    private static readonly ValueConverter<TicketStatus, string> StatusConverter =
        new(status => OrderEnumText.ToText(status), text => OrderEnumText.ParseTicketStatus(text));

    public void Configure(EntityTypeBuilder<Ticket> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("tickets", table => table.HasCheckConstraint("ck_tickets_status_values", "status IN ('valid', 'void')"));

        builder.HasKey(t => t.Id).HasName("pk_tickets");
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.OrderId).IsRequired();
        builder.Property(t => t.EventId).IsRequired();
        builder.Property(t => t.OrderLineId).IsRequired();
        builder.Property(t => t.Code).HasMaxLength(Ticket.CodeLength).IsRequired();
        builder.Property(t => t.Status).HasConversion(StatusConverter).HasMaxLength(StatusMaxLength).IsRequired();
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(t => t.TenantId)
            .HasConstraintName("fk_tickets_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Event>()
            .WithMany()
            .HasForeignKey(t => t.EventId)
            .HasConstraintName("fk_tickets_events_event_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<OrderLine>()
            .WithMany()
            .HasForeignKey(t => t.OrderLineId)
            .HasConstraintName("fk_tickets_order_lines_order_line_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(t => t.Code).IsUnique().HasDatabaseName(UniqueCodeIndex);
        builder.HasIndex(t => new { t.TenantId, t.EventId }).HasDatabaseName("ix_tickets_tenant_id_event_id");
    }
}

/// <summary>The version and actor stamp columns every order table shares (D06, D07).</summary>
internal static class OrderColumns
{
    public static void Stamps<T>(EntityTypeBuilder<T> builder, int actorMaxLength)
        where T : Domain.Common.Entity
    {
        builder.Property(e => e.Version).IsRequired().IsConcurrencyToken();
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.Property(e => e.CreatedBy).HasMaxLength(actorMaxLength).IsRequired();
        builder.Property(e => e.UpdatedAt).IsRequired();
        builder.Property(e => e.UpdatedBy).HasMaxLength(actorMaxLength).IsRequired();
    }
}
