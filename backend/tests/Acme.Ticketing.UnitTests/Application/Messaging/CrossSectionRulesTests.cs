using Acme.Ticketing.Application.Live;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Application.Notifications;

namespace Acme.Ticketing.UnitTests.Application.Messaging;

/// <summary>Contracts/settings.md "Cross-section rules": one place, messages naming both keys (FR-1230).</summary>
public sealed class CrossSectionRulesTests
{
    private static MessagingOptions Messaging(Action<MessagingOptions>? change = null)
    {
        var options = new MessagingOptions { Enabled = true, Provider = "Memory" };
        change?.Invoke(options);
        return options;
    }

    [Fact]
    public void Everything_off_has_no_failure() =>
        CrossSectionRules.Check(new MessagingOptions(), new NotificationOptions(), new LiveOptions()).ShouldBeEmpty();

    [Fact]
    public void Defaults_with_messaging_on_have_no_failure() =>
        CrossSectionRules.Check(Messaging(), new NotificationOptions { Enabled = true }, new LiveOptions { Enabled = true }).ShouldBeEmpty();

    [Fact]
    public void Notifications_on_with_messaging_off_names_both_keys()
    {
        var failures = CrossSectionRules.Check(new MessagingOptions(), new NotificationOptions { Enabled = true }, new LiveOptions());

        failures.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            f => f.ShouldContain("Notifications:Enabled"),
            f => f.ShouldContain("Messaging:Enabled"));
    }

    [Fact]
    public void Live_on_with_messaging_off_names_both_keys()
    {
        var failures = CrossSectionRules.Check(new MessagingOptions(), new NotificationOptions(), new LiveOptions { Enabled = true });

        failures.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            f => f.ShouldContain("Live:Enabled"),
            f => f.ShouldContain("Messaging:Enabled"));
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(5, 6)]
    public void The_claim_period_must_exceed_the_publish_timeout(int claimSeconds, int timeoutSeconds)
    {
        var messaging = Messaging(o =>
        {
            o.Outbox.ClaimSeconds = claimSeconds;
            o.RabbitMq.PublishTimeoutMilliseconds = timeoutSeconds * 1000;
        });

        var failures = CrossSectionRules.Check(messaging, new NotificationOptions(), new LiveOptions());

        failures.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            f => f.ShouldContain("Messaging:Outbox:ClaimSeconds"),
            f => f.ShouldContain("Messaging:RabbitMq:PublishTimeoutMilliseconds"));
    }

    [Fact]
    public void A_claim_period_above_the_timeout_is_valid() =>
        CrossSectionRules.Check(Messaging(o => { o.Outbox.ClaimSeconds = 11; o.RabbitMq.PublishTimeoutMilliseconds = 10_000; }), new NotificationOptions(), new LiveOptions()).ShouldBeEmpty();

    [Fact]
    public void Consumed_retention_below_the_outbox_retention_names_both_keys()
    {
        var messaging = Messaging(o =>
        {
            o.Outbox.RetentionDays = 10;
            o.Consumers.ConsumedRetentionDays = 9;
        });

        var failures = CrossSectionRules.Check(messaging, new NotificationOptions(), new LiveOptions());

        failures.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            f => f.ShouldContain("Messaging:Consumers:ConsumedRetentionDays"),
            f => f.ShouldContain("Messaging:Outbox:RetentionDays"));
    }

    [Fact]
    public void Equal_retentions_are_valid() =>
        CrossSectionRules.Check(Messaging(o => { o.Outbox.RetentionDays = 10; o.Consumers.ConsumedRetentionDays = 10; }), new NotificationOptions(), new LiveOptions()).ShouldBeEmpty();

    [Fact]
    public void Messaging_rules_are_not_checked_while_messaging_is_off()
    {
        var messaging = new MessagingOptions { Enabled = false };
        messaging.Outbox.RetentionDays = 10;
        messaging.Consumers.ConsumedRetentionDays = 1;

        CrossSectionRules.Check(messaging, new NotificationOptions(), new LiveOptions()).ShouldBeEmpty();
    }

    [Fact]
    public void Workers_off_with_notifications_on_is_allowed() =>
        CrossSectionRules.Check(Messaging(o => o.WorkersEnabled = false), new NotificationOptions { Enabled = true }, new LiveOptions()).ShouldBeEmpty();

    [Fact]
    public void A_failure_never_contains_a_connection_string()
    {
        var messaging = Messaging(o =>
        {
            o.RabbitMq.ConnectionString = "amqp://u:topsecret@h/";
            o.Outbox.RetentionDays = 10;
            o.Consumers.ConsumedRetentionDays = 1;
        });

        string.Join('\n', CrossSectionRules.Check(messaging, new NotificationOptions(), new LiveOptions())).ShouldNotContain("topsecret");
    }
}
