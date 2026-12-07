using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.Operations.Commands;

/// <summary><c>events dead list</c>: newest first, default 50, at most 1 000.</summary>
public sealed class DeadListCommand : IOperationsCommand
{
    public async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Args.Allow("tenant", "consumer", "type", "limit");
        var filter = new DeadEventFilter(
            context.Args.GuidOption("tenant"),
            context.Args.Option("consumer"),
            context.Args.Option("type"),
            context.Args.IntOption("limit", 1, DeadEventService.MaxLimit) ?? 50);
        var rows = await context.Services.GetRequiredService<DeadEventService>().ListAsync(filter, cancellationToken);
        await Output.WriteRowsAsync(context, rows);
        return ExitCodes.Success;
    }
}

/// <summary><c>events dead show &lt;id&gt;</c>: the row and the outbox payload (identifiers and counts only).</summary>
public sealed class DeadShowCommand : IOperationsCommand
{
    public async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Args.Allow();
        var id = Targets.Id(context.Args);
        var row = await context.Services.GetRequiredService<DeadEventService>().GetAsync(id, cancellationToken);
        if (row is null)
        {
            await context.Error.WriteLineAsync($"No dead event {id}.");
            return ExitCodes.NothingMatched;
        }

        var db = context.Services.GetRequiredService<TicketingDbContext>();
        var payload = await db.OutboxMessages
            .IgnoreQueryFilters([TicketingDbContext.TenantFilter])
            .AsNoTracking()
            .Where(o => o.Id == row.MessageId)
            .Select(o => o.Payload)
            .FirstOrDefaultAsync(cancellationToken);
        if (context.Json)
        {
            var json = Output.ToJson(row);
            json["payload"] = payload is null ? null : JsonNode.Parse(payload);
            await context.Output.WriteLineAsync(json.ToJsonString());
        }
        else
        {
            await context.Output.WriteLineAsync(Output.ToLine(row));
            await context.Output.WriteLineAsync("payload\t" + (payload is null ? "(purged)" : JsonNode.Parse(payload)!.ToJsonString()));
        }

        return ExitCodes.Success;
    }
}

/// <summary><c>events dead replay &lt;id&gt;</c> or <c>--all [--tenant] [--consumer]</c>: asks the running service to republish.</summary>
public sealed class DeadReplayCommand : IOperationsCommand
{
    public const int UnfilteredLimit = 100;

    public async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Args.Allow("all", "tenant", "consumer", "yes");
        var service = context.Services.GetRequiredService<DeadEventService>();
        if (!context.Args.Flag("all"))
        {
            var id = Targets.Id(context.Args);
            if (await service.GetAsync(id, cancellationToken) is null || !await service.ReplayAsync(id, cancellationToken))
            {
                await context.Error.WriteLineAsync($"No dead event {id} to replay (unknown or already replayed).");
                return ExitCodes.NothingMatched;
            }

            OperationsLog.WriteOne(context.Logger, context.Operator, "events dead replay", id, 1);
            await Targets.PrintCountAsync(context, "replay requested", 1);
            return ExitCodes.Success;
        }

        if (context.Args.Words.Count > 3)
        {
            throw new UsageException("replay --all takes no id.");
        }

        var tenant = context.Args.GuidOption("tenant");
        var consumer = context.Args.Option("consumer");
        var db = context.Services.GetRequiredService<TicketingDbContext>();
        var matching = Targets.Rows(db, tenant, consumer).Where(d => d.ReplayedAt == null);
        var count = await matching.CountAsync(cancellationToken);
        if (count == 0)
        {
            await context.Error.WriteLineAsync("No dead event matched.");
            return ExitCodes.NothingMatched;
        }

        if (tenant is null && consumer is null && count > UnfilteredLimit)
        {
            throw new UsageException($"{count} dead events would be replayed; narrow it with --tenant or --consumer.");
        }

        if (!context.Args.Flag("yes") && !await Targets.ConfirmAsync(context, $"Replay {count} dead event(s)?"))
        {
            await context.Error.WriteLineAsync("Cancelled.");
            return ExitCodes.Usage;
        }

        var now = context.Clock.GetUtcNow();
        var marked = await matching.ExecuteUpdateAsync(s => s.SetProperty(d => d.ReplayRequestedAt, d => d.ReplayRequestedAt ?? now), cancellationToken);
        OperationsLog.Write(context.Logger, context.Operator, "events dead replay --all", marked);
        await Targets.PrintCountAsync(context, "replay requested", marked);
        return ExitCodes.Success;
    }
}

