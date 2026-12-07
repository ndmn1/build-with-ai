using System.Globalization;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.Operations.Commands;

/// <summary><c>events outbox stats</c>: the figures of the outbox gauges.</summary>
public sealed class OutboxStatsCommand : IOperationsCommand
{
    public async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Args.Allow();
        var stats = await context.Services.GetRequiredService<IOutboxStore>().PendingStatsAsync(cancellationToken);
        var db = context.Services.GetRequiredService<TicketingDbContext>();
        var published = await db.OutboxMessages.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).CountAsync(o => o.PublishedAt != null, cancellationToken);
        var oldest = stats.OldestAge is { } age ? (long)age.TotalSeconds : (long?)null;
        if (context.Json)
        {
            await context.Output.WriteLineAsync(new JsonObject
            {
                ["unpublished"] = stats.Pending,
                ["oldestAgeSeconds"] = oldest,
                ["publishedInRetention"] = published,
            }.ToJsonString());
        }
        else
        {
            await context.Output.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"unpublished\t{stats.Pending}\toldest-age-seconds\t{(oldest is { } o ? o.ToString(CultureInfo.InvariantCulture) : "-")}\tpublished-in-retention\t{published}"));
        }

        return ExitCodes.Success;
    }
}
