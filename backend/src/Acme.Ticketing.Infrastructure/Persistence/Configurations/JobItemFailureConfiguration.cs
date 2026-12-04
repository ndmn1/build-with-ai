using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>job_item_failures</c> (data-model.md "JobItemFailure"). Unique per organizer, job and item; the <c>Tenant</c>
/// named query filter comes from <see cref="TicketingDbContext"/>. <c>ItemId</c> has no foreign key.
/// </summary>
public sealed class JobItemFailureConfiguration : IEntityTypeConfiguration<JobItemFailure>
{
    public const string UniqueItemIndex = "ux_job_item_failures_tenant_id_job_name_item_id";

    private const int ActorMaxLength = 100;

    public void Configure(EntityTypeBuilder<JobItemFailure> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("job_item_failures", table =>
            table.HasCheckConstraint("ck_job_item_failures_consecutive_failures_range", "consecutive_failures >= 1"));

        builder.HasKey(f => f.Id).HasName("pk_job_item_failures");
        builder.Property(f => f.Id).ValueGeneratedNever();
        builder.Property(f => f.TenantId).IsRequired();
        builder.Property(f => f.JobName).HasMaxLength(JobItemFailure.JobNameMaxLength).IsRequired();
        builder.Property(f => f.ItemId).IsRequired();
        builder.Property(f => f.ConsecutiveFailures).IsRequired();
        builder.Property(f => f.NextAttemptAt).IsRequired();
        builder.Property(f => f.LastFailedAt).IsRequired();
        builder.Property(f => f.LastError).HasMaxLength(JobItemFailure.LastErrorMaxLength).IsRequired();
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(f => f.TenantId)
            .HasConstraintName("fk_job_item_failures_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(f => new { f.TenantId, f.JobName, f.ItemId }).IsUnique().HasDatabaseName(UniqueItemIndex);
    }
}
