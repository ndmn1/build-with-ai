using System.Net;
using System.Net.Sockets;
using System.Text;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Infrastructure.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Amazon.Runtime;
using Amazon.SimpleNotificationService.Model;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// T059 (R124). <see cref="SmtpEmailSender"/> is verified against the real Mailpit container (content, headers, a cut connection, a
/// black hole) and against a small scripted SMTP server for the answers Mailpit never gives (a refused recipient or sender, a 4xx answer).
/// <see cref="SnsSmsSender"/> is verified against a fake SNS client only: no test calls AWS, so the AWS client wiring itself is checked by
/// deployment, not here. <see cref="RecordingSender"/> is checked for what it records.
/// </summary>
public sealed class NotificationSendersTests : IAsyncLifetime
{
    private readonly List<IAsyncDisposable> _disposables = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var disposable in _disposables)
        {
            await disposable.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    private static OutgoingMessage Email(string to, string? html = "<p>Hello <b>Ada</b></p>", string? replyTo = "help@acme.test", string? sender = "Acme Events") =>
        new(Guid.NewGuid(), "email", to, sender, replyTo, null, "Your tickets", "Hello Ada", html);

    private static SmtpEmailSender SmtpSender(int port, int timeoutSeconds = 5, string? username = null, string? password = null) =>
        new(Options.Create(new NotificationOptions
        {
            SendTimeoutSeconds = timeoutSeconds,
            Email = new EmailOptions
            {
                FromAddress = "tickets@acme.test",
                Smtp = new SmtpOptions { Host = "127.0.0.1", Port = port, Security = SmtpOptions.NoSecurity, Username = username, Password = password },
            },
        }));

    [Fact]
    public async Task The_smtp_sender_delivers_subject_text_and_html_parts_from_and_reply_to_through_mailpit()
    {
        await PostgresFixture.Current.EnsureMailpitAsync();
        using var mailpit = new MailpitClient(PostgresFixture.Current.MailpitApiUrl);
        await mailpit.ClearAsync(TestContext.Current.CancellationToken);
        var recipient = $"buyer-{Guid.NewGuid():N}@example.test";

        var outcome = await SmtpSender(PostgresFixture.Current.MailpitSmtpPort).SendAsync(Email(recipient), TestContext.Current.CancellationToken);

        outcome.ShouldBeOfType<SendSucceeded>();
        var mail = (await mailpit.WaitForAsync(1, recipient, cancellationToken: TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        var read = await mailpit.ReadAsync(mail.Id, TestContext.Current.CancellationToken);
        read.Subject.ShouldBe("Your tickets");
        read.From.ShouldBe("tickets@acme.test");
        read.ReplyTo.ShouldBe("help@acme.test");
        read.Text.ShouldContain("Hello Ada");
        read.Html.ShouldContain("<b>Ada</b>");
    }

    [Fact]
    public async Task A_message_without_an_html_part_is_plain_text_only()
    {
        await PostgresFixture.Current.EnsureMailpitAsync();
        using var mailpit = new MailpitClient(PostgresFixture.Current.MailpitApiUrl);
        var recipient = $"plain-{Guid.NewGuid():N}@example.test";

        (await SmtpSender(PostgresFixture.Current.MailpitSmtpPort).SendAsync(Email(recipient, html: null, replyTo: null), TestContext.Current.CancellationToken)).ShouldBeOfType<SendSucceeded>();

        var read = await mailpit.ReadAsync((await mailpit.WaitForAsync(1, recipient, cancellationToken: TestContext.Current.CancellationToken)).Single().Id, TestContext.Current.CancellationToken);
        read.Text.ShouldContain("Hello Ada");
        read.Html.ShouldBeEmpty();
        read.ReplyTo.ShouldBeNull();
    }

    [Fact]
    public async Task An_address_that_cannot_be_parsed_is_permanent()
    {
        var outcome = await SmtpSender(1).SendAsync(Email("not an address"), TestContext.Current.CancellationToken);

        outcome.ShouldBeOfType<SendPermanent>().Reason.ShouldBe(ReasonCodes.InvalidRecipient);
    }

    [Fact]
    public async Task A_recipient_the_server_refuses_is_permanent_invalid_recipient()
    {
        var server = await StartServerAsync(ScriptedSmtpServer.Answer.RefuseRecipient);

        var outcome = await SmtpSender(server.Port).SendAsync(Email("nobody@example.test"), TestContext.Current.CancellationToken);

        var permanent = outcome.ShouldBeOfType<SendPermanent>();
        permanent.Reason.ShouldBe(ReasonCodes.InvalidRecipient);
        permanent.Detail.ShouldNotBeNull().ShouldNotContain("nobody");
    }

    [Fact]
    public async Task A_sender_the_server_refuses_is_permanent_sender_refused()
    {
        var server = await StartServerAsync(ScriptedSmtpServer.Answer.RefuseSender);

        var outcome = await SmtpSender(server.Port).SendAsync(Email("buyer@example.test"), TestContext.Current.CancellationToken);

        outcome.ShouldBeOfType<SendPermanent>().Reason.ShouldBe(ReasonCodes.SenderRefused);
    }

    [Fact]
    public async Task A_temporary_answer_of_the_server_is_transient()
    {
        var server = await StartServerAsync(ScriptedSmtpServer.Answer.TemporaryFailure);

        var outcome = await SmtpSender(server.Port).SendAsync(Email("buyer@example.test"), TestContext.Current.CancellationToken);

        outcome.ShouldBeOfType<SendTransient>().Reason.ShouldBe(ReasonCodes.ProviderUnavailable);
    }

    [Fact]
    public async Task A_cut_connection_is_transient()
    {
        await PostgresFixture.Current.EnsureMailpitAsync();
        var proxy = new TcpFaultProxy("127.0.0.1", PostgresFixture.Current.MailpitSmtpPort);
        _disposables.Add(proxy);
        proxy.Cut();

        var outcome = await SmtpSender(proxy.Port).SendAsync(Email("buyer@example.test"), TestContext.Current.CancellationToken);

        outcome.ShouldBeOfType<SendTransient>();
    }

    [Fact]
    public async Task A_server_that_never_answers_is_transient_within_the_send_timeout()
    {
        await PostgresFixture.Current.EnsureMailpitAsync();
        var proxy = new TcpFaultProxy("127.0.0.1", PostgresFixture.Current.MailpitSmtpPort);
        _disposables.Add(proxy);
        proxy.BlackHole();
        var started = DateTime.UtcNow;

        var outcome = await SmtpSender(proxy.Port, timeoutSeconds: 1).SendAsync(Email("buyer@example.test"), TestContext.Current.CancellationToken);

        outcome.ShouldBeOfType<SendTransient>();
        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task The_smtp_password_never_appears_in_the_outcome()
    {
        await PostgresFixture.Current.EnsureMailpitAsync();
        const string Password = "s3cr3t-smtp-pass-word";

        var outcome = await SmtpSender(PostgresFixture.Current.MailpitSmtpPort, username: "mailer", password: Password).SendAsync(Email("buyer@example.test"), TestContext.Current.CancellationToken);

        outcome.ToString().ShouldNotContain(Password);
        outcome.ShouldNotBeOfType<SendSucceeded>("Mailpit offers no authentication, so asking for it is refused");
    }

    [Fact]
    public async Task The_sns_sender_passes_number_text_and_sender_id_and_returns_the_provider_reference()
    {
        var client = new FakeSnsClient();

        var outcome = await new SnsSmsSender(client).SendAsync(new OutgoingMessage(Guid.NewGuid(), "sms", "+4915112345678", null, null, "AcmeTix", null, "Your order is paid", null), TestContext.Current.CancellationToken);

        outcome.ShouldBeOfType<SendSucceeded>().ProviderReference.ShouldBe("sns-1");
        client.Calls.ShouldHaveSingleItem().ShouldBe(("+4915112345678", "Your order is paid", "AcmeTix"));
    }

    [Fact]
    public async Task The_sns_sender_maps_provider_errors_to_permanent_or_transient()
    {
        async Task<SendOutcome> SendWith(Exception failure) =>
            await new SnsSmsSender(new FakeSnsClient { Failure = failure }).SendAsync(new OutgoingMessage(Guid.NewGuid(), "sms", "+4915112345678", null, null, null, null, "Hi", null), TestContext.Current.CancellationToken);

        (await SendWith(new InvalidParameterException("bad number +4915112345678"))).ShouldBeOfType<SendPermanent>().Reason.ShouldBe(ReasonCodes.InvalidRecipient);
        (await SendWith(new AuthorizationErrorException("denied"))).ShouldBeOfType<SendPermanent>().Reason.ShouldBe(ReasonCodes.SenderRefused);
        (await SendWith(new AmazonServiceException("teapot", null, HttpStatusCode.BadRequest))).ShouldBeOfType<SendPermanent>().Reason.ShouldBe(ReasonCodes.ProviderRejected);
        (await SendWith(new AmazonServiceException("slow down", null, HttpStatusCode.BadRequest) { ErrorCode = "Throttling" })).ShouldBeOfType<SendTransient>();
        (await SendWith(new AmazonServiceException("down", null, HttpStatusCode.ServiceUnavailable))).ShouldBeOfType<SendTransient>();
        (await SendWith(new HttpRequestException("network"))).ShouldBeOfType<SendTransient>();
        (await SendWith(new TimeoutException())).ShouldBeOfType<SendTransient>().Reason.ShouldBe(ReasonCodes.Timeout);

        var permanent = (await SendWith(new InvalidParameterException("bad number +4915112345678"))).ShouldBeOfType<SendPermanent>();
        permanent.ToString().ShouldNotContain("4915112345678", Case.Sensitive, "the provider's text, which may echo the number, is not kept");
    }

    [Fact]
    public async Task The_sns_sender_lets_cancellation_through_so_the_dispatcher_can_report_a_timeout()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var sender = new SnsSmsSender(new FakeSnsClient { Hang = true });

        await Should.ThrowAsync<OperationCanceledException>(() => sender.SendAsync(new OutgoingMessage(Guid.NewGuid(), "sms", "+4915112345678", null, null, null, null, "Hi", null), cancel.Token));
    }

    [Fact]
    public async Task The_recording_sender_records_what_it_receives_and_reports_sent()
    {
        var sender = new RecordingSender("sms");
        var message = new OutgoingMessage(Guid.NewGuid(), "sms", "+4915112345678", null, null, "AcmeTix", null, "Hello", null);

        var outcome = await sender.SendAsync(message, TestContext.Current.CancellationToken);

        outcome.ShouldBeOfType<SendSucceeded>();
        sender.Channel.ShouldBe("sms");
        sender.Sent.ShouldHaveSingleItem().ShouldBe(message);
    }

    private async Task<ScriptedSmtpServer> StartServerAsync(ScriptedSmtpServer.Answer answer)
    {
        var server = new ScriptedSmtpServer(answer);
        _disposables.Add(server);
        await Task.Yield();
        return server;
    }

    private sealed class FakeSnsClient : ISnsClient
    {
        private readonly List<(string Phone, string Text, string? SenderId)> _calls = [];

        public Exception? Failure { get; init; }

        public bool Hang { get; init; }

        public IReadOnlyList<(string Phone, string Text, string? SenderId)> Calls => _calls;

        public async Task<string?> PublishSmsAsync(string phoneNumber, string text, string? senderId, CancellationToken cancellationToken)
        {
            _calls.Add((phoneNumber, text, senderId));
            if (Hang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Failure is null ? "sns-1" : throw Failure;
        }
    }
}

/// <summary>A tiny SMTP server that gives one scripted answer at the recipient or sender step, for the replies Mailpit never gives.</summary>
internal sealed class ScriptedSmtpServer : IAsyncDisposable
{
    public enum Answer
    {
        RefuseRecipient,
        RefuseSender,
        TemporaryFailure,
    }

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Answer _answer;
    private readonly Task _loop;

    public ScriptedSmtpServer(Answer answer)
    {
        _answer = answer;
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _loop;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Stopped.
        }

        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(_stop.Token);
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                await writer.WriteLineAsync("220 scripted ESMTP");
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    var command = line.ToUpperInvariant();
                    if (command.StartsWith("EHLO", StringComparison.Ordinal) || command.StartsWith("HELO", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("250 scripted");
                    }
                    else if (command.StartsWith("MAIL FROM", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync(_answer == Answer.RefuseSender ? "553 5.1.8 sender address refused" : "250 OK");
                    }
                    else if (command.StartsWith("RCPT TO", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync(_answer switch
                        {
                            Answer.RefuseRecipient => "550 5.1.1 no such user here",
                            Answer.TemporaryFailure => "451 4.3.0 try again later",
                            _ => "250 OK",
                        });
                    }
                    else if (command.StartsWith("QUIT", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("221 bye");
                        return;
                    }
                    else
                    {
                        await writer.WriteLineAsync("250 OK");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // The client went away.
            }
        }
    }
}
