using Acme.Ticketing.Domain.Organizers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>organizers</c> (data-model.md "Organizer"; DAT-05). The organizer is the tenant, so it has no
/// tenant filter, and it is never deleted, so it has no soft-delete filter.
/// </summary>
public sealed class OrganizerConfiguration : IEntityTypeConfiguration<Organizer>
{
    private const int ActorMaxLength = 100;
    private const int StatusMaxLength = 20;

    public void Configure(EntityTypeBuilder<Organizer> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("organizers", table => table.HasCheckConstraint(
            "ck_organizers_status",
            $"status IN ('{nameof(OrganizerStatus.Active)}', '{nameof(OrganizerStatus.Suspended)}')"));

        builder.HasKey(o => o.Id).HasName("pk_organizers");

        // The ID is the identity provider's tenant_id value, assigned by whoever adds the organizer.
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.Name).HasMaxLength(Organizer.NameMaxLength).IsRequired();
        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(StatusMaxLength).IsRequired();

        builder.Property(o => o.Version).IsRequired().IsConcurrencyToken();
        builder.Property(o => o.CreatedAt).IsRequired();
        builder.Property(o => o.CreatedBy).HasMaxLength(ActorMaxLength).IsRequired();
        builder.Property(o => o.UpdatedAt).IsRequired();
        builder.Property(o => o.UpdatedBy).HasMaxLength(ActorMaxLength).IsRequired();
    }
}
