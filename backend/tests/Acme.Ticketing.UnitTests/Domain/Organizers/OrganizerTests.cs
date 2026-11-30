using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Organizers;

namespace Acme.Ticketing.UnitTests.Domain.Organizers;

/// <summary>data-model.md "Organizer": Organizer.Id, Organizer.Name, Organizer.Status and its domain behaviour.</summary>
public sealed class OrganizerTests
{
    private static readonly Guid Id = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");

    [Fact]
    public void Create_keeps_the_given_id_and_starts_active()
    {
        var organizer = Organizer.Create(Id, "Default organizer");

        organizer.Id.ShouldBe(Id);
        organizer.Name.ShouldBe("Default organizer");
        organizer.Status.ShouldBe(OrganizerStatus.Active);
    }

    [Fact]
    public void Create_accepts_an_id_of_any_guid_version()
    {
        var version4 = Guid.NewGuid();

        Organizer.Create(version4, "Organizer").Id.ShouldBe(version4);
    }

    [Fact]
    public void Empty_id_is_rejected()
    {
        ShouldFail(() => Organizer.Create(Guid.Empty, "Organizer"), "id");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_is_required(string? name)
    {
        ShouldFail(() => Organizer.Create(Id, name!), "name");
    }

    [Fact]
    public void Name_is_trimmed()
    {
        Organizer.Create(Id, "  Acme Events  ").Name.ShouldBe("Acme Events");
    }

    [Fact]
    public void Name_of_200_characters_after_trimming_is_accepted()
    {
        var name = new string('n', 200);

        Organizer.Create(Id, $" {name} ").Name.ShouldBe(name);
    }

    [Fact]
    public void Name_of_201_characters_is_rejected()
    {
        ShouldFail(() => Organizer.Create(Id, new string('n', 201)), "name");
    }

    [Fact]
    public void Suspend_and_reactivate_change_only_the_status()
    {
        var organizer = Organizer.Create(Id, "Default organizer");

        organizer.Suspend();
        organizer.Status.ShouldBe(OrganizerStatus.Suspended);
        organizer.Name.ShouldBe("Default organizer");
        organizer.Id.ShouldBe(Id);

        organizer.Reactivate();
        organizer.Status.ShouldBe(OrganizerStatus.Active);
        organizer.Name.ShouldBe("Default organizer");
    }

    [Fact]
    public void Suspend_and_reactivate_are_idempotent()
    {
        var organizer = Organizer.Create(Id, "Default organizer");

        organizer.Reactivate();
        organizer.Status.ShouldBe(OrganizerStatus.Active);

        organizer.Suspend();
        organizer.Suspend();
        organizer.Status.ShouldBe(OrganizerStatus.Suspended);
    }

    private static void ShouldFail(Action create, string field) =>
        Should.Throw<DomainValidationException>(create).Field.ShouldBe(field);
}
