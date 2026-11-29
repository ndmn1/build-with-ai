using Acme.Ticketing.Application.Abstractions;
using Serilog.Core;
using Serilog.Events;

namespace Acme.Ticketing.Api.Observability;

/// <summary>Adds <c>UserId</c> from <see cref="ICurrentUser"/> to log events written during a request (OBS-03).</summary>
public sealed class CurrentUserEnricher(IHttpContextAccessor httpContextAccessor) : ILogEventEnricher
{
    public const string PropertyName = "UserId";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        var context = httpContextAccessor.HttpContext;
        if (context is null)
        {
            return;
        }

        try
        {
            if (context.RequestServices?.GetService<ICurrentUser>() is { } user)
            {
                logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(PropertyName, user.UserId));
            }
        }
        catch (ObjectDisposedException)
        {
            // The request's services are gone (the log event was written after the request ended).
        }
    }
}
