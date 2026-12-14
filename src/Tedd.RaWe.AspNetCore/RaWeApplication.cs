using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Tedd.RaWe.Server.Services;

namespace Microsoft.AspNetCore.Hosting;

internal sealed class RaWeApplication<TContext>(IHttpApplication<TContext> application, ILogger logger)
    where TContext : notnull
{
    public async ValueTask<bool> ProcessAsync(Socket socket, IncomingRequest input, CancellationToken token)
    {
        using var stream = new NetworkStream(socket);
        using var lifetime = new RequestLifetime(token);
        var request = Parse(input);
        using var body = request.Body;
        var response = new RaWeResponse(stream, request.Method == "HEAD", input.Close, lifetime.RequestAborted);
        var local = (IPEndPoint)socket.LocalEndPoint!;
        var remote = (IPEndPoint)socket.RemoteEndPoint!;
        var features = new FeatureCollection();
        features.Set<IHttpRequestFeature>(request);
        features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(
            !input.Body.IsEmpty || request.Headers.ContainsKey("Transfer-Encoding")));
        features.Set<IHttpConnectionFeature>(new HttpConnectionFeature
        {
            LocalIpAddress = local.Address, LocalPort = local.Port,
            RemoteIpAddress = remote.Address, RemotePort = remote.Port,
            ConnectionId = $"{local}-{remote}"
        });
        features.Set<IHttpRequestLifetimeFeature>(lifetime);
        features.Set<IHttpResponseFeature>(response);
        features.Set<IHttpResponseBodyFeature>(response.Output);

        using var monitor = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var upgrade = new UpgradeFeature(socket, input, request, response, lifetime.RequestAborted);
        features.Set<IHttpUpgradeFeature>(upgrade);
        var disconnect = upgrade.IsUpgradableRequest ? Task.CompletedTask
            : WatchDisconnectAsync(socket, lifetime, monitor.Token);
        TContext context = default!;
        bool created = false;
        Exception? failure = null;
        try
        {
            context = application.CreateContext(features);
            created = true;
            await application.ProcessRequestAsync(context);
            await response.Output.CompleteAsync();
            return response.Close || lifetime.Aborted;
        }
        catch (Exception ex)
        {
            failure = ex;
            if (!lifetime.Aborted)
            {
                logger.LogError(ex, "RaWe request failed");
                if (!response.HasStarted)
                    await stream.WriteAsync("HTTP/1.1 500 Internal Server Error\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), token);
            }
            return true;
        }
        finally
        {
            await monitor.CancelAsync();
            await disconnect;
            await response.FinishAsync(logger);
            if (created)
            {
                try { application.DisposeContext(context, failure); }
                catch (Exception ex) { logger.LogError(ex, "Request disposal failed"); }
            }
        }
    }

    // Peek leaves the next pipelined request for the HTTP parser.
    private static async Task WatchDisconnectAsync(Socket socket, RequestLifetime lifetime, CancellationToken token)
    {
        try
        {
            if (await socket.ReceiveAsync(new byte[1], SocketFlags.Peek, token) != 0) return;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        lifetime.Abort();
    }

    private static HttpRequestFeature Parse(IncomingRequest input)
    {
        string target = Encoding.ASCII.GetString(input.Target.Span);
        int query = target.IndexOf('?');
        var request = new HttpRequestFeature
        {
            Protocol = "HTTP/1.1",
            Scheme = "http",
            Method = Encoding.ASCII.GetString(input.Method.Span),
            RawTarget = target,
            Path = PathString.FromUriComponent(query < 0 ? target : target[..query]).Value!,
            QueryString = query < 0 ? "" : target[query..],
            Body = new MemoryStream(input.Body.ToArray(), writable: false)
        };
        foreach (var line in Encoding.UTF8.GetString(input.Headers.Span).AsSpan().EnumerateLines())
        {
            if (line.IsEmpty) continue;
            int colon = line.IndexOf(':');
            request.Headers.Append(line[..colon].ToString(), line[(colon + 1)..].Trim().ToString());
        }
        return request;
    }

    private sealed record BodyDetection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;

    private sealed class RequestLifetime(CancellationToken token) : IHttpRequestLifetimeFeature, IDisposable
    {
        private readonly CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(token);
        private CancellationToken? replacement;
        public bool Aborted => source.IsCancellationRequested;
        public CancellationToken RequestAborted
        {
            get => replacement ?? source.Token;
            set => replacement = value;
        }
        public void Abort() => source.Cancel();
        public void Dispose() => source.Dispose();
    }
}
