using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.UnitTests.Domain.Common;

public sealed class EntityTests
{
    [Fact]
    public void New_entities_get_distinct_version_7_ids_in_creation_order()
    {
        var ids = Enumerable.Range(0, 50).Select(_ => new SampleEntity().Id).ToList();

        ids.ShouldAllBe(id => id.Version == 7);
        ids.Distinct().Count().ShouldBe(ids.Count);

        // The first 48 bits are the Unix-millisecond timestamp, so they never decrease in creation order.
        var timestamps = ids.Select(id => id.ToString()[..13]).ToList();
        timestamps.ShouldBe(timestamps.Order(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public void UtcMicroseconds_converts_an_offset_to_utc()
    {
        var local = new DateTimeOffset(2027, 3, 1, 19, 0, 0, TimeSpan.FromHours(7));

        var utc = Entity.UtcMicroseconds(local);

        utc.Offset.ShouldBe(TimeSpan.Zero);
        utc.ShouldBe(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void UtcMicroseconds_truncates_ticks_below_one_microsecond()
    {
        var value = new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);

        var truncated = Entity.UtcMicroseconds(value);

        (truncated.UtcTicks % TimeSpan.TicksPerMicrosecond).ShouldBe(0);
        truncated.ShouldBe(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_560));
    }

    [Fact]
    public void New_entity_has_no_audit_values_until_persisted()
    {
        var entity = new SampleEntity();

        entity.Version.ShouldBe(0);
        entity.CreatedBy.ShouldBeEmpty();
        entity.UpdatedBy.ShouldBeEmpty();
    }

    [Fact]
    public void An_externally_assigned_id_is_kept()
    {
        var id = Guid.NewGuid();

        new AssignedIdEntity(id).Id.ShouldBe(id);
    }

    [Fact]
    public void The_parameterless_constructor_still_assigns_a_version_7_id()
    {
        new SampleEntity().Id.Version.ShouldBe(7);
    }

    private sealed class SampleEntity : Entity;

    private sealed class AssignedIdEntity(Guid id) : Entity(id);
}
