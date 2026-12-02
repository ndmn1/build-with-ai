using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Domain.TicketTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>ticket_types</c> (data-model.md "TicketType"; DAT-05). The relationship to its event is configured in
/// <see cref="EventConfiguration"/>, the aggregate root. The price is an unconstrained <c>numeric</c>, so the scale the
/// domain normalized to survives a round trip and an unchanged price never looks changed in audit records (R43).
/// </summary>
public sealed class TicketTypeConfiguration : IEntityTypeConfiguration<TicketType>
{
    public const string NormalizedName = "NormalizedName";

    public const string UniqueNameIndex = "ux_ticket_types_event_id_normalized_name";

    private const int ActorMaxLength = 100;

    private const int CurrencyLength = 3;

    public void Configure(EntityTypeBuilder<TicketType> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("ticket_types", table =>
        {
            // Scale 4 is CurrencyCodes.MaxMinorUnits (CLF, UYW); the domain allows no more than the currency's own.
            table.HasCheckConstraint("ck_ticket_types_price_range", "price >= 0 AND price <= 1000000 AND scale(price) <= 4");
            table.HasCheckConstraint("ck_ticket_types_currency_format", "currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint(
                "ck_ticket_types_quantity_range",
                $"quantity BETWEEN {TicketType.MinQuantity} AND {TicketType.MaxQuantity}");
            table.HasCheckConstraint(
                "ck_ticket_types_sales_period",
                "sales_starts_at IS NULL OR sales_ends_at IS NULL OR sales_ends_at > sales_starts_at");
        });

        builder.HasKey(t => t.Id).HasName("pk_ticket_types");

        // Assigned by the domain: a ticket type added through Event.TicketTypes with its key already set is inserted.
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.EventId).IsRequired();

        builder.Property(t => t.Name).HasMaxLength(TicketType.NameMaxLength).IsRequired();
        builder.Property<string>(NormalizedName)
            .HasMaxLength(TicketType.NameMaxLength)
            .HasComputedColumnSql("lower(name)", stored: true)
            .IsRequired();
        builder.Property(t => t.Description).HasMaxLength(TicketType.DescriptionMaxLength);
        builder.Property(t => t.Price).HasColumnType("numeric").IsRequired();
        builder.Property(t => t.Currency).HasMaxLength(CurrencyLength).IsFixedLength().IsRequired();
        builder.Property(t => t.Quantity).IsRequired();
        builder.Property(t => t.SalesStartsAt);
        builder.Property(t => t.SalesEndsAt);

        builder.Property(t => t.Version).IsRequired().IsConcurrencyToken();
        builder.Property(t => t.CreatedAt).IsRequired();
        builder.Property(t => t.CreatedBy).HasMaxLength(ActorMaxLength).IsRequired();
        builder.Property(t => t.UpdatedAt).IsRequired();
        builder.Property(t => t.UpdatedBy).HasMaxLength(ActorMaxLength).IsRequired();

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(t => t.TenantId)
            .HasConstraintName("fk_ticket_types_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        // Unique name per event ignoring case, also under races (FR-214); default list order (price, then ID).
        builder.HasIndex(nameof(TicketType.EventId), NormalizedName).IsUnique().HasDatabaseName(UniqueNameIndex);
        builder.HasIndex(t => new { t.EventId, t.Price, t.Id }).HasDatabaseName("ix_ticket_types_event_id_price_id");
    }
}
