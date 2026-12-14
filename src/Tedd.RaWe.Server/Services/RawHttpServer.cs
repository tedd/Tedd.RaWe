using System.Net;
using System.Net.Sockets;

namespace Tedd.RaWe.Server.Services;

public readonly ref struct HttpReply(int status, ReadOnlySpan<byte> body)
{
    public int Status { get; } = status;
    public ReadOnlySpan<byte> Body { get; } = body;
}

public delegate HttpReply RequestHandler(ReadOnlySpan<byte> method, ReadOnlySpan<byte> target,
    ReadOnlySpan<byte> headers, ReadOnlySpan<byte> body);

public sealed class RawHttpServer : IAsyncDisposable
{
    private readonly Socket listener;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim slots;
    private readonly RequestHandler? handler;
    private readonly AsyncRequestHandler? application;
    private readonly Task accepting;
    private readonly int capacity;
    public IPEndPoint Endpoint { get; }

    public RawHttpServer(IPEndPoint endpoint, RequestHandler handler, int maxConnections = 1024)
        : this(endpoint, handler ?? throw new ArgumentNullException(nameof(handler)), null, maxConnections) { }

    internal RawHttpServer(IPEndPoint endpoint, AsyncRequestHandler application, int maxConnections = 1024)
        : this(endpoint, null, application, maxConnections) { }

    private RawHttpServer(IPEndPoint endpoint, RequestHandler? handler, AsyncRequestHandler? application, int maxConnections)
    {
        this.handler = handler;
        this.application = application;
        capacity = maxConnections;
        slots = new(maxConnections, maxConnections);
        listener = new(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            listener.Bind(endpoint);
            listener.Listen(4096);
            Endpoint = (IPEndPoint)listener.LocalEndPoint!;
            accepting = AcceptAsync(stop.Token);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    public static HttpReply Route(ReadOnlySpan<byte> method, ReadOnlySpan<byte> target,
        ReadOnlySpan<byte> headers, ReadOnlySpan<byte> body)
    {
        int query = target.IndexOf((byte)'?');
        var path = query < 0 ? target : target[..query];
        if (method.SequenceEqual("GET"u8) || method.SequenceEqual("HEAD"u8))
        {
            if (path.SequenceEqual("/"u8) || path.SequenceEqual("/ping"u8)) return new(200, "PONG"u8);
            if (path.SequenceEqual("/health"u8)) return new(200, "OK"u8);
        }
        if (method.SequenceEqual("POST"u8) && path.SequenceEqual("/echo"u8)) return new(200, body);
        return new(404, default);
    }

    private async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                await slots.WaitAsync(token).ConfigureAwait(false);
                Socket client;
                try { client = await listener.AcceptAsync(token).ConfigureAwait(false); }
                catch (SocketException) when (!token.IsCancellationRequested)
                {
                    slots.Release();
                    await Task.Delay(10, token).ConfigureAwait(false);
                    continue;
                }
                catch { slots.Release(); throw; }
                _ = ServeAsync(client, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task ServeAsync(Socket client, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            client.NoDelay = true;
            using var connection = new HttpConnection(client, handler, timeout, application);
            await connection.RunAsync().ConfigureAwait(false);
            client.Shutdown(SocketShutdown.Send);
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            client.Dispose();
            slots.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        await accepting.ConfigureAwait(false);
        listener.Dispose();
        for (int i = 0; i < capacity; i++)
            await slots.WaitAsync().ConfigureAwait(false);
        slots.Dispose();
        stop.Dispose();
    }
}
