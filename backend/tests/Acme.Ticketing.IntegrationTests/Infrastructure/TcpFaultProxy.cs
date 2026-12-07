using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// A TCP forwarder in front of a container (feature 011 research R110, generalized for the broker, SMTP and the backplane by feature 012 T025).
/// <see cref="Cut"/> refuses and drops connections,
/// <see cref="Delay"/> slows every chunk, <see cref="BlackHole"/> accepts and swallows without ever answering, <see cref="Restore"/> puts
/// it back. Each service copy can point at its own proxy, so one copy can lose a provider while another keeps it, and the container never
/// has to stop (its mapped port would change).
/// </summary>
public class TcpFaultProxy : IAsyncDisposable
{
    private enum Mode
    {
        Pass,
        Cut,
        BlackHole,
    }

    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly int _port = CacheTestMode.FreeTcpPort();
    private readonly ConcurrentDictionary<TcpClient, byte> _clients = new();
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;
    private volatile Mode _mode = Mode.Pass;
    private volatile int _delayMilliseconds;

    /// <summary>Creates a proxy to <paramref name="host"/> and <paramref name="port"/> and starts listening.</summary>
    public TcpFaultProxy(string host, int port)
    {
        _targetHost = host == "localhost" ? "127.0.0.1" : host;
        _targetPort = port;
        Listen();
    }

    /// <summary>The address a service copy connects to: <c>127.0.0.1:port</c>.</summary>
    public string Endpoint => $"127.0.0.1:{_port}";

    /// <summary>The listening port a service copy connects to.</summary>
    public int Port => _port;

    public void Cut()
    {
        _mode = Mode.Cut;
        StopListening();
        DropConnections();
    }

    public void Delay(int milliseconds)
    {
        _delayMilliseconds = milliseconds;
        _mode = Mode.Pass;
        Listen();
    }

    public void BlackHole()
    {
        _mode = Mode.BlackHole;
        Listen();
    }

    public void Restore()
    {
        _mode = Mode.Pass;
        _delayMilliseconds = 0;
        Listen();
        DropConnections();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        StopListening();
        DropConnections();
        _stop.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Listen()
    {
        lock (_clients)
        {
            if (_listener is not null)
            {
                return;
            }

            var listener = new TcpListener(IPAddress.Loopback, _port);
            listener.Start();
            _listener = listener;
            _ = Task.Run(() => AcceptAsync(listener));
        }
    }

    private void StopListening()
    {
        lock (_clients)
        {
            _listener?.Stop();
            _listener = null;
        }
    }

    private void DropConnections()
    {
        foreach (var client in _clients.Keys)
        {
            client.Dispose();
        }

        _clients.Clear();
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception)
            {
                return;
            }

            _clients[client] = 0;
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        TcpClient? upstream = null;
        try
        {
            if (_mode == Mode.BlackHole)
            {
                await Pump(client, null);
                return;
            }

            upstream = new TcpClient();
            await upstream.ConnectAsync(_targetHost, _targetPort, _stop.Token);
            _clients[upstream] = 0;
            await Task.WhenAny(Pump(client, upstream), Pump(upstream, client));
        }
        catch (Exception)
        {
            // a dropped or refused connection ends the pair
        }
        finally
        {
            client.Dispose();
            upstream?.Dispose();
        }
    }

    private async Task Pump(TcpClient from, TcpClient? to)
    {
        var buffer = new byte[16 * 1024];
        var source = from.GetStream();
        while (true)
        {
            var read = await source.ReadAsync(buffer, _stop.Token);
            if (read == 0)
            {
                return;
            }

            if (_mode == Mode.BlackHole || to is null)
            {
                continue;
            }

            if (_delayMilliseconds > 0)
            {
                await Task.Delay(_delayMilliseconds, _stop.Token);
            }

            await to.GetStream().WriteAsync(buffer.AsMemory(0, read), _stop.Token);
        }
    }
}
