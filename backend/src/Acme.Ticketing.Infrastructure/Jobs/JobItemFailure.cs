using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// One item (an order) that failed on its last visit by a job (data-model.md "JobItemFailure", research R72). Deleted when
/// the item succeeds or is found settled. Infrastructure only; raw upsert in <see cref="EfJobItemFailureStore"/>.
/// <see cref="ItemId"/> has no foreign key, so removing an order can never be blocked by plumbing.
/// </summary>
public sealed class JobItemFailure : Entity, ITenantOwned
{
    public const int JobNameMaxLength = 50;

    public const int LastErrorMaxLength = 200;

    private JobItemFailure()
    {
    }

    public Guid TenantId { get; private set; }

    public string JobName { get; private set; } = string.Empty;

    public Guid ItemId { get; private set; }

    public int ConsecutiveFailures { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset LastFailedAt { get; private set; }

    /// <summary>The exception type name only (FR-410): never a message, an order field or a payload.</summary>
    public string LastError { get; private set; } = string.Empty;
}
