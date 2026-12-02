using System.Net.Sockets;
using OSDP.Net.Connections;

namespace DoorSim.Hardware;

/// <summary>
/// OSDP-over-IP "reverse" transport: the PD dials out to a panel that listens on a TCP port.
/// </summary>
/// <remarks>
/// OSDP.Net's own <see cref="TcpConnectionListener" /> covers the usual direction (the panel
/// connects to the PD). Some panels and gateways instead expect the reader to initiate the socket,
/// so this listener opens an outbound connection, hands it to the <see cref="OSDP.Net.Device" />
/// exactly like an accepted one, and redials whenever the link drops until stopped. The PD still
/// answers polls — only who opens the socket differs.
/// </remarks>
internal sealed class TcpDialOsdpConnectionListener : OsdpConnectionListener
{
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly string _host;
    private readonly int _port;
    private CancellationTokenSource? _cts;

    public TcpDialOsdpConnectionListener(string host, int port, int baudRate, ILoggerFactory? loggerFactory = null)
        : base(baudRate, loggerFactory)
    {
        _host = host;
        _port = port;
    }

    /// <inheritdoc />
    public override Task Start(Func<IOsdpConnection, Task> newConnectionHandler)
    {
        if (IsRunning)
            return Task.CompletedTask;

        IsRunning = true;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Logger?.LogInformation("OSDP over IP: dialing panel at {Host}:{Port}", _host, _port);
        _ = Task.Run(() => DialLoopAsync(newConnectionHandler, token), CancellationToken.None);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async Task Stop()
    {
        _cts?.Cancel();
        await base.Stop().ConfigureAwait(false);
        _cts?.Dispose();
        _cts = null;
    }

    private async Task DialLoopAsync(Func<IOsdpConnection, Task> handler, CancellationToken token)
    {
        var loggedFailure = false;

        while (!token.IsCancellationRequested)
        {
            try
            {
                var client = new TcpClient { NoDelay = true };

                try
                {
                    await client.ConnectAsync(_host, _port, token).ConfigureAwait(false);
                }
                catch
                {
                    client.Dispose();

                    throw;
                }

                loggedFailure = false;
                Logger?.LogInformation("OSDP over IP: connected to panel at {Host}:{Port}", _host, _port);

                var connection = new DialedTcpOsdpConnection(client, BaudRate, LoggerFactory);
                var task = handler(connection);
                RegisterConnection(connection, task);
                await task.ConfigureAwait(false);

                if (!token.IsCancellationRequested)
                    Logger?.LogInformation("OSDP over IP: link to {Host}:{Port} closed, redialing", _host, _port);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Log the first failure of a streak at Warning and the rest at Debug, so an
                // unreachable panel doesn't write a line every retry.
                if (!loggedFailure)
                {
                    Logger?.LogWarning("OSDP over IP: cannot reach {Host}:{Port} ({Message}); retrying every {Seconds}s",
                        _host, _port, ex.Message, RetryDelay.TotalSeconds);
                    loggedFailure = true;
                }
                else
                    Logger?.LogDebug(ex, "OSDP over IP: dial to {Host}:{Port} failed", _host, _port);
            }

            try
            {
                await Task.Delay(RetryDelay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>An outbound, already-connected TCP socket presented to OSDP.Net as a connection.</summary>
    private sealed class DialedTcpOsdpConnection : OsdpConnection
    {
        private readonly ILogger? _logger;
        private NetworkStream? _stream;
        private TcpClient? _tcpClient;

        public DialedTcpOsdpConnection(TcpClient tcpClient, int baudRate, ILoggerFactory? loggerFactory)
            : base(baudRate)
        {
            IsOpen = true;
            _tcpClient = tcpClient;
            _stream = tcpClient.GetStream();
            _logger = loggerFactory?.CreateLogger<DialedTcpOsdpConnection>();
        }

        public override async Task<int> ReadAsync(byte[] buffer, CancellationToken token)
        {
            var stream = _stream;

            if (stream is null)
                return 0;

            try
            {
                var bytes = await stream.ReadAsync(buffer, token).ConfigureAwait(false);

                if (bytes == 0)
                    IsOpen = false;

                return bytes;
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException && IsOpen)
                {
                    _logger?.LogInformation("Error reading TCP stream: {Message}", ex.Message);
                    IsOpen = false;
                }

                return 0;
            }
        }

        public override async Task WriteAsync(byte[] buffer)
        {
            var stream = _stream;

            if (stream is null)
                return;

            try
            {
                await stream.WriteAsync(buffer).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (IsOpen)
                {
                    _logger?.LogWarning("Error writing TCP stream: {Message}", ex.Message);
                    IsOpen = false;
                }
            }
        }

        public override Task Open() => throw new NotSupportedException("Connection is already established");

        public override Task Close()
        {
            IsOpen = false;
            _stream?.Dispose();
            _tcpClient?.Dispose();
            _stream = null;
            _tcpClient = null;

            return Task.CompletedTask;
        }
    }
}
