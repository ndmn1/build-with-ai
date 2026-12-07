using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Infrastructure.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>The result of a guarded call: the value, or the reason the cache could not be used.</summary>
public readonly record struct GuardResult<T>(bool Succeeded, T? Value, FallbackReason Reason);

/// <summary>Builds <see cref="GuardResult{T}"/> values.</summary>
public static class GuardResult
{
    public static GuardResult<T> Ok<T>(T value) => new(true, value, default);

    public static GuardResult<T> Failed<T>(FallbackReason reason) => new(false, default, reason);
}

/// <summary>
/// Wraps every call to the cache provider (research R103): the waiting limit, the circuit breaker, the conversion of every
/// provider failure into a reason, and the rate-limited warning. The caller's own cancellation is rethrown; anything else becomes a
/// <see cref="GuardResult{T}"/> that failed. Any failure and any breaker change make the epoch distrusted (research R101).
/// </summary>
public sealed class CacheGuard(
    CircuitBreaker breaker,
    ICacheEpoch epoch,
    IOptions<CacheOptions> options,
    TimeProvider clock,
    LogRateLimiter limiter,
    ILogger<CacheGuard> logger)
{
    public async ValueTask<GuardResult<T>> RunAsync<T>(Func<Task<T>> operation, string? correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        if (!breaker.TryAcquire())
        {
            return GuardResult.Failed<T>(FallbackReason.CircuitOpen);
        }

        try
        {
            var result = await operation().WaitAsync(options.Value.OperationTimeout, clock, cancellationToken);
            if (breaker.RecordSuccess())
            {
                epoch.Distrust();
                CacheLog.CircuitClosed(logger);
            }

            return GuardResult.Ok(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var reason = exception is TimeoutException or OperationCanceledException ? FallbackReason.Timeout : FallbackReason.Error;
            epoch.Distrust();
            if (breaker.RecordFailure())
            {
                CacheLog.CircuitOpened(logger, options.Value.Breaker.FailuresBeforeOpen, options.Value.Breaker.OpenSeconds);
            }

            if (limiter.TryPass($"call-failed:{reason}", out var suppressed))
            {
                CacheLog.CallFailed(logger, CacheTelemetry.ReasonTag(reason), exception.GetType().Name, correlationId ?? "none", suppressed);
            }

            return GuardResult.Failed<T>(reason);
        }
    }
}
