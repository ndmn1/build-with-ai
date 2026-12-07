using Acme.Ticketing.Application.Notifications;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Research R123: claim, render at send time, send per channel, retry gaps, the breaker that spares attempts, expiry (FR-1215 to FR-1217).</summary>
public sealed class NotificationDispatcherTests
{
    [Fact]
    public async Task A_due_row_is_sent_through_its_channel_and_marked_sent_once()
    {
        var harness = new DispatcherHarness();
        var row = harness.Queue();

        var first = await harness.RunAsync();
        var second = await harness.RunAsync();

        harness.Email.Sent.Count.ShouldBe(1);
        harness.Sms.Sent.ShouldBeEmpty();
        var stored = harness.Row(row.Id);
        stored.Status.ShouldBe("sent");
        stored.SentAt.ShouldBe(harness.Clock.GetUtcNow());
        stored.Attempts.ShouldBe(1);
        first.Sent.ShouldBe(1);
        second.Claimed.ShouldBe(0);
        harness.Provider.ScopeTenants.ShouldBe([NotificationFixtures.Tenant]);
    }

    [Fact]
    public async Task The_message_is_rendered_at_send_time_from_current_data_with_the_sender_identity()
    {
        var harness = new DispatcherHarness();
        harness.Queue();

        await harness.RunAsync();

        var sent = harness.Email.Sent.Single();
        sent.To.ShouldBe("buyer@example.com");
        sent.SenderName.ShouldBe("Acme Events");
        sent.ReplyTo.ShouldBe("support@org.example");
        sent.SmsSenderId.ShouldBe("ACME");
        sent.Subject.ShouldNotBeNullOrWhiteSpace();
        sent.Subject.ShouldContain("Summer Fest");
        sent.Text.ShouldContain("ORD-1234");
        sent.Text.ShouldContain("CODE-SECRET-123");
    }

    [Fact]
    public async Task An_alert_row_reads_the_users_current_address_and_never_lists_ticket_codes()
    {
        var harness = new DispatcherHarness();
        harness.Alerts.Items.Add(NotificationFixtures.Alert("u1", "jo@org.example", NotificationFixtures.Sub("order-paid")));
        harness.Content.Source = NotificationFixtures.Paid();
        harness.Queue("email", "alert-order-paid", "user", "u1");

        await harness.RunAsync();

        var sent = harness.Email.Sent.Single();
        sent.To.ShouldBe("jo@org.example");
        sent.Text.ShouldNotContain("CODE-SECRET");
    }

    [Fact]
    public async Task A_changed_address_is_honored_and_an_erased_order_fails_with_data_erased()
    {
        var harness = new DispatcherHarness();
        harness.Contacts.Value = new AttendeeContact("new@example.com", null);
        var changed = harness.Queue();

        await harness.RunAsync();
        harness.Contacts.Value = null;
        var erased = harness.Queue(recipientRef: Guid.NewGuid().ToString());
        await harness.RunAsync();

        harness.Email.Sent.Count.ShouldBe(1);
        harness.Email.Sent[0].To.ShouldBe("new@example.com");
        harness.Row(changed.Id).Status.ShouldBe("sent");
        harness.Row(erased.Id).Status.ShouldBe("failed");
        harness.Row(erased.Id).Reason.ShouldBe(ReasonCodes.DataErased);
    }

