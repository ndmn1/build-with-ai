using System.Collections.Concurrent;
using Acme.Ticketing.Application.Notifications;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// A sender that only records what it receives (<c>Notifications:Email:Provider=Recording</c>, <c>Notifications:Sms:Provider=Recording</c>):
/// the local and test choice for a channel with no provider. It keeps the last <see cref="Capacity"/> messages in memory and never
/// logs a message's content or address.
/// </summary>
public sealed class RecordingSender(string channel) : INotificationSender
{
    public const int Capacity = 1000;

    private readonly ConcurrentQueue<OutgoingMessage> _sent = new();

    public string Channel { get; } = channel;

    /// <summary>The recorded messages, oldest first.</summary>
    public IReadOnlyList<OutgoingMessage> Sent => [.. _sent];

    public Task<SendOutcome> SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        _sent.Enqueue(message);
        while (_sent.Count > Capacity && _sent.TryDequeue(out _))
        {
        }

        return Task.FromResult(SendOutcome.Sent($"recorded-{message.MessageId:N}"));
    }
}
