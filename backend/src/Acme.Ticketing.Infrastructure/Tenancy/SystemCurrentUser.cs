using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Infrastructure.Tenancy;

/// <summary>Feature 001 actor: every change is recorded as made by <c>"system"</c>.</summary>
public sealed class SystemCurrentUser : ICurrentUser
{
    public const string SystemUserId = "system";

    public string UserId => SystemUserId;
}
