using Acme.Ticketing.Api.Contracts.Notifications;
using Acme.Ticketing.Application.Notifications;
using FluentValidation.Results;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// Feature 012 US4 scenario 5 (T090): the validation rules of contracts/notifications-api.md for the settings, alert preference and test
/// message bodies and the message list query. Each failure names its field. The validators live in the Api, so these tests run here
/// (no host, no database).
/// </summary>
public sealed class NotificationRequestValidatorTests
{
    private static readonly ChannelRegistry Channels = new([new Sender("email"), new Sender("sms")]);

    private static readonly UpdateNotificationSettingsRequestValidator Settings = new();
    private static readonly PutAlertPreferenceRequestValidator Preferences = new(Channels);
    private static readonly QueueTestMessageRequestValidator TestMessages = new(Channels);
    private static readonly ListNotificationMessagesRequestValidator MessageList = new();

    private static UpdateNotificationSettingsRequest ValidSettings() =>
        new(true, "en", "Acme Events", "support@organizer.example", "ACME", new AttendeeConfirmationsRequest(true, false), 0);

    private static PutAlertPreferenceRequest ValidPreference(params AlertSubscriptionItemRequest[] subscriptions) =>
        new("jo@organizer.example", "+84901234567", subscriptions.Length == 0 ? [new AlertSubscriptionItemRequest("order-paid", "email", null)] : subscriptions, 0);

    private static string[] Fields(ValidationResult result) => [.. result.Errors.Select(e => Api.Infrastructure.FieldNames.ToCamelCase(e.PropertyName)).Distinct()];

    [Fact]
    public void A_valid_settings_body_passes_and_sms_confirmations_are_accepted()
    {
        Settings.Validate(ValidSettings()).IsValid.ShouldBeTrue();
        Settings.Validate(ValidSettings() with { AttendeeConfirmations = new AttendeeConfirmationsRequest(true, true), SenderName = null, ReplyTo = null, SmsSenderId = null, Version = null })
            .IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("language", "xx")]
    [InlineData("language", "")]
    [InlineData("senderName", "Acme\u0007Events")]
    [InlineData("replyTo", "not-an-email")]
    [InlineData("smsSenderId", "1ACME")]
    [InlineData("smsSenderId", "AB")]
    [InlineData("smsSenderId", "ABCDEFGHIJKL")]
    [InlineData("smsSenderId", "AC ME")]
    public void A_settings_field_that_breaks_its_rule_is_named_in_the_failure(string field, string value)
    {
        var request = field switch
        {
            "language" => ValidSettings() with { Language = value },
            "senderName" => ValidSettings() with { SenderName = value },
            "replyTo" => ValidSettings() with { ReplyTo = value },
            _ => ValidSettings() with { SmsSenderId = value },
        };

        Fields(Settings.Validate(request)).ShouldBe([field]);
    }

    [Fact]
    public void A_sender_name_over_100_characters_and_a_reply_to_over_254_fail()
    {
        Fields(Settings.Validate(ValidSettings() with { SenderName = new string('a', 101) })).ShouldBe(["senderName"]);
        Fields(Settings.Validate(ValidSettings() with { ReplyTo = new string('a', 250) + "@x.example" })).ShouldBe(["replyTo"]);
    }

    [Fact]
    public void Missing_required_settings_members_and_a_negative_version_are_named()
    {
        var result = Settings.Validate(new UpdateNotificationSettingsRequest(null, null, null, null, null, null, -1));

        Fields(result).ShouldBe(["enabled", "language", "attendeeConfirmations", "version"], ignoreOrder: true);
        Fields(Settings.Validate(ValidSettings() with { AttendeeConfirmations = new AttendeeConfirmationsRequest(null, null) }))
            .ShouldBe(["attendeeConfirmations.email", "attendeeConfirmations.sms"], ignoreOrder: true);
    }

