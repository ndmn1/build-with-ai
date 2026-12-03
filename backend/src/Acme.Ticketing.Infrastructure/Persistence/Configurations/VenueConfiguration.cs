using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Domain.Venues;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>venues</c> (data-model.md "Venue"; DAT-05). The <c>Tenant</c> named query filter comes from
/// <see cref="TicketingDbContext"/>; there is no soft-delete filter because venues are hard deleted. Names are unique
/// per organizer ignoring case through the stored generated column <c>normalized_name</c>, a shadow property that is
/// neither in the domain nor audited (research R41).
/// </summary>
public sealed class VenueConfiguration : IEntityTypeConfiguration<Venue>
{
    /// <summary>The shadow property of the generated <c>lower(name)</c> column.</summary>
    public const string NormalizedName = "NormalizedName";

    public const string UniqueNameIndex = "ux_venues_tenant_id_normalized_name";

    private const int ActorMaxLength = 100;

    public void Configure(EntityTypeBuilder<Venue> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("venues", table => table.HasCheckConstraint(
            "ck_venues_capacity_range",
            $"capacity BETWEEN {Venue.MinCapacity} AND {Venue.MaxCapacity}"));

        builder.HasKey(v => v.Id).HasName("pk_venues");
        builder.Property(v => v.Id).ValueGeneratedNever();
        builder.Property(v => v.TenantId).IsRequired();

        builder.Property(v => v.Name).HasMaxLength(Venue.NameMaxLength).IsRequired();
        builder.Property<string>(NormalizedName)
            .HasMaxLength(Venue.NameMaxLength)
            .HasComputedColumnSql("lower(name)", stored: true)
            .IsRequired();
        builder.Property(v => v.AddressLine1).HasMaxLength(Venue.AddressLineMaxLength).IsRequired();
        builder.Property(v => v.AddressLine2).HasMaxLength(Venue.AddressLineMaxLength);
        builder.Property(v => v.City).HasMaxLength(Venue.CityMaxLength).IsRequired();
        builder.Property(v => v.Region).HasMaxLength(Venue.RegionMaxLength);
        builder.Property(v => v.PostalCode).HasMaxLength(Venue.PostalCodeMaxLength);
        builder.Property(v => v.Country).HasMaxLength(Venue.CountryLength).IsFixedLength().IsRequired();
        builder.Property(v => v.TimeZone).HasMaxLength(Venue.TimeZoneMaxLength).IsRequired();
        builder.Property(v => v.Capacity).IsRequired();

        builder.Property(v => v.Version).IsRequired().IsConcurrencyToken();
        builder.Property(v => v.CreatedAt).IsRequired();
        builder.Property(v => v.CreatedBy).HasMaxLength(ActorMaxLength).IsRequired();
        builder.Property(v => v.UpdatedAt).IsRequired();
        builder.Property(v => v.UpdatedBy).HasMaxLength(ActorMaxLength).IsRequired();

        // Every venue belongs to a known organizer, which can't be removed while it owns venues.
        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(v => v.TenantId)
            .HasConstraintName("fk_venues_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        // Unique name per organizer ignoring case, also under races (FR-203); its tenant_id prefix also serves the
        // default name order and the organizer's foreign key. City filter/sort and created-time sort; ID is the tie-break.
        builder.HasIndex(nameof(Venue.TenantId), NormalizedName).IsUnique().HasDatabaseName(UniqueNameIndex);
        builder.HasIndex(v => new { v.TenantId, v.City, v.Id }).HasDatabaseName("ix_venues_tenant_id_city_id");
        builder.HasIndex(v => new { v.TenantId, v.CreatedAt, v.Id }).HasDatabaseName("ix_venues_tenant_id_created_at_id");
    }
}
