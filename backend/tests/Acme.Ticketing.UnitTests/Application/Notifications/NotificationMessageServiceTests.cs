using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.UnitTests.Application.Events;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Feature 012 US4 scenario 6 and FR-1220, FR-1222: test messages, the daily cap and the retry rule.</summary>
public sealed class NotificationMessageServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _clock = NotificationFixtures.Clock();
    private readonly FakeStore _store = new();
    private readonly FakeSettings _settings = new();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly ITenantContext _tenant = Substitute.For<ITenantContext>();
    private readonly NotificationMessageService _service;

    public NotificationMessageServiceTests()
    {
        _unitOfWork.PassThroughTransactions<NotificationMessageResponse>();
        _tenant.TenantId.Returns(NotificationFixtures.Tenant);
        _service = NewService(Options.Create(NotificationFixtures.NewOptions()));
    }

    private NotificationMessageService NewService(IOptions<NotificationOptions> options) => new(
        _store,
        _settings,
        new ChannelRegistry([new FakeSender("email"), new FakeSender("sms")]),
        new DailyCapGate(_store, options, _clock),
        _tenant,
        _unitOfWork,
        options,
        _clock);

    private NotificationMessage Failed(string toAddress = "", string status = NotificationStatus.Failed) => new(
        Guid.CreateVersion7(), NotificationFixtures.Tenant, Guid.CreateVersion7(), "alert-order-paid", "email", RecipientKinds.User, "jo", "j***@o***.example",
        "key-" + Guid.CreateVersion7(), toAddress.Length == 0 ? null : toAddress, status, 6, _clock.GetUtcNow(), "attempts-exhausted", _clock.GetUtcNow().AddHours(-1), null, _clock.GetUtcNow().AddHours(1));

    [Fact]
    public async Task A_test_message_is_queued_with_the_address_kept_only_for_the_test_and_the_recipient_masked()
    {
        var response = await _service.QueueTestAsync(new QueueTestMessageCommand("email", "ops@organizer.example"), Token);

        response.Kind.ShouldBe("test");
        response.Status.ShouldBe("queued");
        response.Attempts.ShouldBe(0);
        response.Recipient.ShouldBe("o***@o***.example");
        var row = _store.Rows.Single();
        row.ToAddress.ShouldBe("ops@organizer.example");
        row.RecipientKind.ShouldBe(RecipientKinds.Address);
        row.RecipientRef.ShouldNotContain("ops@organizer.example");
        row.TenantId.ShouldBe(NotificationFixtures.Tenant);
        row.EventMessageId.ShouldBeNull();
        row.NextAttemptAt.ShouldBe(row.CreatedAt);
        row.ExpiresAt.ShouldBe(row.CreatedAt.AddHours(24));
    }

    [Fact]
    public async Task A_test_message_counts_toward_the_daily_cap_and_over_it_is_a_recorded_skip_without_the_address()
    {
        var capped = NotificationFixtures.NewOptions(o => o.DailyCapPerOrganizer = 1);
        var service = NewService(Options.Create(capped));

        var first = await service.QueueTestAsync(new QueueTestMessageCommand("email", "ops@organizer.example"), Token);
        var second = await service.QueueTestAsync(new QueueTestMessageCommand("email", "ops@organizer.example"), Token);

        first.Status.ShouldBe("queued");
        second.Status.ShouldBe("skipped");
        second.Reason.ShouldBe("daily-cap");
        _store.Counts.Values.Single().ShouldBe(1);
        _store.Rows.Single(r => r.Status == NotificationStatus.Skipped).ToAddress.ShouldBeNull();
    }

    [Fact]
    public async Task A_test_message_is_refused_with_notifications_off_while_the_organizers_notifications_are_off()
    {
        _settings.Value = _settings.Value with { Enabled = false };

        await Should.ThrowAsync<NotificationsOffException>(() => _service.QueueTestAsync(new QueueTestMessageCommand("email", "ops@organizer.example"), Token));

        _store.Rows.ShouldBeEmpty();
        _store.Counts.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_test_message_is_refused_with_notifications_off_while_the_service_switch_is_off()
    {
        var off = NewService(Options.Create(new NotificationOptions { Enabled = false }));

        await Should.ThrowAsync<NotificationsOffException>(() => off.QueueTestAsync(new QueueTestMessageCommand("email", "ops@organizer.example"), Token));
    }

    [Theory]
    [InlineData("fax", "ops@organizer.example", "channel")]
    [InlineData("email", "not-an-address", "to")]
    [InlineData("sms", "ops@organizer.example", "to")]
    public async Task A_test_message_for_an_unknown_channel_or_an_address_that_does_not_suit_it_is_a_validation_error(string channel, string to, string field)
    {
        var error = await Should.ThrowAsync<DomainValidationException>(() => _service.QueueTestAsync(new QueueTestMessageCommand(channel, to), Token));

        error.Field.ShouldBe(field);
        _store.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Retry_of_a_failed_message_makes_it_queued_with_attempts_reset_and_the_expiry_extended()
    {
        var failed = Failed();
        _store.Rows.Add(failed);

        var response = await _service.RetryAsync(failed.Id, Token);

        response.Status.ShouldBe("queued");
        response.Attempts.ShouldBe(0);
        _store.Rows.Single().ExpiresAt.ShouldBe(_clock.GetUtcNow().AddHours(24));
    }

    [Theory]
    [InlineData(NotificationStatus.Sent)]
    [InlineData(NotificationStatus.Skipped)]
    [InlineData(NotificationStatus.Queued)]
    [InlineData(NotificationStatus.Retrying)]
    public async Task Retry_of_any_other_status_is_not_retryable_and_changes_nothing(string status)
    {
        var message = Failed(status: status);
        _store.Rows.Add(message);

        var refused = await Should.ThrowAsync<NotificationNotRetryableException>(() => _service.RetryAsync(message.Id, Token));

        refused.Status.ShouldBe(status);
        _store.Rows.Single().Status.ShouldBe(status);
    }

    [Fact]
    public async Task A_second_retry_finds_queued_and_is_not_retryable()
    {
        var failed = Failed();
        _store.Rows.Add(failed);
        await _service.RetryAsync(failed.Id, Token);

        var second = await Should.ThrowAsync<NotificationNotRetryableException>(() => _service.RetryAsync(failed.Id, Token));

        second.Status.ShouldBe("queued");
    }

    [Fact]
    public async Task Retry_and_get_of_an_unknown_message_are_404()
    {
        await Should.ThrowAsync<NotFoundException>(() => _service.RetryAsync(Guid.NewGuid(), Token));
        await Should.ThrowAsync<NotFoundException>(() => _service.GetAsync(Guid.NewGuid(), Token));
    }

    [Fact]
    public async Task Get_and_list_return_only_the_masked_recipient()
    {
        var message = Failed(toAddress: "secret@organizer.example");
        _store.Rows.Add(message);

        var one = await _service.GetAsync(message.Id, Token);
        var page = await _service.ListAsync(new NotificationListQuery(null, null, null, null, null, "createdAt", true, 1, 20), Token);

        one.Recipient.ShouldBe("j***@o***.example");
        page.Items.Single().Recipient.ShouldBe("j***@o***.example");
        System.Text.Json.JsonSerializer.Serialize(page.Items).ShouldNotContain("secret@organizer.example");
    }
}
