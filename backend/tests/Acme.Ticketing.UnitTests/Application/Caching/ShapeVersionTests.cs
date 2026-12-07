using Acme.Ticketing.Application.Caching;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>Research R105, FR-1113: the shape version follows the structure of a type, so a rollout never mixes shapes.</summary>
public sealed class ShapeVersionTests
{
    [Fact]
    public void The_version_is_stable_across_calls() =>
        ShapeVersion.Of<Outer>().ShouldBe(ShapeVersion.Of<Outer>());

    [Fact]
    public void The_version_has_no_separator() =>
        ShapeVersion.Of<Outer>().ShouldNotContain("|");

    [Fact]
    public void A_property_added_changes_the_version() =>
        ShapeVersion.Of<OuterWithExtra>().ShouldNotBe(ShapeVersion.Of<Outer>());

    [Fact]
    public void A_property_removed_changes_the_version() =>
        ShapeVersion.Of<OuterWithout>().ShouldNotBe(ShapeVersion.Of<Outer>());

    [Fact]
    public void A_property_renamed_changes_the_version() =>
        ShapeVersion.Of<OuterRenamed>().ShouldNotBe(ShapeVersion.Of<Outer>());

    [Fact]
    public void A_property_retyped_changes_the_version() =>
        ShapeVersion.Of<OuterRetyped>().ShouldNotBe(ShapeVersion.Of<Outer>());

    [Fact]
    public void A_change_in_a_nested_record_changes_the_version() =>
        ShapeVersion.Of<OuterWithChangedChild>().ShouldNotBe(ShapeVersion.Of<Outer>());

    [Fact]
    public void A_change_in_a_collection_element_changes_the_version() =>
        ShapeVersion.Of<OuterWithChangedItems>().ShouldNotBe(ShapeVersion.Of<Outer>());

    [Fact]
    public void A_dictionary_and_nullables_are_part_of_the_structure()
    {
        ShapeVersion.Of<WithDictionary>().ShouldNotBe(ShapeVersion.Of<WithNullableDictionary>());
    }

    private sealed record Child(string A, int B);

    private sealed record ChangedChild(string A, long B);

    private sealed record Outer(int Id, Child Nested, IReadOnlyList<Child> Items);

    private sealed record OuterWithExtra(int Id, Child Nested, IReadOnlyList<Child> Items, string Extra);

    private sealed record OuterWithout(int Id, Child Nested);

    private sealed record OuterRenamed(int Id, Child Inner, IReadOnlyList<Child> Items);

    private sealed record OuterRetyped(long Id, Child Nested, IReadOnlyList<Child> Items);

    private sealed record OuterWithChangedChild(int Id, ChangedChild Nested, IReadOnlyList<Child> Items);

    private sealed record OuterWithChangedItems(int Id, Child Nested, IReadOnlyList<ChangedChild> Items);

    private sealed record WithDictionary(IReadOnlyDictionary<string, object> Extra);

    private sealed record WithNullableDictionary(IReadOnlyDictionary<string, object>? Extra, int? Count);
}
