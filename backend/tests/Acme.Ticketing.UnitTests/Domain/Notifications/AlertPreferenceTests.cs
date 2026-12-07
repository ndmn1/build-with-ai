using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Notifications;

namespace Acme.Ticketing.UnitTests.Domain.Notifications;

/// <summary>data-model.md <c>alert_preferences.*</c> and <c>alert_subscriptions.*</c>, contracts/notifications-api.md validation.</summary>
public sealed class AlertPreferenceTests
{
    private static AlertSubscriptionRequest Sub(string kind, string channel = "email", params string[] changeKinds) =>
        new(kind, channel, changeKinds.Length == 0 ? null : changeKinds);

    private static AlertPreference New(
        string userId = "jo",
        string? email = "jo@organizer.example",
        string? phone = "+84901234567",
        params AlertSubscriptionRequest[] subscriptions) =>
        AlertPreference.Create(userId, email, phone, subscriptions.Length == 0 ? [Sub("order-paid")] : subscriptions);

    private static IReadOnlyList<PendingAuditEntry> Audit(AlertPreference preference) => ((IRecordsAuditEvents)preference).PendingAuditEntries;

    [Fact]
    public void Create_sets_the_user_the_addresses_and_the_subscriptions()
    {
        var preference = New(
            userId: " jo ",
            email: " jo@organizer.example ",
            subscriptions: [Sub("order-paid"), Sub("order-refunded", "sms"), Sub("event-changed", "email", "capacity", "price")]);

        preference.UserId.ShouldBe("jo");
        preference.Email.ShouldBe("jo@organizer.example");
        preference.Phone.ShouldBe("+84901234567");
        preference.Subscriptions.Count.ShouldBe(3);
        var changed = preference.Subscriptions.Single(s => s.Kind == "event-changed");
        changed.ChangeKinds.ShouldBe("price,capacity");
        changed.ChangeKindList.ShouldBe(["price", "capacity"]);
        preference.Subscriptions.Where(s => s.Kind != "event-changed").ShouldAllBe(s => s.ChangeKinds == null && s.ChangeKindList.Count == 0);
    }

    [Fact]
    public void The_alert_kinds_are_the_six_contract_values()
    {
        AlertKind.All.ShouldBe(["order-paid", "order-cancelled", "order-refunded", "order-expired", "event-changed", "sold-out"]);
        AlertKind.IsValid("sold-out").ShouldBeTrue();
        AlertKind.IsValid("ticket-purchased").ShouldBeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a\tb")]
    public void A_blank_user_id_or_one_with_a_control_character_is_refused(string userId)
    {
        Should.Throw<DomainValidationException>(() => New(userId: userId)).Field.ShouldBe("userId");
    }

    [Fact]
    public void A_user_id_of_100_characters_is_accepted_and_101_refused()
    {
        New(userId: new string('u', 100)).UserId.Length.ShouldBe(100);

        Should.Throw<DomainValidationException>(() => New(userId: new string('u', 101))).Field.ShouldBe("userId");
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("a@b")]
    public void An_invalid_email_is_refused(string email)
    {
        Should.Throw<DomainValidationException>(() => New(email: email)).Field.ShouldBe("email");
    }

    [Theory]
    [InlineData("0901234567")]
    [InlineData("+1234567")]
    [InlineData("+1234567890123456")]
    [InlineData("+84 90 123")]
    [InlineData("+84abc12345")]
    public void A_phone_that_is_not_e164_is_refused(string phone)
    {
        Should.Throw<DomainValidationException>(() => New(phone: phone)).Field.ShouldBe("phone");
    }

    [Theory]
    [InlineData("+12345678")]
    [InlineData("+123456789012345")]
    public void A_phone_of_8_to_15_digits_is_accepted(string phone)
    {
        New(phone: phone).Phone.ShouldBe(phone);
    }

    [Fact]
    public void A_blank_address_is_stored_as_none()
    {
        var preference = New(email: " ", phone: string.Empty, subscriptions: [Sub("order-paid", "other")]);

        preference.Email.ShouldBeNull();
        preference.Phone.ShouldBeNull();
    }

    [Fact]
    public void An_unknown_kind_is_refused_naming_the_subscription()
    {
        Should.Throw<DomainValidationException>(() => New(subscriptions: [Sub("order-paid"), Sub("nope")])).Field.ShouldBe("subscriptions[1].kind");
    }

    [Theory]
    [InlineData("")]
    [InlineData("Email")]
    [InlineData("e mail")]
    public void A_channel_that_is_not_an_identifier_is_refused(string channel)
    {
        Should.Throw<DomainValidationException>(() => New(subscriptions: [Sub("order-paid", channel)])).Field.ShouldBe("subscriptions[0].channel");
    }

    [Fact]
    public void A_subscription_for_a_channel_needs_the_address_of_that_channel()
    {
        Should.Throw<DomainValidationException>(() => New(email: null, subscriptions: [Sub("order-paid", "email")])).Field.ShouldBe("subscriptions[0].channel");
        Should.Throw<DomainValidationException>(() => New(phone: null, subscriptions: [Sub("order-paid", "sms")])).Field.ShouldBe("subscriptions[0].channel");
        New(email: null, subscriptions: [Sub("order-paid", "sms")]).Subscriptions.ShouldHaveSingleItem();
    }

    [Fact]
    public void Change_kinds_are_only_valid_with_event_changed_and_from_the_known_list()
    {
        Should.Throw<DomainValidationException>(() => New(subscriptions: [Sub("order-paid", "email", "price")])).Field.ShouldBe("subscriptions[0].changeKinds");
        Should.Throw<DomainValidationException>(() => New(subscriptions: [Sub("event-changed", "email", "currency")])).Field.ShouldBe("subscriptions[0].changeKinds");
        New(subscriptions: [Sub("event-changed", "email", "title", "dates", "status", "venue", "price", "capacity")])
            .Subscriptions.Single().ChangeKinds.ShouldBe("title,dates,status,venue,price,capacity");
    }

    [Fact]
    public void A_duplicate_kind_and_channel_is_refused_but_the_same_kind_on_another_channel_is_fine()
    {
        Should.Throw<DomainValidationException>(() => New(subscriptions: [Sub("order-paid"), Sub("order-paid")])).Field.ShouldBe("subscriptions[1]");
        New(subscriptions: [Sub("order-paid"), Sub("order-paid", "sms")]).Subscriptions.Count.ShouldBe(2);
    }

    [Fact]
    public void At_most_24_subscriptions_are_accepted()
    {
        var kinds = AlertKind.All;
        var channels = new[] { "email", "sms", "push", "chat" };
        var subs = kinds.SelectMany(k => channels.Select(c => Sub(k, c))).ToList();
        subs.Count.ShouldBe(24);

        AlertPreference.Create("jo", "jo@organizer.example", "+84901234567", subs).Subscriptions.Count.ShouldBe(24);

        Should.Throw<DomainValidationException>(() => AlertPreference.Create("jo", "jo@organizer.example", "+84901234567", [.. subs, Sub("order-paid", "other")]))
            .Field.ShouldBe("subscriptions");
    }

    [Fact]
    public void Create_records_one_updated_entry_with_the_addresses_masked()
    {
        var preference = New(subscriptions: [Sub("order-paid"), Sub("sold-out", "sms")]);

        var entry = Audit(preference).ShouldHaveSingleItem();
        entry.Action.ShouldBe("alert-preference.updated");
        entry.BySystem.ShouldBeFalse();
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
        [
            ("email", null, "j***@o***.example"),
            ("phone", null, "+84 *** ** 67"),
            ("subscriptions", null, "order-paid:email,sold-out:sms"),
        ]);
        ((IRecordsAuditEvents)preference).AuditItemType.ShouldBe("alert-preference");
    }

