using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.UnitTests.Domain.Audit;

/// <summary>
/// data-model.md "AuditRecord" domain behaviour: AuditRecord.ActorId, ActorName, Action, ItemType, ItemId,
/// CorrelationId, Changes, OccurredAt and Outcome. One case per bound.
/// </summary>
public sealed class AuditRecordTests
{
    private static readonly Guid ItemId = Guid.Parse("0193f1d2-7c4a-7b3e-9a51-3d2f8e6b1c40");
    private static readonly DateTimeOffset OccurredAt = new(2026, 12, 1, 9, 30, 12, TimeSpan.Zero);

    [Fact]
    public void Create_sets_every_field_and_outcome_succeeded()
    {
        AuditChange[] changes = [new("title", "Old", "New")];

        var record = Create(changes: changes);

        record.ActorId.ShouldBe("ada");
        record.ActorName.ShouldBe("Ada Lovelace");
        record.Action.ShouldBe("event.updated");
        record.ItemType.ShouldBe("event");
        record.ItemId.ShouldBe(ItemId);
        record.OccurredAt.ShouldBe(OccurredAt);
        record.CorrelationId.ShouldBe("corr-1");
        record.Outcome.ShouldBe(AuditOutcome.Succeeded);
        record.Changes.ShouldBe(changes);
        record.Id.Version.ShouldBe(7);
    }

    [Fact]
    public void Changes_are_copied_so_the_caller_cannot_change_them_later()
    {
        var changes = new List<AuditChange> { new("title", "Old", "New") };

        var record = Create(changes: changes);
        changes.Add(new AuditChange("description", null, "x"));

        record.Changes.Count.ShouldBe(1);
    }

    [Fact]
    public void Empty_changes_are_accepted()
    {
        Create(changes: []).Changes.ShouldBeEmpty();
    }

    [Fact]
    public void Null_changes_are_rejected()
    {
        ShouldFail(() => AuditRecord.Create("ada", null, "event.updated", "event", ItemId, OccurredAt, "corr-1", null!), "changes");
    }

    [Fact]
    public void OccurredAt_is_converted_to_utc_microseconds()
    {
        var local = new DateTimeOffset(2026, 12, 1, 16, 30, 12, TimeSpan.FromHours(7)).AddTicks(1_234_567);

        var record = Create(occurredAt: local);

        record.OccurredAt.Offset.ShouldBe(TimeSpan.Zero);
        record.OccurredAt.ShouldBe(OccurredAt.AddTicks(1_234_560));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ActorId_is_required(string? actorId)
    {
        ShouldFail(() => Create(actorId: actorId!), "actorId");
    }

    [Fact]
    public void ActorId_of_100_characters_is_accepted_and_101_rejected()
    {
        Create(actorId: new string('a', 100)).ActorId.Length.ShouldBe(100);
        ShouldFail(() => Create(actorId: new string('a', 101)), "actorId");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_actor_name_becomes_null(string? actorName)
    {
        Create(actorName: actorName).ActorName.ShouldBeNull();
    }

    [Fact]
    public void Actor_name_is_trimmed()
    {
        Create(actorName: "  Ada Lovelace  ").ActorName.ShouldBe("Ada Lovelace");
    }

    [Fact]
    public void Actor_name_over_200_characters_is_cut_to_200()
    {
        Create(actorName: new string('n', 200)).ActorName!.Length.ShouldBe(200);
        Create(actorName: new string('n', 250)).ActorName.ShouldBe(new string('n', 200));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Action_is_required(string? action)
    {
        ShouldFail(() => Create(action: action!), "action");
    }

    [Fact]
    public void Action_of_100_characters_is_accepted_and_101_rejected()
    {
        Create(action: new string('a', 100)).Action.Length.ShouldBe(100);
        ShouldFail(() => Create(action: new string('a', 101)), "action");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ItemType_is_required(string? itemType)
    {
        ShouldFail(() => Create(itemType: itemType!), "itemType");
    }

    [Fact]
    public void ItemType_of_50_characters_is_accepted_and_51_rejected()
    {
        Create(itemType: new string('t', 50)).ItemType.Length.ShouldBe(50);
        ShouldFail(() => Create(itemType: new string('t', 51)), "itemType");
    }

    [Fact]
    public void Empty_item_id_is_rejected()
    {
        ShouldFail(() => Create(itemId: Guid.Empty), "itemId");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CorrelationId_is_required(string? correlationId)
    {
        ShouldFail(() => Create(correlationId: correlationId!), "correlationId");
    }

    [Fact]
    public void CorrelationId_of_128_characters_is_accepted_and_129_rejected()
    {
        Create(correlationId: new string('c', 128)).CorrelationId.Length.ShouldBe(128);
        ShouldFail(() => Create(correlationId: new string('c', 129)), "correlationId");
    }

    private static AuditRecord Create(
        string actorId = "ada",
        string? actorName = "Ada Lovelace",
        string action = "event.updated",
        string itemType = "event",
        Guid? itemId = null,
        DateTimeOffset? occurredAt = null,
        string correlationId = "corr-1",
        IReadOnlyList<AuditChange>? changes = null) =>
        AuditRecord.Create(actorId, actorName, action, itemType, itemId ?? ItemId, occurredAt ?? OccurredAt, correlationId, changes ?? []);

    private static void ShouldFail(Action create, string field) =>
        Should.Throw<DomainValidationException>(create).Field.ShouldBe(field);
}
