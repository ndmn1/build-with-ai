using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Notifications;

namespace Acme.Ticketing.UnitTests.Domain.Notifications;

/// <summary>data-model.md <c>notification_settings.*</c>: one row per organizer, validated and audited masked (SEC-07, SEC-05).</summary>
public sealed class NotificationSettingsTests
{
    private static NotificationSettings New(
        bool enabled = true,
        string language = "en",
        string? senderName = "Acme Events",
        string? replyTo = "support@organizer.example",
        string? smsSenderId = "ACME",
        bool attendeeEmail = true,
        bool attendeeSms = false) =>
        NotificationSettings.Create(enabled, language, senderName, replyTo, smsSenderId, attendeeEmail, attendeeSms);

    private static IReadOnlyList<PendingAuditEntry> Audit(NotificationSettings settings) => ((IRecordsAuditEvents)settings).PendingAuditEntries;

    [Fact]
    public void The_defaults_when_nothing_is_stored_are_off_email_on_and_sms_off()
    {
        NotificationSettings.DefaultEnabled.ShouldBeFalse();
        NotificationSettings.DefaultLanguage.ShouldBe("en");
        NotificationSettings.DefaultAttendeeEmail.ShouldBeTrue();
        NotificationSettings.DefaultAttendeeSms.ShouldBeFalse();
    }

    [Fact]
    public void Create_sets_every_field_and_trims_and_blanks_become_none()
    {
        var settings = New(senderName: "  Acme Events ", replyTo: " support@organizer.example ", smsSenderId: "  ");

        settings.Enabled.ShouldBeTrue();
        settings.Language.ShouldBe("en");
        settings.SenderName.ShouldBe("Acme Events");
        settings.ReplyTo.ShouldBe("support@organizer.example");
        settings.SmsSenderId.ShouldBeNull();
        settings.AttendeeEmail.ShouldBeTrue();
        settings.AttendeeSms.ShouldBeFalse();
        settings.Id.ShouldNotBe(Guid.Empty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("EN")]
    [InlineData("english-us-long-tag")]
    [InlineData("e")]
    [InlineData("en_US")]
    public void A_language_that_is_not_a_language_tag_is_refused(string language)
    {
        Should.Throw<DomainValidationException>(() => New(language: language)).Field.ShouldBe("language");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    [InlineData("pt-BR")]
    public void A_language_tag_is_accepted(string language)
    {
        New(language: language).Language.ShouldBe(language);
    }

    [Fact]
    public void A_sender_name_of_100_characters_is_accepted_and_101_or_a_control_character_is_refused()
    {
        New(senderName: new string('a', 100)).SenderName!.Length.ShouldBe(100);

        Should.Throw<DomainValidationException>(() => New(senderName: new string('a', 101))).Field.ShouldBe("senderName");
        Should.Throw<DomainValidationException>(() => New(senderName: "Acme\nEvents")).Field.ShouldBe("senderName");
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("a@b")]
    [InlineData("a b@c.example")]
    public void A_reply_to_that_is_not_an_email_is_refused(string replyTo)
    {
        Should.Throw<DomainValidationException>(() => New(replyTo: replyTo)).Field.ShouldBe("replyTo");
    }

    [Fact]
    public void A_reply_to_over_254_characters_is_refused()
    {
        var tooLong = new string('a', 250) + "@b.cd";

        Should.Throw<DomainValidationException>(() => New(replyTo: tooLong)).Field.ShouldBe("replyTo");
    }

    [Theory]
    [InlineData("AB")]
    [InlineData("ABCDEFGHIJKL")]
    [InlineData("1ABC")]
    [InlineData("AC ME")]
    [InlineData("AC-ME")]
    public void An_sms_sender_id_must_be_3_to_11_letters_or_digits_starting_with_a_letter(string id)
    {
        Should.Throw<DomainValidationException>(() => New(smsSenderId: id)).Field.ShouldBe("smsSenderId");
    }

    [Theory]
    [InlineData("ACM")]
    [InlineData("Acme1234567")]
    public void A_valid_sms_sender_id_is_accepted(string id)
    {
        New(smsSenderId: id).SmsSenderId.ShouldBe(id);
    }

    [Fact]
    public void Create_records_one_updated_entry_with_the_non_default_fields_and_the_reply_to_masked()
    {
        var settings = New();

        var entry = Audit(settings).ShouldHaveSingleItem();
        entry.Action.ShouldBe("notification-settings.updated");
        entry.BySystem.ShouldBeFalse();
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldContain(("enabled", "false", "true"));
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldContain(("replyTo", null, "s***@o***.example"));
        entry.Changes.ShouldNotContain(c => (c.NewValue ?? string.Empty).Contains("support@organizer.example", StringComparison.Ordinal));
        entry.Changes.Select(c => c.Field).ShouldNotContain("language");
    }

    [Fact]
    public void Update_records_only_the_changed_fields()
    {
        var settings = New();
        ((IRecordsAuditEvents)settings).ClearPendingAuditEntries();

        settings.Update(enabled: true, "vi", "Acme Events", "help@organizer.example", "ACME", attendeeEmail: true, attendeeSms: true);

        var entry = Audit(settings).ShouldHaveSingleItem();
        entry.Action.ShouldBe("notification-settings.updated");
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
        [
            ("language", "en", "vi"),
            ("replyTo", "s***@o***.example", "h***@o***.example"),
            ("attendeeSms", "false", "true"),
        ]);
        settings.Language.ShouldBe("vi");
        settings.AttendeeSms.ShouldBeTrue();
    }

    [Fact]
    public void Update_that_changes_nothing_records_nothing()
    {
        var settings = New();
        ((IRecordsAuditEvents)settings).ClearPendingAuditEntries();

        settings.Update(true, "en", "Acme Events", "support@organizer.example", "ACME", true, false);

        Audit(settings).ShouldBeEmpty();
    }

    [Fact]
    public void A_refused_update_changes_nothing()
    {
        var settings = New();
        ((IRecordsAuditEvents)settings).ClearPendingAuditEntries();

        Should.Throw<DomainValidationException>(() => settings.Update(false, "en", "Acme Events", "bad", "ACME", true, false));

        settings.Enabled.ShouldBeTrue();
        settings.ReplyTo.ShouldBe("support@organizer.example");
        Audit(settings).ShouldBeEmpty();
    }

    [Fact]
    public void The_audit_item_type_is_notification_settings_and_clearing_empties_the_entries()
    {
        var settings = New();

        ((IRecordsAuditEvents)settings).AuditItemType.ShouldBe("notification-settings");
        ((IRecordsAuditEvents)settings).ClearPendingAuditEntries();
        Audit(settings).ShouldBeEmpty();
    }
}
