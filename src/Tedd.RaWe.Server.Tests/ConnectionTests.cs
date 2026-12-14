using System.Net;
using System.Net.Sockets;
using System.Text;
using Tedd.RaWe.Server.Services;

namespace Tedd.RaWe.Server.Tests;

public class ConnectionTests
{
    [Fact]
    public async Task IndependentKeepAliveClientsReceiveEachReplyBeforeSendingTheNextRequest()
    {
        const int clients = 32;
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0), RawHttpServer.Route, clients);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int connected = 0;
        await Task.WhenAll(Enumerable.Range(0, clients).Select(ExerciseClient));

        async Task ExerciseClient(int id)
        {
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(server.Endpoint, token);
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            if (Interlocked.Increment(ref connected) == clients) ready.SetResult();
            await ready.Task.WaitAsync(token);

            for (int cycle = 0; cycle < 4; cycle++)
            {
                string body = $"{id:D2}-{cycle}-".PadRight(4096, (char)('a' + cycle));
                await Exchange("GET /ping?i=1", "", "200 OK", "PONG");
                await Exchange("POST /echo", body, "200 OK", body);
                await Exchange("GET /health", "", "200 OK", "OK");
                await Exchange("GET /missing", "", "404 Not Found", "");
            }

            async Task Exchange(string route, string payload, string status, string expected)
            {
                string length = payload.Length == 0 ? "" : $"Content-Length: {payload.Length}\r\n";
                string request = $"{route} HTTP/1.1\r\nHost: localhost\r\nCookie: session={new string('s', 256)}\r\n{length}\r\n{payload}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(request), token);
                Assert.Equal($"HTTP/1.1 {status}", await reader.ReadLineAsync(token));
                Assert.StartsWith("Date: ", await reader.ReadLineAsync(token));
                Assert.Equal($"Content-Length: {expected.Length}", await reader.ReadLineAsync(token));
                Assert.Equal("", await reader.ReadLineAsync(token));
                if (expected.Length == 0) return;
                var reply = new char[expected.Length];
                Assert.Equal(reply.Length, await reader.ReadBlockAsync(reply.AsMemory(), token));
                Assert.Equal(expected, new string(reply));
            }
        }
    }

    [Fact]
    public async Task AsyncHandlerRetainsDecodedBodyUntilItReturns()
    {
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0), async (socket, request, token) =>
        {
            await Task.Yield();
            using var stream = new NetworkStream(socket);
            await stream.WriteAsync(request.Body, token);
            return request.Close;
        });
        string response = await Send(server, "POST / HTTP/1.1\r\nHost:x\r\nTransfer-Encoding: chunked\r\n\r\n"
            + "3\r\none\r\n0\r\n\r\nPOST / HTTP/1.1\r\nHost:x\r\nConnection: close\r\nContent-Length: 3\r\n\r\ntwo");
        Assert.Equal("onetwo", response);
    }

    [Theory]
    [InlineData(200, "OK", 0)]
    [InlineData(200, "OK", 9)]
    [InlineData(200, "OK", 10)]
    [InlineData(200, "OK", 4096)]
    [InlineData(201, "", 99)]
    [InlineData(400, "Bad Request", 0)]
    [InlineData(404, "Not Found", 0)]
    [InlineData(413, "Payload Too Large", 0)]
    [InlineData(417, "Expectation Failed", 0)]
    [InlineData(431, "Request Header Fields Too Large", 0)]
    [InlineData(500, "Internal Server Error", 0)]
    public async Task ExactResponseFraming(int status, string reason, int length)
    {
        byte[] payload = Encoding.ASCII.GetBytes(new string('z', length));
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0),
            (_, _, _, _) => new HttpReply(status, payload));
        string result = await Send(server, "GET / HTTP/1.1\r\nHost:x\r\nConnection: close\r\n\r\n");
        var fields = result.Split("\r\n");
        Assert.Equal(6, fields.Length);
        Assert.Equal($"HTTP/1.1 {status} {reason}", fields[0]);
        Assert.StartsWith("Date: ", fields[1]);
        Assert.True(DateTimeOffset.TryParseExact(fields[1][6..], "R",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _));
        Assert.Equal($"Content-Length: {length}", fields[2]);
        Assert.Equal("Connection: close", fields[3]);
        Assert.Empty(fields[4]);
        Assert.Equal(new string('z', length), fields[5]);
    }

    [Fact]
    public async Task ChunkedUploadAndFollowingHeadKeepDistinctLengths()
    {
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0), RawHttpServer.Route);
        var chunks = Enumerable.Range(0, 16).Select(i => new string((char)('a' + i), 4096)).ToArray();
        string response = await Send(server, "POST /echo HTTP/1.1\r\nHost:x\r\nTransfer-Encoding: chunked\r\n\r\n"
            + string.Concat(chunks.Select(c => $"1000\r\n{c}\r\n")) + "0\r\n\r\n"
            + "HEAD /ping HTTP/1.1\r\nHost:x\r\nConnection: close\r\n\r\n");
        Assert.Contains("Content-Length: 65536\r\n\r\n" + string.Concat(chunks) + "HTTP/1.1 200 OK\r\n", response);
        Assert.EndsWith("Content-Length: 4\r\nConnection: close\r\n\r\n", response);
    }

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
