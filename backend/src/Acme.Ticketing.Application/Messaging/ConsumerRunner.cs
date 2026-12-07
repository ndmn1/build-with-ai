using System.Diagnostics;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Messaging;

/// <summary>
/// Wraps every consumer with the one idempotency rule of research R117 and contracts/events.md "Delivery rules": unreadable or
/// unsupported envelope is dead; organizer active (else acknowledged and skipped); outbox row exists for the envelope's tenant (else
/// dead, <c>tenant-mismatch</c>); consumed record inserted in a transaction (duplicate is acknowledged); the effect runs in that
/// transaction; commit. A failure rolls back and gives retry with growing delay, or dead at the attempt limit. A cancellation caused
/// by shutdown rethrows and leaves the delivery unacknowledged. The consumer, the stores and the tenant all come from a scope built
/// from the envelope, never from its content alone.
/// </summary>
public sealed class ConsumerRunner(
    ITenantScopeFactory tenantScopes,
    IServiceScopeFactory plainScopes,
    IOptions<MessagingOptions> options,
    MessagingTelemetry telemetry,
    TimeProvider clock)
{
    public const string ActivitySourceName = "Acme.Ticketing.Messaging";

    public const string TenantMismatchReason = "tenant-mismatch";

    public const string UnsupportedVersionReason = "unsupported-version";

    public const string AttemptsExhaustedReason = "attempts-exhausted";

    private static readonly ActivitySource Source = new(ActivitySourceName);

    /// <summary>The handler to give <see cref="IMessageSubscriber.Start"/> for this consumer.</summary>
    public Func<MessageEnvelope, int, CancellationToken, Task<ConsumerResult>> Handler(string consumer) =>
        (envelope, attempt, cancellationToken) => HandleAsync(consumer, envelope, attempt, cancellationToken);

    public async Task<ConsumerResult> HandleAsync(string consumer, MessageEnvelope envelope, int attempt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentNullException.ThrowIfNull(envelope);

        using var activity = ActivityContext.TryParse(envelope.Traceparent, null, out var parent)
            ? Source.StartActivity("messaging.consume", ActivityKind.Consumer, parent)
            : Source.StartActivity("messaging.consume");
        activity?.SetTag("messaging.consumer", consumer);
        activity?.SetTag("messaging.type", envelope.Type);
        var started = Stopwatch.GetTimestamp();
        var (result, outcome) = await DecideAsync(consumer, envelope, attempt, cancellationToken);
        telemetry.RecordDelivery(consumer, outcome);
        telemetry.RecordDuration(consumer, Stopwatch.GetElapsedTime(started));
        return result;
    }

    private async Task<(ConsumerResult Result, DeliveryOutcome Outcome)> DecideAsync(
        string consumer, MessageEnvelope envelope, int attempt, CancellationToken cancellationToken)
    {
        if (!envelope.IsSupported)
        {
            return await SetAsideAsync(consumer, envelope, attempt, envelope.UnsupportedReason!, cancellationToken);
        }

        if (envelope.Version != MessageEnvelope.CurrentVersion)
        {
            return await SetAsideAsync(consumer, envelope, attempt, UnsupportedVersionReason, cancellationToken);
        }

        if (envelope.TenantId == Guid.Empty)
        {
            return await SetAsideAsync(consumer, envelope, attempt, TenantMismatchReason, cancellationToken);
        }

        try
        {
            var step = await tenantScopes.RunAsync(
                envelope.TenantId,
                envelope.CorrelationId ?? envelope.MessageId.ToString(),
                provider => RunInScopeAsync(provider, consumer, envelope, cancellationToken));
            return step switch
            {
                Step.Processed => (ConsumerResult.Ack, DeliveryOutcome.Processed),
                Step.Duplicate => (ConsumerResult.Ack, DeliveryOutcome.Duplicate),
                Step.Skipped => (ConsumerResult.Ack, DeliveryOutcome.Skipped),
                Step.TenantMismatch => await SetAsideAsync(consumer, envelope, attempt, TenantMismatchReason, cancellationToken),
                _ => await SetAsideAsync(consumer, envelope, attempt, "unknown-consumer", cancellationToken),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any failure of a consumer is a failed delivery: retry or set aside, never fail the transport.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            var settings = options.Value.Consumers;
            if (attempt < settings.MaxAttempts)
            {
                return (ConsumerResult.Retry(settings.RetryDelay(attempt)), DeliveryOutcome.Retried);
            }

            var reason = $"{AttemptsExhaustedReason}: {exception.GetType().Name}: {ReasonMask.Sanitize(exception.Message)}";
            return await SetAsideAsync(consumer, envelope, attempt, reason, cancellationToken);
        }
    }

    private static async Task<Step> RunInScopeAsync(IServiceProvider provider, string consumer, MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        var handler = provider.GetServices<IDomainEventConsumer>().FirstOrDefault(c => string.Equals(c.Name, consumer, StringComparison.Ordinal));
        if (handler is null)
        {
            return Step.UnknownConsumer;
        }

        if (!await provider.GetRequiredService<IOrganizerDirectory>().IsActiveAsync(envelope.TenantId, cancellationToken))
        {
            return Step.Skipped;
        }

        if (!await provider.GetRequiredService<IOutboxStore>().ExistsForTenantAsync(envelope.MessageId, envelope.TenantId, cancellationToken))
        {
            return Step.TenantMismatch;
        }

        await using var transaction = provider.GetRequiredService<IConsumerTransaction>();
        await transaction.BeginAsync(cancellationToken);
        if (!await provider.GetRequiredService<IConsumedMessages>().TryRecordAsync(consumer, envelope.MessageId, envelope.TenantId, cancellationToken))
        {
            return Step.Duplicate;
        }

        await handler.HandleAsync(envelope, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Step.Processed;
    }

    private async Task<(ConsumerResult Result, DeliveryOutcome Outcome)> SetAsideAsync(
        string consumer, MessageEnvelope envelope, int attempt, string reason, CancellationToken cancellationToken)
    {
        var safe = ReasonMask.Sanitize(reason);
        await using var scope = plainScopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDeadEventStore>().AddAsync(
            new DeadEvent(Guid.CreateVersion7(), envelope.TenantId, consumer, envelope.MessageId, envelope.Type, safe, attempt, clock.GetUtcNow(), null, null),
            cancellationToken);
        return (ConsumerResult.Dead(safe), DeliveryOutcome.Dead);
    }

    private enum Step
    {
        Processed,
        Duplicate,
        Skipped,
        TenantMismatch,
        UnknownConsumer,
    }
}