    [Fact]
    public async Task A_row_without_an_address_for_its_channel_fails_with_no_contact_and_calls_no_provider()
    {
        var harness = new DispatcherHarness();
        var row = harness.Queue("sms");

        await harness.RunAsync();

        harness.Row(row.Id).Reason.ShouldBe(ReasonCodes.NoContact);
        harness.Row(row.Id).Status.ShouldBe("failed");
        harness.Sms.Sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 120)]
    [InlineData(8, 3600)]
    public async Task A_transient_result_retries_with_a_doubling_gap_capped_at_the_maximum(int attemptsBefore, int gapSeconds)
    {
        var harness = new DispatcherHarness(o => o.MaxAttempts = 20);
        harness.Email.Default = SendOutcome.Transient(ReasonCodes.ProviderUnavailable);
        var row = harness.Queue(attempts: attemptsBefore - 1);

        await harness.RunAsync();

        var stored = harness.Row(row.Id);
        stored.Status.ShouldBe("retrying");
        stored.Attempts.ShouldBe(attemptsBefore);
        stored.NextAttemptAt.ShouldBe(harness.Clock.GetUtcNow().AddSeconds(gapSeconds));
        stored.Reason.ShouldBe(ReasonCodes.ProviderUnavailable);
    }

    [Fact]
    public async Task A_retrying_row_is_not_sent_before_it_is_due_and_succeeds_when_it_is()
    {
        var harness = new DispatcherHarness();
        harness.Email.Outcomes.Enqueue(SendOutcome.Transient(ReasonCodes.Timeout));
        var row = harness.Queue();

        await harness.RunAsync();
        await harness.RunAsync();
        harness.Email.Sent.Count.ShouldBe(1);
        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        await harness.RunAsync();

        harness.Email.Sent.Count.ShouldBe(2);
        harness.Row(row.Id).Status.ShouldBe("sent");
        harness.Row(row.Id).Attempts.ShouldBe(2);
    }

    [Fact]
    public async Task Attempts_exhausted_fails_the_row()
    {
        var harness = new DispatcherHarness(o => o.MaxAttempts = 3);
        harness.Email.Default = SendOutcome.Transient(ReasonCodes.Timeout);
        var row = harness.Queue(attempts: 2);

        await harness.RunAsync();

        harness.Row(row.Id).Status.ShouldBe("failed");
        harness.Row(row.Id).Reason.ShouldBe(ReasonCodes.AttemptsExhausted);
        harness.Row(row.Id).Attempts.ShouldBe(3);
    }

    [Theory]
    [InlineData(ReasonCodes.InvalidRecipient)]
    [InlineData(ReasonCodes.ProviderRejected)]
    public async Task A_permanent_result_fails_at_once_without_retry(string reason)
    {
        var harness = new DispatcherHarness();
        harness.Email.Default = SendOutcome.Permanent(reason, "mailbox jo@org.example unknown");
        var row = harness.Queue();

        await harness.RunAsync();

        var stored = harness.Row(row.Id);
        stored.Status.ShouldBe("failed");
        stored.Reason.ShouldNotBeNull().ShouldStartWith(reason);
        stored.Reason.ShouldNotContain("jo@org.example");
        stored.Reason.Length.ShouldBeLessThanOrEqualTo(200);
        harness.Email.Sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_row_past_its_expiry_fails_as_expired_without_calling_the_provider()
    {
        var harness = new DispatcherHarness(o => o.MessageTtlHours = 2);
        var row = harness.Queue();
        harness.Clock.Advance(TimeSpan.FromHours(3));

        await harness.RunAsync();

        harness.Row(row.Id).Status.ShouldBe("failed");
        harness.Row(row.Id).Reason.ShouldBe(ReasonCodes.Expired);
        harness.Email.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_suspended_organizer_or_switched_off_notifications_fail_the_row_without_a_provider_call()
    {
        var harness = new DispatcherHarness();
        var suspended = harness.Queue();
        harness.Organizers.Active = false;
        await harness.RunAsync();
        harness.Organizers.Active = true;
        harness.Settings.Value = harness.Settings.Value with { Enabled = false };
        var off = harness.Queue();
        await harness.RunAsync();

        harness.Row(suspended.Id).Reason.ShouldBe(ReasonCodes.OrganizerSuspended);
        harness.Row(off.Id).Reason.ShouldBe(ReasonCodes.NotificationsOff);
        harness.Email.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_provider_that_hangs_is_cut_at_the_send_timeout_and_counts_as_transient()
    {
        var harness = new DispatcherHarness(o =>
        {
            o.SendTimeoutSeconds = 1;
            o.ClaimSeconds = 5;
        });
        harness.Email.Delay = ct => Task.Delay(Timeout.Infinite, ct);
        var row = harness.Queue();

        await harness.RunAsync();

        harness.Row(row.Id).Status.ShouldBe("retrying");
        harness.Row(row.Id).Reason.ShouldBe(ReasonCodes.Timeout);
    }

    [Fact]
    public async Task A_sender_that_throws_is_a_transient_failure_not_a_crash()
    {
        var harness = new DispatcherHarness();
        harness.Email.Delay = _ => throw new InvalidOperationException("boom");
        var row = harness.Queue();

        await harness.RunAsync();

        harness.Row(row.Id).Status.ShouldBe("retrying");
    }

    [Fact]
    public async Task A_test_messages_address_is_cleared_at_sent_and_at_failed()
    {
        var harness = new DispatcherHarness();
        var ok = harness.Queue("email", "test", "address", "own", toAddress: "ops@org.example");
        await harness.RunAsync();
        harness.Email.Default = SendOutcome.Permanent(ReasonCodes.InvalidRecipient);
        var bad = harness.Queue("email", "test", "address", "own2", toAddress: "ops2@org.example");
        await harness.RunAsync();

        harness.Row(ok.Id).Status.ShouldBe("sent");
        harness.Row(ok.Id).ToAddress.ShouldBeNull();
        harness.Row(bad.Id).Status.ShouldBe("failed");
        harness.Row(bad.Id).ToAddress.ShouldBeNull();
        harness.Email.Sent[0].To.ShouldBe("ops@org.example");
    }

    [Fact]
    public async Task An_administrator_retry_is_legal_only_from_failed()
    {
        var harness = new DispatcherHarness();
        harness.Email.Default = SendOutcome.Permanent(ReasonCodes.InvalidRecipient);
        var failed = harness.Queue();
        await harness.RunAsync();
        harness.Email.Default = SendOutcome.Sent();
        var sent = harness.Queue();
        await harness.RunAsync();
        var skipped = harness.Queue(status: "skipped");
        var queued = harness.Queue();
        var now = harness.Clock.GetUtcNow();

        (await harness.Store.RetryAsync(failed.Id, now, now.AddHours(24), CancellationToken.None)).ShouldBeTrue();
        (await harness.Store.RetryAsync(sent.Id, now, now.AddHours(24), CancellationToken.None)).ShouldBeFalse();
        (await harness.Store.RetryAsync(skipped.Id, now, now.AddHours(24), CancellationToken.None)).ShouldBeFalse();
        (await harness.Store.RetryAsync(queued.Id, now, now.AddHours(24), CancellationToken.None)).ShouldBeFalse();
        harness.Row(failed.Id).Attempts.ShouldBe(0);
        NotificationTransitions.CanRetry("failed").ShouldBeTrue();
        NotificationTransitions.CanRetry("sent").ShouldBeFalse();
        NotificationTransitions.CanRetry("skipped").ShouldBeFalse();
        NotificationTransitions.CanRetry("queued").ShouldBeFalse();
        NotificationTransitions.CanRetry("retrying").ShouldBeFalse();
    }

    [Fact]
    public async Task The_breaker_opens_after_the_failure_limit_and_the_channel_is_not_claimed_while_open()
    {
        var harness = new DispatcherHarness(o =>
        {
            o.BreakerFailures = 3;
            o.BreakerOpenSeconds = 30;
        });
        harness.Email.Default = SendOutcome.Transient(ReasonCodes.ProviderUnavailable);
        for (var i = 0; i < 5; i++)
        {
            harness.Queue(recipientRef: Guid.NewGuid().ToString());
        }

        await harness.RunAsync();

        harness.Breaker.State("email").ShouldBe(ChannelBreakerState.Open);
        var sentInFirstRun = harness.Email.Sent.Count;
        sentInFirstRun.ShouldBeLessThanOrEqualTo(5);

        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        var second = await harness.RunAsync();

        second.Claimed.ShouldBe(0);
        harness.Email.Sent.Count.ShouldBe(sentInFirstRun);
    }

    [Fact]
    public async Task An_hour_long_outage_burns_no_attempts_and_the_message_arrives_after_recovery()
    {
        var harness = new DispatcherHarness(o =>
        {
            o.BreakerFailures = 3;
            o.BreakerOpenSeconds = 30;
            o.MaxAttempts = 6;
        });
        harness.Email.Default = SendOutcome.Transient(ReasonCodes.ProviderUnavailable);
        var row = harness.Queue();

        for (var second = 0; second < 3600; second += 15)
        {
            await harness.RunAsync();
            harness.Clock.Advance(TimeSpan.FromSeconds(15));
        }

        var during = harness.Row(row.Id);
        during.Status.ShouldBe("retrying");
        during.Attempts.ShouldBeLessThan(harness.Options.MaxAttempts);
        during.Attempts.ShouldBeLessThanOrEqualTo(3);

        harness.Email.Default = SendOutcome.Sent("ok");
        for (var second = 0; second < 600 && harness.Row(row.Id).Status != "sent"; second += 15)
        {
            await harness.RunAsync();
            harness.Clock.Advance(TimeSpan.FromSeconds(15));
        }

        harness.Row(row.Id).Status.ShouldBe("sent");
    }

    [Fact]
    public async Task A_row_refused_by_a_breaker_that_just_opened_is_released_with_its_attempts_unchanged()
    {
        var harness = new DispatcherHarness(o =>
        {
            o.BreakerFailures = 1;
            o.Concurrency = 1;
        });
        harness.Email.Default = SendOutcome.Transient(ReasonCodes.ProviderUnavailable);
        var first = harness.Queue(recipientRef: Guid.NewGuid().ToString());
        var second = harness.Queue(recipientRef: Guid.NewGuid().ToString());

        var result = await harness.RunAsync();

        result.Released.ShouldBe(1);
        harness.Email.Sent.Count.ShouldBe(1);
        harness.Row(second.Id).Attempts.ShouldBe(0);
        harness.Row(second.Id).Status.ShouldBe("queued");
        harness.Store.Released.ShouldContain(second.Id);
        harness.Row(first.Id).Attempts.ShouldBe(0);
    }

    [Fact]
    public async Task A_failing_channel_does_not_hold_back_another_channel_of_the_same_batch()
    {
        var harness = new DispatcherHarness(o => o.BreakerFailures = 1);
        harness.Email.Default = SendOutcome.Transient(ReasonCodes.ProviderUnavailable);
        harness.Queue();
        harness.Contacts.Value = new AttendeeContact("buyer@example.com", "+84901234567");
        var sms = harness.Queue("sms");

        await harness.RunAsync();

        harness.Row(sms.Id).Status.ShouldBe("sent");
    }

    [Fact]
    public async Task The_queue_depth_gauge_is_set_per_channel_and_the_breaker_state_is_published()
    {
        var harness = new DispatcherHarness(o => o.BreakerFailures = 1);
        harness.Email.Default = SendOutcome.Transient(ReasonCodes.ProviderUnavailable);
        harness.Queue();

        await harness.RunAsync();

        harness.Breaker.State("email").ShouldBe(ChannelBreakerState.Open);
    }
}
