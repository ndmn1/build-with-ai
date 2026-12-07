namespace Acme.Ticketing.Application.Messaging;

/// <summary>What a consumer delivery came to (contracts/events.md rule 2): acknowledge, try again later, or set aside.</summary>
public abstract record ConsumerResult
{
    public static ConsumerResult Ack { get; } = new ConsumerAck();

    public static ConsumerResult Retry(TimeSpan delay) => new ConsumerRetry(delay);

    public static ConsumerResult Dead(string reason) => new ConsumerDead(reason);
}

public sealed record ConsumerAck : ConsumerResult;

public sealed record ConsumerRetry(TimeSpan Delay) : ConsumerResult;

public sealed record ConsumerDead(string Reason) : ConsumerResult;
