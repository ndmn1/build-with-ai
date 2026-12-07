using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Caching;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// The one connection of the RabbitMQ transport (feature 012, INT-02, research R115). Created lazily on first use, never in a constructor: a broker
/// that is down at start leaves the service running with <see cref="MessagingState.TransportUnavailable"/> set. After the first connect the client
/// recovers connection, channels, topology and consumers by itself. Publishing uses one channel with publisher confirms; timeouts come from
/// <c>Messaging:RabbitMq:PublishTimeoutMilliseconds</c>. The connection string is a secret: it is read here only to open the connection and is never logged.
/// </summary>
public sealed class RabbitMqConnection(IOptions<MessagingOptions> options, MessagingState state, ILogger<RabbitMqConnection> logger, TimeProvider? clock = null) : IAsyncDisposable
{
    private static readonly TimeSpan RecoveryInterval = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LogRateLimiter _limiter = new(clock ?? TimeProvider.System);
    private IConnection? _connection;
    private IChannel? _publishChannel;
    private bool _disposed;

    private RabbitMqOptions Settings => options.Value.RabbitMq;

    /// <summary>The open connection, connecting first if needed. Sets <see cref="MessagingState.TransportUnavailable"/> on failure and rethrows.</summary>
    public async Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        var current = _connection;
        if (current is { IsOpen: true })
        {
            return current;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection is { IsOpen: true } open)
            {
                return open;
            }

            if (_connection is not null)
            {
                // Known but down: the client is recovering it. Do not open a second connection beside it.
                state.TransportUnavailable = true;
                throw new MessagePublishException("connection");
            }

            var factory = new ConnectionFactory
            {
                Uri = new Uri(Settings.ConnectionString!),
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
                NetworkRecoveryInterval = RecoveryInterval,
                RequestedConnectionTimeout = Settings.PublishTimeout,
                ContinuationTimeout = Settings.PublishTimeout,
                HandshakeContinuationTimeout = Settings.PublishTimeout,
            };

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Settings.PublishTimeout);
            try
            {
                var connection = await factory.CreateConnectionAsync("acme-ticketing", timeout.Token);
                connection.ConnectionShutdownAsync += (_, args) =>
                {
                    if (args.Initiator != ShutdownInitiator.Application)
                    {
                        state.TransportUnavailable = true;
                        RabbitMqLog.ConnectionLost(logger);
                    }

                    return Task.CompletedTask;
                };
                connection.RecoverySucceededAsync += (_, _) =>
                {
                    state.TransportUnavailable = false;
                    RabbitMqLog.Recovered(logger);
                    return Task.CompletedTask;
                };
                _connection = connection;
                state.TransportUnavailable = false;
                RabbitMqLog.Connected(logger);
                return connection;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                state.TransportUnavailable = true;
                if (_limiter.TryPass("connect", out var suppressed))
                {
                    RabbitMqLog.ConnectFailed(logger, ex.GetType().Name, suppressed);
                }

                throw new MessagePublishException(ex is OperationCanceledException ? "timeout" : "connection", ex);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A new channel without confirms, for declarations and consumers.</summary>
    public async Task<IChannel> CreateChannelAsync(CancellationToken cancellationToken)
    {
        var connection = await GetConnectionAsync(cancellationToken);
        return await connection.CreateChannelAsync(cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Publishes one message and returns when the broker has confirmed it. Throws <see cref="MessagePublishException"/> (<c>timeout</c>,
    /// <c>refused</c> or <c>connection</c>) otherwise.
    /// </summary>
    public async Task PublishAsync(string exchange, string routingKey, bool mandatory, BasicProperties properties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Settings.PublishTimeout);
        try
        {
            var channel = await GetPublishChannelAsync(timeout.Token);
            await channel.BasicPublishAsync(exchange, routingKey, mandatory, properties, body, timeout.Token);
        }
        catch (MessagePublishException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MessagePublishException("timeout");
        }
        catch (PublishException ex)
        {
            throw new MessagePublishException("refused", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new MessagePublishException("connection", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        IConnection? connection;
        IChannel? channel;
        await _gate.WaitAsync();
        try
        {
            _disposed = true;
            connection = _connection;
            channel = _publishChannel;
            _connection = null;
            _publishChannel = null;
        }
        finally
        {
            _gate.Release();
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            if (channel is not null)
            {
                await channel.DisposeAsync();
            }

            if (connection is not null)
            {
                await connection.CloseAsync(timeout.Token);
                await connection.DisposeAsync();
            }
        }
#pragma warning disable CA1031 // Shutdown must not throw: a broker that is gone has nothing left to close.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private async Task<IChannel> GetPublishChannelAsync(CancellationToken cancellationToken)
    {
        var connection = await GetConnectionAsync(cancellationToken);
        var channel = _publishChannel;
        if (channel is { IsOpen: true })
        {
            return channel;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_publishChannel is { IsOpen: true } open)
            {
                return open;
            }

            if (_publishChannel is not null)
            {
                await _publishChannel.DisposeAsync();
                _publishChannel = null;
            }

            _publishChannel = await connection.CreateChannelAsync(
                new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
                cancellationToken);
            return _publishChannel;
        }
        finally
        {
            _gate.Release();
        }
    }
}
