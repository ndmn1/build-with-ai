using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>
/// Source-generated log messages of the cache (contracts/telemetry.md, OBS-01). None takes a key, a payload, a shape version or the
/// connection string as a parameter, so none of them can be logged by accident.
/// </summary>
internal static partial class CacheLog
{
    [LoggerMessage(EventId = 1101, Level = LogLevel.Warning, Message = "Cache call failed: reason {Reason}, {ExceptionType}, correlation {CorrelationId}, {Suppressed} similar not logged")]
    public static partial void CallFailed(ILogger logger, string reason, string exceptionType, string correlationId, int suppressed);

    [LoggerMessage(EventId = 1102, Level = LogLevel.Warning, Message = "Cache circuit opened after {Failures} consecutive failures for {OpenSeconds} s")]
    public static partial void CircuitOpened(ILogger logger, int failures, int openSeconds);

    [LoggerMessage(EventId = 1103, Level = LogLevel.Warning, Message = "Cache circuit closed")]
    public static partial void CircuitClosed(ILogger logger);

    [LoggerMessage(EventId = 1104, Level = LogLevel.Warning, Message = "Cache invalidation failed, epoch raised to {Epoch}, {Suppressed} similar not logged")]
    public static partial void InvalidationRaisedEpoch(ILogger logger, long epoch, int suppressed);

    [LoggerMessage(EventId = 1105, Level = LogLevel.Error, Message = "Cache invalidation and epoch raise both failed; reads use the database until the epoch is raised, {Suppressed} similar not logged")]
    public static partial void InvalidationAndEpochFailed(ILogger logger, int suppressed);

    [LoggerMessage(EventId = 1106, Level = LogLevel.Warning, Message = "The Memory cache provider is correct for a single running copy only")]
    public static partial void MemoryProviderOutsideDevelopment(ILogger logger);

    [LoggerMessage(EventId = 1107, Level = LogLevel.Information, Message = "Read cache enabled: provider {Provider}, ttl {TtlSeconds} s, operation timeout {TimeoutMilliseconds} ms")]
    public static partial void Enabled(ILogger logger, string provider, int ttlSeconds, int timeoutMilliseconds);
}
