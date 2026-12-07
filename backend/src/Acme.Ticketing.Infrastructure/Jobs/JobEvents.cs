using Acme.Ticketing.Application.Jobs;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>Writes the events the job code reports as source-generated log messages (<see cref="JobLog"/>).</summary>
public sealed class JobEvents(ILogger<JobEvents> logger) : IJobEvents
{
    public void ItemFailed(string job, Guid orderId, Guid tenantId, Exception exception) =>
        JobLog.JobItemFailed(logger, exception, job, orderId, tenantId);

    public void ItemFailing(string job, Guid orderId, Guid tenantId, int consecutiveFailures, string exceptionType) =>
        JobLog.JobItemFailing(logger, job, orderId, tenantId, consecutiveFailures, exceptionType);

    public void ItemSkipped(string job, Guid orderId, string reason) =>
        JobLog.JobItemSkipped(logger, job, orderId, reason);

    public void LeaseLost(string job) => JobLog.JobLeaseLost(logger, job);

    public void IdempotencyPurged(int deleted, int staleFailures) =>
        JobLog.IdempotencyPurged(logger, deleted, staleFailures);

    public void MessagingPurged(MessagingPurgeCounts counts) =>
        JobLog.MessagingPurged(logger, counts.Outbox, counts.Consumed, counts.Dead, counts.NotificationMessages, counts.DailyCounts, counts.SoldOutMarks);
}
