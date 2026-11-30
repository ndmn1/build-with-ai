using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Domain.Organizers;

/// <summary>Whether an organizer may use the service (FR-109, FR-128).</summary>
public enum OrganizerStatus
{
    Active,
    Suspended,
}

/// <summary>
/// An organizer: the tenant. Its ID equals the <c>tenant_id</c> claim the identity provider issues, so it
/// is assigned, not generated (data-model.md "Organizer"). Not <see cref="ITenantOwned"/>, because it is
/// the tenant. Added and changed only by migrations, setup scripts and the development seeder.
/// </summary>
public sealed class Organizer : Entity
{
    public const int NameMaxLength = 200;

    private Organizer()
    {
    }

    private Organizer(Guid id)
        : base(id)
    {
    }

    public string Name { get; private set; } = string.Empty;

    public OrganizerStatus Status { get; private set; }

    /// <summary>Creates an active organizer with the identity provider's organizer ID.</summary>
    public static Organizer Create(Guid id, string name)
    {
        if (id == Guid.Empty)
        {
            throw new DomainValidationException(Fields.Id, "Organizer ID must be a non-empty GUID.");
        }

        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainValidationException(Fields.Name, "Name is required.");
        }

        if (trimmed.Length > NameMaxLength)
        {
            throw new DomainValidationException(Fields.Name, $"Name must be at most {NameMaxLength} characters.");
        }

        return new Organizer(id) { Name = trimmed, Status = OrganizerStatus.Active };
    }

    /// <summary>Stops the organizer's users from using the service on their next request. Changes no data.</summary>
    public void Suspend() => Status = OrganizerStatus.Suspended;

    /// <summary>Lets the organizer's users use the service again.</summary>
    public void Reactivate() => Status = OrganizerStatus.Active;

    /// <summary>camelCase field names, for domain errors.</summary>
    public static class Fields
    {
        public const string Id = "id";
        public const string Name = "name";
    }
}
