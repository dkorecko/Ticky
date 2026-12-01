using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace Ticky.E2E;

/// <summary>Forwards a local port to another one, delaying everything on the way there and on the way back.</summary>
public sealed class SlowConnection : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopped = new();
    private readonly int _target;
    private readonly TimeSpan _delay;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <param name="target">The local port to forward to.</param>
    /// <param name="delay">How long everything takes, each way.</param>
    public SlowConnection(int target, TimeSpan delay)
    {
        _target = target;
        _delay = delay;
        _listener.Start();
        _ = AcceptAsync();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
                _ = ForwardAsync(await _listener.AcceptTcpClientAsync(_stopped.Token));
        }
        catch (OperationCanceledException) { }
    }

    private async Task ForwardAsync(TcpClient client)
    {
        using (client)
        using (var server = new TcpClient())
        {
            try
            {
                await server.ConnectAsync(IPAddress.Loopback, _target, _stopped.Token);
                client.NoDelay = server.NoDelay = true;
                await Task.WhenAny(CopyAsync(client, server), CopyAsync(server, client));
            }
            catch (Exception ex) when (IsClosed(ex)) { }
        }
    }

    private async Task CopyAsync(TcpClient from, TcpClient to)
    {
        var inTransit = Channel.CreateUnbounded<(long SentAt, byte[] Data)>();
        var delivering = DeliverAsync(inTransit.Reader, to);
        var buffer = new byte[64 * 1024];

        try
        {
            var stream = from.GetStream();
            int read;

            while ((read = await stream.ReadAsync(buffer, _stopped.Token)) > 0)
                inTransit.Writer.TryWrite((Stopwatch.GetTimestamp(), buffer[..read]));
        }
        catch (Exception ex) when (IsClosed(ex)) { }

        inTransit.Writer.Complete();
        await delivering;
    }

    private async Task DeliverAsync(ChannelReader<(long SentAt, byte[] Data)> inTransit, TcpClient to)
    {
        try
        {
            var stream = to.GetStream();

            await foreach (var (sentAt, data) in inTransit.ReadAllAsync(_stopped.Token))
            {
                var remaining = _delay - Stopwatch.GetElapsedTime(sentAt);

                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, _stopped.Token);

                await stream.WriteAsync(data, _stopped.Token);
            }
        }
        catch (Exception ex) when (IsClosed(ex)) { }
    }

    private static bool IsClosed(Exception ex) =>
        ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException;

    public void Dispose()
    {
        _stopped.Cancel();
        _listener.Stop();
    }
}