    [Fact]
    public void Replace_replaces_everything_and_records_masked_old_and_new_values()
    {
        var preference = New();
        ((IRecordsAuditEvents)preference).ClearPendingAuditEntries();

        preference.Replace("kim@elsewhere.example", null, [Sub("order-cancelled")]);

        preference.Email.ShouldBe("kim@elsewhere.example");
        preference.Phone.ShouldBeNull();
        preference.Subscriptions.Single().Kind.ShouldBe("order-cancelled");
        var entry = Audit(preference).ShouldHaveSingleItem();
        entry.Action.ShouldBe("alert-preference.updated");
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
        [
            ("email", "j***@o***.example", "k***@e***.example"),
            ("phone", "+84 *** ** 67", null),
            ("subscriptions", "order-paid:email", "order-cancelled:email"),
        ]);
        entry.Changes.ShouldNotContain(c => (c.OldValue + c.NewValue).Contains("jo@organizer", StringComparison.Ordinal));
        entry.Changes.ShouldNotContain(c => (c.OldValue + c.NewValue).Contains("84901234567", StringComparison.Ordinal));
    }

    [Fact]
    public void Replace_with_the_same_values_records_nothing()
    {
        var preference = New();
        ((IRecordsAuditEvents)preference).ClearPendingAuditEntries();

        preference.Replace("jo@organizer.example", "+84901234567", [Sub("order-paid")]);

        Audit(preference).ShouldBeEmpty();
    }

    [Fact]
    public void A_refused_replace_changes_nothing()
    {
        var preference = New();
        ((IRecordsAuditEvents)preference).ClearPendingAuditEntries();

        Should.Throw<DomainValidationException>(() => preference.Replace(null, null, [Sub("order-paid")]));

        preference.Email.ShouldBe("jo@organizer.example");
        preference.Subscriptions.Single().Kind.ShouldBe("order-paid");
        Audit(preference).ShouldBeEmpty();
    }

    [Fact]
    public void Delete_records_one_deleted_entry_with_the_old_values_masked()
    {
        var preference = New();
        ((IRecordsAuditEvents)preference).ClearPendingAuditEntries();

        preference.Delete();

        var entry = Audit(preference).ShouldHaveSingleItem();
        entry.Action.ShouldBe("alert-preference.deleted");
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
        [
            ("email", "j***@o***.example", null),
            ("phone", "+84 *** ** 67", null),
            ("subscriptions", "order-paid:email", null),
        ]);
    }
}
