using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Live;

/// <summary>
/// Source-generated log messages of live updates (contracts/telemetry.md, OBS-01). No message takes a tenant, a user, a connection, a
/// payload or the backplane connection string, so none can be logged by accident. Repeating warnings are rate limited by the caller.
/// </summary>
public static partial class LiveLog
{
    [LoggerMessage(EventId = 6050, Level = LogLevel.Information, Message = "Live updates are on, backplane {Backplane}; workers {Workers}")]
    public static partial void Enabled(ILogger logger, string backplane, bool workers);

    [LoggerMessage(EventId = 6051, Level = LogLevel.Warning, Message = "Backplane None: live updates reach subscribers of this copy only")]
    public static partial void NoBackplane(ILogger logger);
}
