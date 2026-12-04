using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// The lease and schedule row of one job (data-model.md "JobLease", research R69). Infrastructure only: not a domain
/// concept, never exposed by the API, not tenant-owned (the lease is global). Acquire, renew and release are raw SQL in
/// <see cref="EfJobLeaseStore"/>, which writes the id, version and stamps itself with the <c>system</c> actor; EF Core only
/// reads it.
/// </summary>
public sealed class JobLease : Entity
{
    public const int NameMaxLength = 50;

    public const int HolderIdMaxLength = 100;

    public const int ResultMaxLength = 10;

    public const string Success = "success";

    public const string Failed = "failed";

    public const string Aborted = "aborted";

    private JobLease()
    {
    }

    public string Name { get; private set; } = string.Empty;

    /// <summary>The copy that holds the job: host name, process ID and a start GUID. Null when released.</summary>
    public string? HolderId { get; private set; }

    public DateTimeOffset LeaseExpiresAt { get; private set; }

    public DateTimeOffset NextDueAt { get; private set; }

    public DateTimeOffset? LastStartedAt { get; private set; }

    public DateTimeOffset? LastFinishedAt { get; private set; }

    /// <summary><see cref="Success"/>, <see cref="Failed"/> or <see cref="Aborted"/> (shutdown).</summary>
    public string? LastResult { get; private set; }

    public int ConsecutiveFailures { get; private set; }
}
