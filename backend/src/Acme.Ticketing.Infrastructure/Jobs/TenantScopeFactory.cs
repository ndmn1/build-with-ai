using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// <see cref="ITenantScopeFactory"/> (research R70, R80): a new scope from the root provider, the organizer set first so the
/// <c>Tenant</c> filter, the tenant stamping and the audit record's tenant all apply, then the run's correlation ID. The
/// current user is left unset, so the actor is <c>system</c>. The scope is disposed when the work ends.
/// </summary>
public sealed class TenantScopeFactory(IServiceProvider rootProvider) : ITenantScopeFactory
{
    public async Task<T> RunAsync<T>(Guid tenantId, string correlationId, Func<IServiceProvider, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var scope = rootProvider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(tenantId);
        scope.ServiceProvider.GetRequiredService<ICorrelationContextWriter>().Use(correlationId);
        return await work(scope.ServiceProvider);
    }
}
