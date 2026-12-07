namespace Acme.Ticketing.Application.Jobs;

/// <summary>
/// What the job code reports to the operator (<c>contracts/job-telemetry.md</c>): a port, so Application stays free of
/// the logging framework. Infrastructure writes each event as a source-generated log message (OBS-01). Parameters are
/// identifiers, counts and exception types only: never a buyer, a token or a payload (FR-410).
/// </summary>
public interface IJobEvents
{
    /// <summary>An item threw: logged with the exception (type and stack) and the order and organizer IDs.</summary>
    void ItemFailed(string job, Guid orderId, Guid tenantId, Exception exception);

    /// <summary>The item's consecutive failures reached the alert threshold or a further multiple (event 5002).</summary>
    void ItemFailing(string job, Guid orderId, Guid tenantId, int consecutiveFailures, string exceptionType);

    /// <summary>An item was left alone: <c>settled</c>, <c>provider-unreachable</c> or <c>lost-race</c>.</summary>
    void ItemSkipped(string job, Guid orderId, string reason);

    void LeaseLost(string job);

    void IdempotencyPurged(int deleted, int staleFailures);

    void MessagingPurged(MessagingPurgeCounts counts);
}
