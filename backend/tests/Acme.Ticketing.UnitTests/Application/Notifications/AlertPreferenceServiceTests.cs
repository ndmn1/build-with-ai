using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.UnitTests.Application.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Feature 012 US4 scenarios 1 and 2: create versus replace, delete, masked output, body-version concurrency.</summary>
public sealed class AlertPreferenceServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly IAlertPreferenceRepository _repository = Substitute.For<IAlertPreferenceRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly AlertPreferenceService _service;

    public AlertPreferenceServiceTests()
    {
        _unitOfWork.PassThroughTransactions<AlertPreferencePutResult>();
        _unitOfWork.PassThroughTransactions();
        _service = new AlertPreferenceService(_repository, _unitOfWork);
    }

    private static AlertSubscriptionRequest[] Subs(params string[] kinds) => [.. kinds.Select(k => new AlertSubscriptionRequest(k, "email"))];

    private static AlertPreference Existing(string userId = "jo") =>
        AlertPreference.Create(userId, "jo@organizer.example", "+84901234567", Subs("order-paid"));

    [Fact]
    public async Task Put_creates_the_preference_when_none_exists_and_reports_created_with_masked_addresses()
    {
        var result = await _service.PutAsync(new PutAlertPreferenceCommand("jo", "jo@organizer.example", "+84901234567", Subs("order-paid"), 0), Token);

        result.Created.ShouldBeTrue();
        result.Preference.UserId.ShouldBe("jo");
        result.Preference.Email.ShouldBe("j***@o***.example");
        result.Preference.Phone.ShouldBe("+84 *** ** 67");
        result.Preference.Subscriptions.Single().Kind.ShouldBe("order-paid");
        _repository.Received(1).Add(Arg.Is<AlertPreference>(p => p.UserId == "jo" && p.Email == "jo@organizer.example"));
        await _unitOfWork.Received(1).SaveChangesAsync(Token);
    }

    [Fact]
    public async Task Put_with_a_version_when_none_exists_is_a_conflict()
    {
        await Should.ThrowAsync<ConflictException>(
            () => _service.PutAsync(new PutAlertPreferenceCommand("jo", "jo@organizer.example", null, Subs("order-paid"), 3), Token));

        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Put_replaces_everything_when_one_exists_and_an_omitted_address_is_cleared()
    {
        var existing = Existing();
        _repository.GetForChangeAsync("jo", Token).Returns(existing);

        var result = await _service.PutAsync(new PutAlertPreferenceCommand("jo", "jo@organizer.example", null, Subs("order-refunded"), existing.Version), Token);

        result.Created.ShouldBeFalse();
        existing.Phone.ShouldBeNull();
        existing.Subscriptions.Single().Kind.ShouldBe("order-refunded");
        result.Preference.Phone.ShouldBeNull();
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
        var existing = Existing();
        _repository.GetForChangeAsync("jo", Token).Returns(existing);

        await Should.ThrowAsync<ConflictException>(
            () => _service.PutAsync(new PutAlertPreferenceCommand("jo", "other@organizer.example", null, Subs("order-paid"), existing.Version + 1), Token));

        existing.Email.ShouldBe("jo@organizer.example");
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_broken_rule_is_a_validation_error_naming_the_field_and_saves_nothing()
    {
        var error = await Should.ThrowAsync<DomainValidationException>(
            () => _service.PutAsync(new PutAlertPreferenceCommand("jo", null, null, Subs("order-paid"), 0), Token));

        error.Field.ShouldBe("subscriptions[0].channel");
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Get_returns_the_masked_preference_and_404_for_an_unknown_user()
    {
        _repository.GetForChangeAsync("jo", Token).Returns(Existing());

        var response = await _service.GetAsync("jo", Token);

        response.Email.ShouldBe("j***@o***.example");
        await Should.ThrowAsync<NotFoundException>(() => _service.GetAsync("nobody", Token));
    }

    [Fact]
    public async Task List_maps_a_page_with_masked_addresses()
    {
        _repository.ListAsync(Arg.Any<PageRequest>(), Token).Returns(new PagedResult<AlertPreference>([Existing("amy"), Existing("jo")], 2, 2, 5));

        var page = await _service.ListAsync(new ListAlertPreferencesQuery(2, 2), Token);

        page.Items.Select(i => i.UserId).ShouldBe(["amy", "jo"]);
        page.Items.ShouldAllBe(i => i.Email == "j***@o***.example");
        (page.Page, page.PageSize, page.TotalCount).ShouldBe((2, 2, 5));
        await _repository.Received(1).ListAsync(Arg.Is<PageRequest>(p => p.Page == 2 && p.PageSize == 2), Token);
    }

    [Fact]
    public async Task Delete_queues_the_deleted_entry_removes_the_row_and_saves()
    {
        var existing = Existing();
        _repository.GetForChangeAsync("jo", Token).Returns(existing);

        await _service.DeleteAsync("jo", Token);

        _repository.Received(1).Remove(existing);
        ((IRecordsAuditEvents)existing).PendingAuditEntries[^1].Action.ShouldBe("alert-preference.deleted");
        await _unitOfWork.Received(1).SaveChangesAsync(Token);
    }

    [Fact]
    public async Task Delete_of_an_unknown_user_is_404_and_saves_nothing()
    {
        await Should.ThrowAsync<NotFoundException>(() => _service.DeleteAsync("nobody", Token));

        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }
}
