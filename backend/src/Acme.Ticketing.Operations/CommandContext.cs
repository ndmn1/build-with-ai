using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Operations;

/// <summary>What a command needs: its arguments, one DI scope, the three streams, the operator and the clock.</summary>
public sealed class CommandContext(
    ParsedArgs args,
    IServiceProvider services,
    TextReader input,
    TextWriter output,
    TextWriter error,
    string operatorName,
    ILogger logger,
    TimeProvider clock)
{
    public ParsedArgs Args { get; } = args;

    public IServiceProvider Services { get; } = services;

    public TextReader Input { get; } = input;

    public TextWriter Output { get; } = output;

    public TextWriter Error { get; } = error;

    public string Operator { get; } = operatorName;

    public ILogger Logger { get; } = logger;

    public TimeProvider Clock { get; } = clock;

    public bool Json => Args.Flag("json");
}

/// <summary>One command of the tool. Returns the exit code: 0 success, 3 nothing matched; throws <see cref="UsageException"/> for exit 1.</summary>
public interface IOperationsCommand
{
    Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken);
}

public static class ExitCodes
{
    public const int Success = 0;

    public const int Usage = 1;

    public const int DatabaseUnreachable = 2;

    public const int NothingMatched = 3;
}
