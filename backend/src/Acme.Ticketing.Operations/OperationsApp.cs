using Acme.Ticketing.Operations.Commands;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Acme.Ticketing.Operations;

/// <summary>
/// Runs one command line (contracts/operations-cli.md): parses it, builds the providers through <paramref name="providerFactory"/> (never a host),
/// runs the command in one scope and maps the outcome to the exit code: 0 success, 1 usage or validation, 2 database unreachable, 3 nothing matched.
/// </summary>
public sealed class OperationsApp(
    Func<ServiceProvider> providerFactory,
    TextReader input,
    TextWriter output,
    TextWriter error,
    string operatorName,
    TimeProvider? clock = null)
{
    public const string Usage = """
        Usage: ticketing-ops events dead list [--tenant <id>] [--consumer <name>] [--type <type>] [--limit <n>] [--json]
               ticketing-ops events dead show <id> [--json]
               ticketing-ops events dead replay <id> | --all [--tenant <id>] [--consumer <name>] [--yes] [--json]
               ticketing-ops events dead remove <id> | --older-than <days> [--tenant <id>] [--consumer <name>] [--json]
               ticketing-ops events outbox stats [--json]
        Exit codes: 0 done, 1 usage or validation error, 2 database unreachable, 3 nothing matched.
        """;

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        ParsedArgs parsed;
        IOperationsCommand command;
        try
        {
            parsed = ParsedArgs.Parse(args);
            if (parsed.Flag("help") || parsed.Words.Count == 0)
            {
                await output.WriteLineAsync(Usage);
                return parsed.Flag("help") ? ExitCodes.Success : ExitCodes.Usage;
            }

            command = Resolve(parsed.Words);
        }
        catch (UsageException ex)
        {
            await error.WriteLineAsync(ex.Message);
            await error.WriteLineAsync(Usage);
            return ExitCodes.Usage;
        }

        try
        {
            await using var provider = providerFactory();
            await using var scope = provider.CreateAsyncScope();
            var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("ticketing-ops");
            var context = new CommandContext(parsed, scope.ServiceProvider, input, output, error, operatorName, logger, clock ?? TimeProvider.System);
            return await command.ExecuteAsync(context, cancellationToken);
        }
        catch (UsageException ex)
        {
            await error.WriteLineAsync(ex.Message);
            return ExitCodes.Usage;
        }
        catch (OptionsValidationException ex)
        {
            // The messages name the setting, never its value.
            await error.WriteLineAsync("Configuration error: " + string.Join(' ', ex.Failures));
            return ExitCodes.Usage;
        }
        catch (Exception ex) when (IsUnreachable(ex))
        {
            await error.WriteLineAsync("The database cannot be reached.");
            return ExitCodes.DatabaseUnreachable;
        }
    }

    private static IOperationsCommand Resolve(IReadOnlyList<string> words) => words switch
    {
        ["events", "dead", "list", ..] => new DeadListCommand(),
        ["events", "dead", "show", ..] => new DeadShowCommand(),
        ["events", "dead", "replay", ..] => new DeadReplayCommand(),
        ["events", "dead", "remove", ..] => new DeadRemoveCommand(),
        ["events", "outbox", "stats"] => new OutboxStatsCommand(),
        _ => throw new UsageException($"Unknown command '{string.Join(' ', words)}'."),
    };

    private static bool IsUnreachable(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is NpgsqlException and not PostgresException or System.Net.Sockets.SocketException or TimeoutException)
            {
                return true;
            }
        }

        return false;
    }
}
