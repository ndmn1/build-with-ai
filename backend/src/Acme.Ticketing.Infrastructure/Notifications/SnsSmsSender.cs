using Acme.Ticketing.Application.Notifications;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>The one SNS call the sender needs, so tests replace AWS with a fake (research R124).</summary>
public interface ISnsClient
{
    /// <summary>Publishes a transactional SMS and returns the provider message ID.</summary>
    Task<string?> PublishSmsAsync(string phoneNumber, string text, string? senderId, CancellationToken cancellationToken);
}

/// <summary>
/// The <c>sms</c> channel over Amazon SNS (research R124). AWSSDK is referenced only here. The region and an optional emulator
/// <c>ServiceUrl</c> come from <c>Notifications:Sms:Sns</c>; credentials come from the default AWS chain (a role or a secret store when
/// deployed), never from a setting. Verified against a fake <see cref="ISnsClient"/> only; no test calls AWS. Delivery problems never
/// throw: a malformed number or a refused sender is permanent, throttling, a 5xx answer, a network failure or a timeout is transient.
/// The provider's message text is never kept (it may echo the number).
/// </summary>
public sealed class SnsSmsSender(ISnsClient client) : INotificationSender
{
    public string Channel => Domain.Notifications.ChannelRules.Sms;

    public async Task<SendOutcome> SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            return SendOutcome.Sent(await client.PublishSmsAsync(message.To, message.Text, message.SmsSenderId, cancellationToken));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidParameterException)
        {
            return SendOutcome.Permanent(ReasonCodes.InvalidRecipient, "InvalidParameter");
        }
        catch (AuthorizationErrorException)
        {
            return SendOutcome.Permanent(ReasonCodes.SenderRefused, "AuthorizationError");
        }
        catch (AmazonServiceException exception) when ((int)exception.StatusCode is >= 400 and < 500 && (int)exception.StatusCode != 429 && !IsThrottle(exception))
        {
            return SendOutcome.Permanent(ReasonCodes.ProviderRejected, exception.GetType().Name);
        }
        catch (TimeoutException)
        {
            return SendOutcome.Transient(ReasonCodes.Timeout);
        }
#pragma warning disable CA1031 // Throttling, 5xx, network and any other failure of the provider call is transient, reported by type only.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            return SendOutcome.Transient(ReasonCodes.ProviderUnavailable, exception.GetType().Name);
        }
    }

    private static bool IsThrottle(AmazonServiceException exception) =>
        exception.ErrorCode is "Throttling" or "ThrottledException" or "RequestLimitExceeded";
}

/// <summary>The AWS implementation of <see cref="ISnsClient"/>, created lazily so a host without SMS never builds an AWS client.</summary>
public sealed class AwsSnsClient(Microsoft.Extensions.Options.IOptions<NotificationOptions> options) : ISnsClient, IDisposable
{
    private readonly Lock _gate = new();
    private AmazonSimpleNotificationServiceClient? _client;

    public async Task<string?> PublishSmsAsync(string phoneNumber, string text, string? senderId, CancellationToken cancellationToken)
    {
        var request = new PublishRequest { PhoneNumber = phoneNumber, Message = text };
        request.MessageAttributes["AWS.SNS.SMS.SMSType"] = new MessageAttributeValue { DataType = "String", StringValue = "Transactional" };
        if (!string.IsNullOrWhiteSpace(senderId))
        {
            request.MessageAttributes["AWS.SNS.SMS.SenderID"] = new MessageAttributeValue { DataType = "String", StringValue = senderId };
        }

        var response = await Client().PublishAsync(request, cancellationToken);
        return response.MessageId;
    }

    public void Dispose() => _client?.Dispose();

    private AmazonSimpleNotificationServiceClient Client()
    {
        lock (_gate)
        {
            if (_client is not null)
            {
                return _client;
            }

            var sns = options.Value.Sms.Sns;
            var config = new AmazonSimpleNotificationServiceConfig();
            if (!string.IsNullOrWhiteSpace(sns.ServiceUrl))
            {
                config.ServiceURL = sns.ServiceUrl;
            }
            else if (!string.IsNullOrWhiteSpace(sns.Region))
            {
                config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(sns.Region);
            }

            return _client = new AmazonSimpleNotificationServiceClient(config);
        }
    }
}
