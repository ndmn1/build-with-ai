using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Infrastructure.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Ticketing.Infrastructure.Persistence.Configurations;

/// <summary>Table <c>notification_settings</c>: one row per organizer (unique <c>tenant_id</c>).</summary>
public sealed class NotificationSettingsConfiguration : IEntityTypeConfiguration<NotificationSettings>
{
    private const int ActorMaxLength = 100;

    public void Configure(EntityTypeBuilder<NotificationSettings> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("notification_settings");
        builder.HasKey(s => s.Id).HasName("pk_notification_settings");
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.TenantId).IsRequired();
        builder.Property(s => s.Enabled).IsRequired().HasDefaultValue(false);
        builder.Property(s => s.Language).HasMaxLength(NotificationSettings.LanguageMaxLength).IsRequired().HasDefaultValue(NotificationSettings.DefaultLanguage);
        builder.Property(s => s.SenderName).HasMaxLength(NotificationSettings.SenderNameMaxLength);
        builder.Property(s => s.ReplyTo).HasMaxLength(NotificationSettings.ReplyToMaxLength);
        builder.Property(s => s.SmsSenderId).HasMaxLength(NotificationSettings.SmsSenderIdMaxLength);
        builder.Property(s => s.AttendeeEmail).IsRequired().HasDefaultValue(true);
        builder.Property(s => s.AttendeeSms).IsRequired().HasDefaultValue(false);
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(s => s.TenantId)
            .HasConstraintName("fk_notification_settings_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(s => s.TenantId).IsUnique().HasDatabaseName("ux_notification_settings_tenant_id");
    }
}

/// <summary>Tables <c>alert_preferences</c> (unique per organizer and user) and the owned <c>alert_subscriptions</c> (cascade delete).</summary>
public sealed class AlertPreferenceConfiguration : IEntityTypeConfiguration<AlertPreference>
{
    private const int ActorMaxLength = 100;

    public void Configure(EntityTypeBuilder<AlertPreference> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("alert_preferences");
        builder.HasKey(p => p.Id).HasName("pk_alert_preferences");
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.TenantId).IsRequired();
        builder.Property(p => p.UserId).HasMaxLength(AlertPreference.UserIdMaxLength).IsRequired();
        builder.Property(p => p.Email).HasMaxLength(ChannelRules.EmailMaxLength);
        builder.Property(p => p.Phone).HasMaxLength(ChannelRules.PhoneMaxLength);
        OrderColumns.Stamps(builder, ActorMaxLength);

        builder.HasOne<Organizer>()
            .WithMany()
            .HasForeignKey(p => p.TenantId)
            .HasConstraintName("fk_alert_preferences_organizers_tenant_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.TenantId, p.UserId }).IsUnique().HasDatabaseName("ux_alert_preferences_tenant_id_user_id");

        builder.OwnsMany(p => p.Subscriptions, owned =>
        {
            owned.ToTable("alert_subscriptions");
            owned.WithOwner().HasForeignKey("AlertPreferenceId").HasConstraintName("fk_alert_subscriptions_alert_preferences_alert_preference_id");
            owned.Property<Guid>("AlertPreferenceId");
            owned.HasKey("AlertPreferenceId", nameof(AlertSubscription.Kind), nameof(AlertSubscription.Channel)).HasName("pk_alert_subscriptions");
            owned.Property(s => s.Kind).HasMaxLength(20).IsRequired();
            owned.Property(s => s.Channel).HasMaxLength(ChannelRules.ChannelMaxLength).IsRequired();
            owned.Property(s => s.ChangeKinds).HasMaxLength(100);
        });
        builder.Navigation(p => p.Subscriptions).HasField("_subscriptions").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>Table <c>notification_messages</c>: the idempotent plan (unique with <c>coalesce</c>, added in the migration), the due index and the list index.</summary>
public sealed class NotificationMessageConfiguration : IEntityTypeConfiguration<NotificationMessageRow>
{
    public const string UniquePlanIndex = "ux_notification_messages_plan";

    public void Configure(EntityTypeBuilder<NotificationMessageRow> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("notification_messages");
        builder.HasKey(m => m.Id).HasName("pk_notification_messages");
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.TenantId).IsRequired();
        builder.Property(m => m.EventMessageId);
        builder.Property(m => m.Kind).HasMaxLength(NotificationMessageRow.KindMaxLength).IsRequired();
        builder.Property(m => m.Channel).HasMaxLength(NotificationMessageRow.ChannelMaxLength).IsRequired();
        builder.Property(m => m.RecipientKind).HasMaxLength(NotificationMessageRow.RecipientKindMaxLength).IsRequired();
        builder.Property(m => m.RecipientRef).HasMaxLength(NotificationMessageRow.RecipientRefMaxLength).IsRequired();
        builder.Property(m => m.RecipientMasked).HasMaxLength(NotificationMessageRow.RecipientMaskedMaxLength).IsRequired();
        builder.Property(m => m.DedupeKey).HasMaxLength(NotificationMessageRow.DedupeKeyMaxLength).IsRequired();
        builder.Property(m => m.ToAddress).HasMaxLength(NotificationMessageRow.ToAddressMaxLength);
        builder.Property(m => m.Status).HasMaxLength(NotificationMessageRow.StatusMaxLength).IsRequired();
        builder.Property(m => m.Attempts).IsRequired().HasDefaultValue(0);
        builder.Property(m => m.NextAttemptAt).IsRequired();
        builder.Property(m => m.ClaimedBy).HasMaxLength(NotificationMessageRow.ClaimedByMaxLength);
        builder.Property(m => m.ClaimedUntil);
        builder.Property(m => m.Reason).HasMaxLength(NotificationMessageRow.ReasonMaxLength);
        builder.Property(m => m.CreatedAt).IsRequired();
        builder.Property(m => m.UpdatedAt).IsRequired();
        builder.Property(m => m.SentAt);
        builder.Property(m => m.ExpiresAt).IsRequired();

        builder.HasIndex(m => m.NextAttemptAt)
            .HasDatabaseName("ix_notification_due")
            .HasFilter("status IN ('queued', 'retrying')");
        builder.HasIndex(m => new { m.TenantId, m.CreatedAt, m.Id })
            .IsDescending(false, true, false)
            .HasDatabaseName("ix_notification_tenant_created");
        builder.HasIndex(m => new { m.TenantId, m.Status }).HasDatabaseName("ix_notification_messages_tenant_id_status");
    }
}

/// <summary>Table <c>notification_daily_counts</c>: primary key (tenant, UTC day).</summary>
public sealed class NotificationDailyCountConfiguration : IEntityTypeConfiguration<NotificationDailyCount>
{
    public void Configure(EntityTypeBuilder<NotificationDailyCount> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("notification_daily_counts");
        builder.HasKey(c => new { c.TenantId, c.Day }).HasName("pk_notification_daily_counts");
        builder.Property(c => c.Day).HasColumnType("date");
        builder.Property(c => c.Count).IsRequired();
    }
}

/// <summary>Table <c>sold_out_marks</c>: primary key (tenant, ticket type); no foreign key.</summary>
public sealed class SoldOutMarkConfiguration : IEntityTypeConfiguration<SoldOutMark>
{
    public void Configure(EntityTypeBuilder<SoldOutMark> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable("sold_out_marks");
        builder.HasKey(m => new { m.TenantId, m.TicketTypeId }).HasName("pk_sold_out_marks");
        builder.Property(m => m.Since).IsRequired();
    }
}