    [Fact]
    public void A_valid_alert_preference_passes_including_change_kinds_for_event_changed()
    {
        var request = ValidPreference(
            new AlertSubscriptionItemRequest("order-paid", "email", null),
            new AlertSubscriptionItemRequest("order-refunded", "sms", null),
            new AlertSubscriptionItemRequest("event-changed", "email", ["price", "capacity"]),
            new AlertSubscriptionItemRequest("sold-out", "email", []));

        Preferences.Validate(request).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void An_unknown_kind_or_channel_is_named_with_its_index()
    {
        var result = Preferences.Validate(ValidPreference(new AlertSubscriptionItemRequest("order-teleported", "email", null), new AlertSubscriptionItemRequest("order-paid", "fax", null)));

        Fields(result).ShouldBe(["subscriptions[0].kind", "subscriptions[1].channel"], ignoreOrder: true);
    }

    [Fact]
    public void A_channel_without_its_address_is_named_on_the_subscription_channel()
    {
        var noEmail = ValidPreference(new AlertSubscriptionItemRequest("order-paid", "email", null)) with { Email = null };
        var noPhone = ValidPreference(new AlertSubscriptionItemRequest("order-paid", "sms", null)) with { Phone = null };

        Fields(Preferences.Validate(noEmail)).ShouldBe(["subscriptions[0].channel"]);
        Fields(Preferences.Validate(noPhone)).ShouldBe(["subscriptions[0].channel"]);
    }

    [Theory]
    [InlineData("84901234567")]
    [InlineData("+1234567")]
    [InlineData("+1234567890123456")]
    [InlineData("+84 901 234 567")]
    public void A_phone_that_is_not_e164_fails(string phone)
    {
        Fields(Preferences.Validate(ValidPreference() with { Phone = phone })).ShouldBe(["phone"]);
    }

    [Fact]
    public void An_invalid_email_fails()
    {
        Fields(Preferences.Validate(ValidPreference() with { Email = "jo@" })).ShouldBe(["email"]);
    }

    [Fact]
    public void Change_kinds_are_only_for_event_changed_and_must_be_known()
    {
        Fields(Preferences.Validate(ValidPreference(new AlertSubscriptionItemRequest("order-paid", "email", ["price"])))).ShouldBe(["subscriptions[0].changeKinds"]);
        Fields(Preferences.Validate(ValidPreference(new AlertSubscriptionItemRequest("event-changed", "email", ["price", "weather"])))).ShouldBe(["subscriptions[0].changeKinds"]);
    }

    [Fact]
    public void More_than_24_subscriptions_and_duplicates_fail()
    {
        var kinds = new[] { "order-paid", "order-cancelled", "order-refunded", "order-expired", "event-changed", "sold-out" };
        var many = kinds.SelectMany(k => new[] { "email", "sms" }.Select(c => new AlertSubscriptionItemRequest(k, c, null))).ToArray();
        many.Length.ShouldBe(12);

        Preferences.Validate(ValidPreference(many)).IsValid.ShouldBeTrue();
        var tooMany = Enumerable.Range(0, 25).Select(_ => new AlertSubscriptionItemRequest("order-paid", "email", null)).ToArray();
        var result = Preferences.Validate(ValidPreference(tooMany));
        result.Errors.ShouldContain(e => e.PropertyName == "Subscriptions" && e.ErrorMessage.Contains("24", StringComparison.Ordinal));

        var duplicate = Preferences.Validate(ValidPreference(new AlertSubscriptionItemRequest("order-paid", "email", null), new AlertSubscriptionItemRequest("order-paid", "email", null)));
        Fields(duplicate).ShouldBe(["subscriptions"]);
    }

    [Fact]
    public void Subscriptions_are_required_but_may_be_empty()
    {
        Fields(Preferences.Validate(new PutAlertPreferenceRequest(null, null, null, 0))).ShouldBe(["subscriptions"]);
        Preferences.Validate(new PutAlertPreferenceRequest(null, null, [], 0)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void A_negative_preference_version_fails()
    {
        Fields(Preferences.Validate(ValidPreference() with { Version = -3 })).ShouldBe(["version"]);
    }

    [Fact]
    public void The_alert_preference_never_prints_its_addresses()
    {
        var text = ValidPreference().ToString();

        text.ShouldNotContain("jo@organizer.example");
        text.ShouldNotContain("+84901234567");
    }

    [Fact]
    public void A_valid_test_message_passes_for_email_and_sms()
    {
        TestMessages.Validate(new QueueTestMessageRequest("email", "ops@organizer.example")).IsValid.ShouldBeTrue();
        TestMessages.Validate(new QueueTestMessageRequest("sms", "+84901234567")).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("fax", "ops@organizer.example", "channel")]
    [InlineData(null, "ops@organizer.example", "channel")]
    [InlineData("email", "ops", "to")]
    [InlineData("email", "", "to")]
    [InlineData("email", null, "to")]
    [InlineData("sms", "ops@organizer.example", "to")]
    [InlineData("sms", "0901234567", "to")]
    public void A_test_message_with_a_bad_channel_or_an_address_that_does_not_suit_it_names_the_field(string? channel, string? to, string field)
    {
        Fields(TestMessages.Validate(new QueueTestMessageRequest(channel, to))).ShouldContain(field);
    }

    [Fact]
    public void The_test_message_never_prints_its_address()
    {
        new QueueTestMessageRequest("email", "ops@organizer.example").ToString().ShouldNotContain("ops@organizer.example");
    }

    [Fact]
    public void The_message_list_accepts_the_documented_filters_and_sorts()
    {
        var request = new ListNotificationMessagesRequest
        {
            Status = "failed",
            Channel = "email",
            Kind = "alert-order-paid",
            CreatedFrom = DateTimeOffset.Parse("2027-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            CreatedTo = DateTimeOffset.Parse("2027-02-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            Sort = "-status",
        };

        MessageList.Validate(request).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("status", "unknown")]
    [InlineData("channel", "E mail")]
    [InlineData("kind", "weather")]
    [InlineData("sort", "recipient")]
    [InlineData("pageSize", "101")]
    [InlineData("page", "0")]
    public void The_message_list_names_a_bad_filter_sort_or_page(string field, string value)
    {
        var request = new ListNotificationMessagesRequest();
        switch (field)
        {
            case "status":
                request.Status = value;
                break;
            case "channel":
                request.Channel = value;
                break;
            case "kind":
                request.Kind = value;
                break;
            case "sort":
                request.Sort = value;
                break;
            case "pageSize":
                request.PageSize = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                break;
            default:
                request.Page = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                break;
        }

        Fields(MessageList.Validate(request)).ShouldBe([field]);
    }

    [Fact]
    public void The_message_list_refuses_a_range_that_ends_before_it_starts()
    {
        var from = DateTimeOffset.Parse("2027-02-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

        Fields(MessageList.Validate(new ListNotificationMessagesRequest { CreatedFrom = from, CreatedTo = from.AddDays(-1) })).ShouldBe(["createdTo"]);
    }

    private sealed class Sender(string channel) : INotificationSender
    {
        public string Channel => channel;

        public Task<SendOutcome> SendAsync(OutgoingMessage message, CancellationToken cancellationToken) => Task.FromResult(SendOutcome.Sent());
    }
}
