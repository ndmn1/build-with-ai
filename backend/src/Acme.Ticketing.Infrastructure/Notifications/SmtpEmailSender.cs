using System.Net.Sockets;
using Acme.Ticketing.Application.Notifications;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// The <c>email</c> channel over SMTP with MailKit (research R124): one connection per message (the dispatcher bounds concurrency),
/// the connect and command timeout from <c>Notifications:SendTimeoutSeconds</c>, TLS as <c>Notifications:Email:Smtp:Security</c> says
/// (<c>None</c> only for a local Mailpit). Delivery problems never throw: a refused recipient or sender, or a rejected message, is
/// <see cref="SendOutcome.Permanent"/>; a cut connection, a timeout or a 4xx answer is <see cref="SendOutcome.Transient"/>. The SMTP
/// password is used only to authenticate and never appears in an outcome or a log; the detail is an exception type name or a status
/// code, never provider text, which may echo an address.
/// </summary>
public sealed class SmtpEmailSender(IOptions<NotificationOptions> options) : INotificationSender
{
    public string Channel => Domain.Notifications.ChannelRules.Email;

    public async Task<SendOutcome> SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var settings = options.Value;
        MimeMessage mime;
        try
        {
            mime = Build(message, settings.Email.FromAddress);
        }
        catch (Exception exception) when (exception is ParseException or FormatException or ArgumentException)
        {
            return SendOutcome.Permanent(ReasonCodes.InvalidRecipient, "address could not be parsed");
        }

        var smtp = settings.Email.Smtp;
        using var client = new SmtpClient { Timeout = Math.Max(1, settings.SendTimeoutSeconds) * 1000 };
        try
        {
            await client.ConnectAsync(smtp.Host ?? string.Empty, smtp.Port, SecurityOf(smtp.Security), cancellationToken);
            if (!string.IsNullOrEmpty(smtp.Username))
            {
                await client.AuthenticateAsync(smtp.Username, smtp.Password ?? string.Empty, cancellationToken);
            }

            await client.SendAsync(mime, cancellationToken);
            await client.DisconnectAsync(true, CancellationToken.None);
            return SendOutcome.Sent(mime.MessageId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SmtpCommandException exception)
        {
            return Map(exception);
        }
        catch (AuthenticationException)
        {
            return SendOutcome.Permanent(ReasonCodes.ProviderRejected, "authentication failed");
        }
        catch (NotSupportedException)
        {
            return SendOutcome.Permanent(ReasonCodes.ProviderRejected, "authentication not supported by the server");
        }
        catch (TimeoutException)
        {
            return SendOutcome.Transient(ReasonCodes.Timeout);
        }
#pragma warning disable CA1031 // Any other failure of the provider call is a transient provider problem, reported by type only.
        catch (Exception exception) when (exception is IOException or SocketException or SslHandshakeException or ProtocolException or ServiceNotConnectedException or ServiceNotAuthenticatedException or InvalidOperationException)
#pragma warning restore CA1031
        {
            return SendOutcome.Transient(ReasonCodes.ProviderUnavailable, exception.GetType().Name);
        }
    }

    private static MimeMessage Build(OutgoingMessage message, string? fromAddress)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(message.SenderName, fromAddress ?? string.Empty));
        if (!string.IsNullOrWhiteSpace(message.ReplyTo))
        {
            mime.ReplyTo.Add(MailboxAddress.Parse(message.ReplyTo));
        }

        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject ?? string.Empty;
        var body = new BodyBuilder { TextBody = message.Text, HtmlBody = message.Html };
        mime.Body = body.ToMessageBody();
        return mime;
    }

    private static SecureSocketOptions SecurityOf(string security) => security switch
    {
        SmtpOptions.NoSecurity => SecureSocketOptions.None,
        SmtpOptions.Tls => SecureSocketOptions.SslOnConnect,
        _ => SecureSocketOptions.StartTls,
    };

    private static SendOutcome Map(SmtpCommandException exception)
    {
        var code = (int)exception.StatusCode;
        var detail = $"smtp {code}";
        if (code is >= 400 and < 500)
        {
            return SendOutcome.Transient(ReasonCodes.ProviderUnavailable, detail);
        }

        return exception.ErrorCode switch
        {
            SmtpErrorCode.RecipientNotAccepted => SendOutcome.Permanent(ReasonCodes.InvalidRecipient, detail),
            SmtpErrorCode.SenderNotAccepted => SendOutcome.Permanent(ReasonCodes.SenderRefused, detail),
            _ => SendOutcome.Permanent(ReasonCodes.ProviderRejected, detail),
        };
    }
}
