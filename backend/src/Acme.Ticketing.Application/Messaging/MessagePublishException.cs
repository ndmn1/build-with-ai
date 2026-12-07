namespace Acme.Ticketing.Application.Messaging;

/// <summary>The broker did not confirm a publish: timeout, refusal or lost connection. The relay releases the row and tries again.</summary>
public sealed class MessagePublishException : Exception
{
    public MessagePublishException()
    {
    }

    public MessagePublishException(string reasonTag)
        : base(reasonTag) => ReasonTag = reasonTag;

    public MessagePublishException(string reasonTag, Exception innerException)
        : base(reasonTag, innerException) => ReasonTag = reasonTag;

    /// <summary>One of <c>timeout</c>, <c>refused</c>, <c>breaker-open</c>, <c>connection</c> (the closed list of <c>messaging.events.publish_failures</c>).</summary>
    public string ReasonTag { get; } = "connection";
}

/// <summary>A serialized envelope or payload is over <see cref="EnvelopeSerializer.MaxBytes"/>.</summary>
public sealed class EnvelopeTooLargeException : Exception
{
    public EnvelopeTooLargeException()
        : base("The message is larger than the allowed size.")
    {
    }

    public EnvelopeTooLargeException(string message)
        : base(message)
    {
    }

    public EnvelopeTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
