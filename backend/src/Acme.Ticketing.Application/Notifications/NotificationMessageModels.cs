namespace Acme.Ticketing.Application.Notifications;

/// <summary>Input for <see cref="INotificationMessageService.QueueTestAsync"/>: the channel and the address the test goes to (kept only for the test).</summary>
public sealed record QueueTestMessageCommand(string Channel, string To)
{
    public override string ToString() => $"QueueTestMessageCommand {{ Channel = {Channel}, To = *** }}";
}

/// <summary>
/// One delivery to one recipient on one channel as the API returns it. <see cref="Recipient"/> is always masked; <see cref="Reason"/> is a code of
/// <see cref="ReasonCodes"/> with at most the masked 200 characters of provider text (research R128).
/// </summary>
public sealed record NotificationMessageResponse(
    Guid Id,
    string Kind,
    string Channel,
    string Recipient,
    string Status,
    int Attempts,
    string? Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt,
    Guid? EventMessageId);
