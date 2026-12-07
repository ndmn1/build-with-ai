using Acme.Ticketing.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>outbox_messages</c> (feature 012 data-model.md). After insert only the relay's columns change: every business column
/// is ignored on update. The unpublished and published indexes are partial. Deleted only by the purge job.
/// </summary>
public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("outbox_messages", table =>
            table.HasCheckConstraint("ck_outbox_messages_payload_size", $"octet_length(payload) <= {OutboxMessage.PayloadMaxBytes}"));

        builder.HasKey(m => m.Id).HasName("pk_outbox_messages");
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.TenantId).IsRequired();
        builder.Property(m => m.Type).HasMaxLength(OutboxMessage.TypeMaxLength).IsRequired();
        builder.Property(m => m.Version).IsRequired();
        builder.Property(m => m.OccurredAt).IsRequired();
        builder.Property(m => m.CorrelationId).HasMaxLength(OutboxMessage.CorrelationIdMaxLength).IsRequired();
        builder.Property(m => m.Payload).HasColumnType("text").IsRequired();
        builder.Property(m => m.PublishedAt);
        builder.Property(m => m.ClaimedBy).HasMaxLength(OutboxMessage.ClaimedByMaxLength);
        builder.Property(m => m.ClaimedUntil);
        builder.Property(m => m.Attempts).IsRequired().HasDefaultValue(0);
        builder.Property(m => m.LastError).HasMaxLength(OutboxMessage.LastErrorMaxLength);

        foreach (var immutable in new[] { nameof(OutboxMessage.TenantId), nameof(OutboxMessage.Type), nameof(OutboxMessage.Version), nameof(OutboxMessage.OccurredAt), nameof(OutboxMessage.CorrelationId), nameof(OutboxMessage.Payload) })
        {
            builder.Property(immutable).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
        }

        builder.HasIndex(m => m.Id).HasDatabaseName("ix_outbox_unpublished").HasFilter("published_at IS NULL");
        builder.HasIndex(m => m.PublishedAt).HasDatabaseName("ix_outbox_published").HasFilter("published_at IS NOT NULL");
    }
}

/// <summary>Table <c>consumed_messages</c>: primary key (consumer, message id); the processed-at index serves the purge.</summary>
public sealed class ConsumedMessageConfiguration : IEntityTypeConfiguration<ConsumedMessage>
{
    public void Configure(EntityTypeBuilder<ConsumedMessage> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("consumed_messages");
        builder.HasKey(m => new { m.Consumer, m.MessageId }).HasName("pk_consumed_messages");
        builder.Property(m => m.Consumer).HasMaxLength(ConsumedMessage.ConsumerMaxLength).IsRequired();
        builder.Property(m => m.MessageId).ValueGeneratedNever();
        builder.Property(m => m.TenantId).IsRequired();
        builder.Property(m => m.ProcessedAt).IsRequired();
        builder.HasIndex(m => m.ProcessedAt).HasDatabaseName("ix_consumed_processed");
    }
}

/// <summary>Table <c>dead_events</c>: unique (consumer, message id), a dead-at index and a partial index of pending replays.</summary>
public sealed class DeadEventConfiguration : IEntityTypeConfiguration<DeadEventRow>
{
    public void Configure(EntityTypeBuilder<DeadEventRow> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("dead_events");
        builder.HasKey(d => d.Id).HasName("pk_dead_events");
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.TenantId).IsRequired();
        builder.Property(d => d.Consumer).HasMaxLength(ConsumedMessage.ConsumerMaxLength).IsRequired();
        builder.Property(d => d.MessageId).IsRequired();
        builder.Property(d => d.Type).HasMaxLength(OutboxMessage.TypeMaxLength).IsRequired();
        builder.Property(d => d.Reason).HasMaxLength(DeadEventRow.ReasonMaxLength).IsRequired();
        builder.Property(d => d.Attempts).IsRequired();
        builder.Property(d => d.DeadAt).IsRequired();
        builder.Property(d => d.ReplayRequestedAt);
        builder.Property(d => d.ReplayedAt);

        builder.HasIndex(d => new { d.Consumer, d.MessageId }).IsUnique().HasDatabaseName("ux_dead_events_consumer_message_id");
        builder.HasIndex(d => d.DeadAt).HasDatabaseName("ix_dead_events_dead_at");
        builder.HasIndex(d => d.ReplayRequestedAt)
            .HasDatabaseName("ix_dead_events_replay_pending")
            .HasFilter("replay_requested_at IS NOT NULL AND replayed_at IS NULL");
    }
}
