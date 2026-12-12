using System.Net;
using System.Net.Sockets;
using System.Text;
using Tedd.RaWe.Server.Services;

namespace Tedd.RaWe.Server.Tests;

public class ConnectionTests
{
    [Fact]
    public async Task CustomRouteReceivesRawTargetHeadersAndBody()
    {
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0),
            (method, target, headers, body) =>
                method.SequenceEqual("PUT"u8) && target.SequenceEqual("/item?x=2"u8) &&
                headers.StartsWith("Host:"u8) && headers.EndsWith("X-Key: value\r\n"u8)
                    ? new HttpReply(200, body) : new HttpReply(400, default));
        string response = await Send(server, "PUT /item?x=2 HTTP/1.1\r\nHost:x\r\nConnection: close\r\n" +
            "Content-Length: 3\r\nX-Key: value\r\n\r\nabc");
        Assert.StartsWith("HTTP/1.1 200", response);
        Assert.EndsWith("\r\n\r\nabc", response);
    }

    [Fact]
    public async Task ConcurrentPipelinesNeverShareBodies()
    {
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0), RawHttpServer.Route, 4);
        await Task.WhenAll(Enumerable.Range(0, 16).Select(async index =>
        {
            string body = new((char)('A' + index), 120);
            string request = "POST /echo HTTP/1.1\r\nHost:x\r\nContent-Length: 120\r\n\r\n" + body;
            string response = await Send(server, string.Concat(Enumerable.Repeat(request, 200)) +
                "GET /missing HTTP/1.1\r\nHost:x\r\nConnection: close\r\n\r\n");
            var parts = response.Split("HTTP/1.1 ");
            Assert.Equal(202, parts.Length);
            Assert.StartsWith("404 ", parts[^1]);
            foreach (var part in parts[1..^1]) Assert.EndsWith("\r\n\r\n" + body, part);
        }));
    }

    [Fact]
    public async Task HandlerFailureClosesOnlyFailedConnection()
    {
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0),
            (_, target, _, _) => target.SequenceEqual("/fail"u8)
                ? throw new InvalidOperationException() : new HttpReply(200, "ok"u8), 1);
        const string end = " HTTP/1.1\r\nHost:x\r\nConnection: close\r\n\r\n";
        Assert.StartsWith("HTTP/1.1 500", await Send(server, "GET /fail" + end));
        Assert.EndsWith("\r\n\r\nok", await Send(server, "GET /ok" + end));
    }

    [Fact]
    public async Task TruncatedBodyCannotDispatch()
    {
        int calls = 0;
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0), (_, _, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return new HttpReply(200, default);
        });
        Assert.Empty(await Send(server, "POST / HTTP/1.1\r\nHost:a\r\nContent-Length: 3\r\n\r\nab"));
        Assert.Equal(0, calls);
    }

    private static async Task<string> Send(RawHttpServer server, string request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = new TcpClient();
        await client.ConnectAsync(server.Endpoint, deadline.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), deadline.Token);
        client.Client.Shutdown(SocketShutdown.Send);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(deadline.Token);
    }
}