/// <summary><c>events dead remove &lt;id&gt;</c> or <c>--older-than &lt;days&gt;</c>: deletes the row; refuses a pending replay.</summary>
public sealed class DeadRemoveCommand : IOperationsCommand
{
    public async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Args.Allow("older-than", "tenant", "consumer");
        var service = context.Services.GetRequiredService<DeadEventService>();
        if (context.Args.IntOption("older-than", 1, 3650) is not { } days)
        {
            var id = Targets.Id(context.Args);
            var row = await service.GetAsync(id, cancellationToken);
            if (row is null)
            {
                await context.Error.WriteLineAsync($"No dead event {id}.");
                return ExitCodes.NothingMatched;
            }

            if (row.ReplayRequestedAt is not null && row.ReplayedAt is null)
            {
                await context.Error.WriteLineAsync($"Dead event {id} has a pending replay; it is not removed.");
                return ExitCodes.Usage;
            }

            var removed = await service.RemoveAsync(id, cancellationToken);
            OperationsLog.WriteOne(context.Logger, context.Operator, "events dead remove", id, removed ? 1 : 0);
            await Targets.PrintCountAsync(context, "removed", removed ? 1 : 0);
            return removed ? ExitCodes.Success : ExitCodes.NothingMatched;
        }

        if (context.Args.Words.Count > 3)
        {
            throw new UsageException("remove --older-than takes no id.");
        }

        var cutoff = context.Clock.GetUtcNow().AddDays(-days);
        var db = context.Services.GetRequiredService<TicketingDbContext>();
        var old = Targets.Rows(db, context.Args.GuidOption("tenant"), context.Args.Option("consumer")).Where(d => d.DeadAt < cutoff);
        var pending = await old.CountAsync(d => d.ReplayRequestedAt != null && d.ReplayedAt == null, cancellationToken);
        var deleted = await old.Where(d => d.ReplayRequestedAt == null || d.ReplayedAt != null).ExecuteDeleteAsync(cancellationToken);
        OperationsLog.Write(context.Logger, context.Operator, "events dead remove --older-than", deleted);
        await Targets.PrintCountAsync(context, "removed", deleted, pending);
        if (deleted == 0)
        {
            await context.Error.WriteLineAsync(pending > 0 ? $"{pending} row(s) have a pending replay; none removed." : "No dead event matched.");
            return pending > 0 ? ExitCodes.Usage : ExitCodes.NothingMatched;
        }

        return ExitCodes.Success;
    }
}

internal static class Targets
{
    /// <summary>The id after the command words (<c>events dead &lt;verb&gt; &lt;id&gt;</c>).</summary>
    public static Guid Id(ParsedArgs args)
    {
        if (args.Words.Count != 4)
        {
            throw new UsageException("Give exactly one dead event id.");
        }

        return Guid.TryParse(args.Words[3], out var id) ? id : throw new UsageException("The id must be a GUID.");
    }

    public static IQueryable<Acme.Ticketing.Infrastructure.Messaging.DeadEventRow> Rows(TicketingDbContext db, Guid? tenant, string? consumer)
    {
        var rows = db.DeadEvents.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).AsQueryable();
        if (tenant is { } t)
        {
            rows = rows.Where(d => d.TenantId == t);
        }

        if (!string.IsNullOrEmpty(consumer))
        {
            rows = rows.Where(d => d.Consumer == consumer);
        }

        return rows;
    }

    public static async Task<bool> ConfirmAsync(CommandContext context, string question)
    {
        await context.Error.WriteAsync(question + " [y/N] ");
        var answer = await context.Input.ReadLineAsync();
        return string.Equals(answer?.Trim(), "y", StringComparison.OrdinalIgnoreCase) || string.Equals(answer?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task PrintCountAsync(CommandContext context, string what, int count, int? skippedPending = null)
    {
        if (context.Json)
        {
            var json = new JsonObject { ["result"] = what, ["count"] = count };
            if (skippedPending is { } skipped)
            {
                json["skippedPending"] = skipped;
            }

            await context.Output.WriteLineAsync(json.ToJsonString());
        }
        else
        {
            await context.Output.WriteLineAsync($"{what}\t{count}" + (skippedPending is { } s and > 0 ? $"\tskipped-pending\t{s}" : string.Empty));
        }
    }
}
