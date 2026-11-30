using System.Diagnostics.CodeAnalysis;
using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Domain.Events;

/// <summary>
/// An event an organizer sells tickets for. Created only through <see cref="Create"/> and changed only
/// through <see cref="Update"/>, which enforce the rules in data-model.md "Domain behaviour".
/// Tenant, audit, version and deletion fields are written by persistence only. Every create, update and
/// delete is audited (<see cref="IAuditable"/>).
/// </summary>
[SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Event is the domain term (data-model.md); the code base is C# only.")]
public sealed class Event : Entity, ITenantOwned, ISoftDeletable, IAuditable
{
    public const string ItemType = "event";

    public const int TitleMaxLength = 200;

    public const int DescriptionMaxLength = 4000;

    private Event()
    {
    }

    public Guid TenantId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public DateTimeOffset StartsAt { get; private set; }

    public DateTimeOffset EndsAt { get; private set; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public string? DeletedBy { get; private set; }

    string IAuditable.AuditItemType => ItemType;

    /// <summary>Creates an event. The start may not be before <paramref name="now"/>.</summary>
    public static Event Create(string title, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset now)
    {
        var start = UtcMicroseconds(startsAt);
        if (start < UtcMicroseconds(now))
        {
            throw new DomainValidationException(Fields.StartsAt, "Start must not be in the past.");
        }

        var created = new Event();
        created.Apply(title, description, start, endsAt);
        return created;
    }

    /// <summary>
    /// Replaces every editable field. The start may stay at its stored value even if that is now in the
    /// past (the event already started); a different start may not be before <paramref name="now"/>.
    /// Nothing changes if a rule is broken.
    /// </summary>
    public void Update(string title, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset now)
    {
        var start = UtcMicroseconds(startsAt);
        if (start != StartsAt && start < UtcMicroseconds(now))
        {
            throw new DomainValidationException(Fields.StartsAt, "Start must not be moved into the past.");
        }

        Apply(title, description, start, endsAt);
    }

    private void Apply(string title, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt)
    {
        var trimmedTitle = title?.Trim();
        if (string.IsNullOrEmpty(trimmedTitle))
        {
            throw new DomainValidationException(Fields.Title, "Title is required.");
        }

        if (trimmedTitle.Length > TitleMaxLength)
        {
            throw new DomainValidationException(Fields.Title, $"Title must be at most {TitleMaxLength} characters.");
        }

        if (description?.Length > DescriptionMaxLength)
        {
            throw new DomainValidationException(Fields.Description, $"Description must be at most {DescriptionMaxLength} characters.");
        }

        var start = UtcMicroseconds(startsAt);
        var end = UtcMicroseconds(endsAt);
        if (end <= start)
        {
            throw new DomainValidationException(Fields.EndsAt, "End must be after start.");
        }

        Title = trimmedTitle;
        Description = string.IsNullOrWhiteSpace(description) ? null : description;
        StartsAt = start;
        EndsAt = end;
    }

    /// <summary>camelCase field names, matching the API's error keys.</summary>
    public static class Fields
    {
        public const string Title = "title";
        public const string Description = "description";
        public const string StartsAt = "startsAt";
        public const string EndsAt = "endsAt";
    }
}
