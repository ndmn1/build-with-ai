using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.UnitTests.Application.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Feature 012 US4 scenarios 2 and 4: defaults when nothing is stored, replace under the body version, field rules.</summary>
public sealed class NotificationSettingsServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly INotificationSettingsRepository _repository = Substitute.For<INotificationSettingsRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly NotificationSettingsService _service;

    public NotificationSettingsServiceTests()
    {
        _unitOfWork.PassThroughTransactions<NotificationSettingsResponse>();
        _service = new NotificationSettingsService(_repository, _unitOfWork);
    }

    private static UpdateNotificationSettingsCommand Command(long version = 0, string language = "en", bool enabled = true, string? replyTo = "support@organizer.example") =>
        new(enabled, language, "Acme Events", replyTo, "ACME", true, false, version);

    [Fact]
    public async Task Get_returns_the_defaults_with_version_0_when_nothing_is_stored()
    {
        var response = await _service.GetAsync(Token);

        response.ShouldBe(new NotificationSettingsResponse(false, "en", null, null, null, new AttendeeConfirmationsResponse(true, false), 0));
    }

    [Fact]
    public async Task Get_returns_the_stored_settings()
    {
        _repository.GetForChangeAsync(Token).Returns(NotificationSettings.Create(true, "en", "Acme Events", "support@organizer.example", "ACME", true, true));

        var response = await _service.GetAsync(Token);

        response.Enabled.ShouldBeTrue();
        response.SenderName.ShouldBe("Acme Events");
        response.ReplyTo.ShouldBe("support@organizer.example");
        response.SmsSenderId.ShouldBe("ACME");
        response.AttendeeConfirmations.ShouldBe(new AttendeeConfirmationsResponse(true, true));
    }

    [Fact]
    public async Task Update_creates_the_settings_when_none_are_stored_and_the_version_is_0()
    {
        var response = await _service.UpdateAsync(Command(), Token);

        _repository.Received(1).Add(Arg.Is<NotificationSettings>(s => s.Enabled && s.SenderName == "Acme Events"));
        await _unitOfWork.Received(1).SaveChangesAsync(Token);
        response.Enabled.ShouldBeTrue();
    }

    [Fact]
    public async Task Update_with_a_version_when_none_is_stored_is_a_conflict()
    {
        await Should.ThrowAsync<ConflictException>(() => _service.UpdateAsync(Command(version: 2), Token));

        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Update_replaces_every_field_under_the_current_version()
    {
        var existing = NotificationSettings.Create(false, "en", null, null, null, true, false);
        _repository.GetForChangeAsync(Token).Returns(existing);

        var response = await _service.UpdateAsync(Command(version: existing.Version), Token);

        existing.Enabled.ShouldBeTrue();
        existing.ReplyTo.ShouldBe("support@organizer.example");
        response.SenderName.ShouldBe("Acme Events");
        Received.InOrder(() =>
        {
            _repository.Update(existing);
            _repository.SetOriginalVersion(existing, existing.Version);
            _unitOfWork.SaveChangesAsync(Token);
        });
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict_and_changes_nothing()
    {
        var existing = NotificationSettings.Create(false, "en", null, null, null, true, false);
        _repository.GetForChangeAsync(Token).Returns(existing);

        var conflict = await Should.ThrowAsync<ConflictException>(() => _service.UpdateAsync(Command(version: existing.Version + 1), Token));

        conflict.Message.ShouldBe("The notification settings was changed by someone else. Fetch it again and retry.");
        existing.Enabled.ShouldBeFalse();
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Update_queues_one_audit_entry_with_the_reply_to_masked()
    {
        var existing = NotificationSettings.Create(false, "en", null, null, null, true, false);
        _repository.GetForChangeAsync(Token).Returns(existing);

        await _service.UpdateAsync(Command(version: existing.Version), Token);

        var entries = ((IRecordsAuditEvents)existing).PendingAuditEntries;
        var entry = entries[^1];
        entry.Action.ShouldBe("notification-settings.updated");
        var replyTo = entry.Changes.Single(c => c.Field == "replyTo");
        replyTo.NewValue!.ShouldNotContain("support@organizer.example");
        replyTo.NewValue.ShouldBe("s***@o***.example");
    }

    [Fact]
    public async Task An_unshipped_language_is_a_validation_error_on_the_language_field()
    {
        var error = await Should.ThrowAsync<DomainValidationException>(() => _service.UpdateAsync(Command(language: "xx"), Token));

        error.Field.ShouldBe("language");
    }

    [Fact]
    public async Task A_broken_field_rule_is_a_validation_error_naming_the_field()
    {
        var error = await Should.ThrowAsync<DomainValidationException>(() => _service.UpdateAsync(Command(replyTo: "not-an-email"), Token));

        error.Field.ShouldBe("replyTo");
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }
}
