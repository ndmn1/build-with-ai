using Acme.Ticketing.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>Table <c>job_leases</c> (data-model.md "JobLease"): one row per job name.</summary>
public sealed class JobLeaseConfiguration : IEntityTypeConfiguration<JobLease>
{
    public const string UniqueNameIndex = "ux_job_leases_name";

    private const int ActorMaxLength = 100;

    public void Configure(EntityTypeBuilder<JobLease> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("job_leases", table =>
        {
            table.HasCheckConstraint("ck_job_leases_last_result_values", "last_result IS NULL OR last_result IN ('success', 'failed', 'aborted')");
            table.HasCheckConstraint("ck_job_leases_consecutive_failures_range", "consecutive_failures >= 0");
        });

        builder.HasKey(l => l.Id).HasName("pk_job_leases");
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Name).HasMaxLength(JobLease.NameMaxLength).IsRequired();
        builder.Property(l => l.HolderId).HasMaxLength(JobLease.HolderIdMaxLength);
        builder.Property(l => l.LeaseExpiresAt).IsRequired();
        builder.Property(l => l.NextDueAt).IsRequired();
        builder.Property(l => l.LastStartedAt);
        builder.Property(l => l.LastFinishedAt);
        builder.Property(l => l.LastResult).HasMaxLength(JobLease.ResultMaxLength);
        builder.Property(l => l.ConsecutiveFailures).IsRequired();
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasIndex(l => l.Name).IsUnique().HasDatabaseName(UniqueNameIndex);
    }
}
