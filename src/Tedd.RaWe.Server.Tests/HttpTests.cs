using System.Net;
using System.Net.Sockets;
using System.Text;
using Tedd.RaWe.Server.Services;

namespace Tedd.RaWe.Server.Tests;

public class HttpTests
{
    private const string Post = "POST /echo HTTP/1.1\r\nHost: local\r\n";
    private const string Last = "GET /health HTTP/1.1\r\nHost: local\r\nConnection: close\r\n\r\n";

    [Theory]
    [InlineData("", 400)]
    [InlineData("GET / HTTP/1.1\r\n", 400)]
    [InlineData("GET / HTTP/1.0\r\nHost: x\r\n", 400)]
    [InlineData("G ET / HTTP/1.1\r\nHost: x\r\n", 400)]
    [InlineData("GET /#x HTTP/1.1\r\nHost: x\r\n", 400)]
    [InlineData("GET / HTTP/1.1\r\nHost: \r\n", 400)]
    [InlineData(Post + "Host: other\r\n", 400)]
    [InlineData(Post + "X: a\nb\r\n", 400)]
    [InlineData(Post + "X: a\0b\r\n", 400)]
    [InlineData(Post + " X: a\r\n", 400)]
    [InlineData(Post + "Content-Length : 1\r\n", 400)]
    [InlineData(Post + "Content-Length: -1\r\n", 400)]
    [InlineData(Post + "Content-Length: +1\r\n", 400)]
    [InlineData(Post + "Content-Length: 1, 1\r\n", 400)]
    [InlineData(Post + "Content-Length: 1\r\nContent-Length: 1\r\n", 400)]
    [InlineData(Post + "Content-Length: 0\r\nTransfer-Encoding: chunked\r\n", 400)]
    [InlineData(Post + "Transfer-Encoding: chunked\r\nContent-Length: 0\r\n", 400)]
    [InlineData(Post + "Transfer-Encoding: gzip\r\n", 400)]
    [InlineData(Post + "Transfer-Encoding: chunked\r\nTransfer-Encoding: chunked\r\n", 400)]
    [InlineData(Post + "Content-Length: 1048576\r\n", 0)]
    [InlineData(Post + "Content-Length: 1048577\r\n", 413)]
    [InlineData(Post + "Content-Length: 999999999999999999999\r\n", 413)]
    [InlineData(Post + "Expect: unknown\r\n", 417)]
    public void ParseRejectsInvalidFraming(string input, int status) =>
        Assert.Equal(status, HttpRequestParser.Parse(Encoding.ASCII.GetBytes(input), out _));

    [Fact]
    public void MixedCaseFieldsAndConnectionList()
    {
        var bytes = "POST /echo?q HTTP/1.1\r\nhOSt:x\r\nCoNNection: keep-alive, CLOSE\r\ncontent-length:\t42 \r\n"u8;
        Assert.Equal(0, HttpRequestParser.Parse(bytes, out var head));
        Assert.True(head.Close);
        Assert.Equal(42, head.Length);
        Assert.Equal(4, head.MethodLength);
        Assert.Equal(7, head.TargetLength);
    }

    private static async Task<string> Exchange(string request, bool fragment = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0), RawHttpServer.Route);
        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(server.Endpoint, deadline.Token);
        var stream = tcp.GetStream();
        byte[] data = Encoding.Latin1.GetBytes(request);
        if (fragment)
        {
            for (int i = 0; i < data.Length; i++)
                await stream.WriteAsync(data.AsMemory(i, 1), deadline.Token);
        }
        else await stream.WriteAsync(data, deadline.Token);
        using var reader = new StreamReader(stream, Encoding.Latin1);
        return await reader.ReadToEndAsync(deadline.Token);
    }

    [Theory]
    [InlineData("GET /ping?x=y", "PONG")]
    [InlineData("GET /", "PONG")]
    [InlineData("GET /health", "OK")]
    [InlineData("HEAD /ping", "")]
    [InlineData("POST /echo", "")]
    public async Task RoutesAndCloses(string line, string expected)
    {
        string result = await Exchange(line + " HTTP/1.1\r\nHost:x\r\nConnection: close\r\n\r\n" + Last);
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", result);
        Assert.Contains("Content-Length: " + (line.StartsWith("HEAD") ? 4 : expected.Length) + "\r\n", result);
        Assert.EndsWith("\r\n\r\n" + expected, result);
        Assert.Single(result.Split("HTTP/1.1", StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData("Content-Length: 4\r\n\r\na\0ÿb")]
    [InlineData("Transfer-Encoding: chunked\r\n\r\n2;key=x\r\na\0\r\n2\r\nÿb\r\n0\r\n\r\n")]
    public async Task FragmentedBinaryBodyPreservesNextRequest(string wire)
    {
        string response = await Exchange(Post + wire + Last, true);
        Assert.Contains("\r\n\r\na\0ÿbHTTP/1.1 200 OK", response);
        Assert.EndsWith("\r\n\r\nOK", response);
    }

    [Theory]
    [InlineData("Z\r\n")]
    [InlineData("1\r\nxXX")]
    [InlineData("0\r\nX: trailer\r\n\r\n")]
    public async Task InvalidChunkClosesWithoutDispatchingNextRequest(string wire)
    {
        string response = await Exchange(Post + "Transfer-Encoding: chunked\r\n\r\n" + wire + Last);
        Assert.StartsWith("HTTP/1.1 400 ", response);
        Assert.DoesNotContain("200 OK", response);
    }

    [Fact]
    public async Task LargeBodySurvivesGrowthAndPipeline()
    {
        string body = new('x', 1048576);
        string result = await Exchange(Post + "Content-Length: 1048576\r\n\r\n" + body + Last);
        Assert.Contains("\r\n\r\n" + body + "HTTP/1.1 200 OK", result);
    }

    [Fact]
    public async Task OversizedHeaderReturns431() =>
        Assert.StartsWith("HTTP/1.1 431 ", await Exchange(Post + "X:" + new string('a', 16384)));

    [Fact]
    public async Task ContinuePrecedesEcho()
    {
        await using var server = new RawHttpServer(new(IPAddress.Loopback, 0), RawHttpServer.Route);
        using var client = new TcpClient();
        using var cts = new CancellationTokenSource(5000);
        await client.ConnectAsync(server.Endpoint, cts.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(Post + "Expect: 100-continue\r\nContent-Length: 1\r\n\r\n"), cts.Token);
        byte[] response = new byte[25];
        await stream.ReadExactlyAsync(response, cts.Token);
        Assert.Equal("HTTP/1.1 100 Continue\r\n\r\n", Encoding.ASCII.GetString(response));
        await stream.WriteAsync(Encoding.ASCII.GetBytes("a" + Last), cts.Token);
        using var reader = new StreamReader(stream);
        Assert.Contains("\r\n\r\naHTTP/1.1", await reader.ReadToEndAsync(cts.Token));
    }

    [Fact]
    public async Task ShutdownCancelsPendingReads()
    {
        var server = new RawHttpServer(new(IPAddress.Loopback, 0), RawHttpServer.Route, 1);
        using var client = new TcpClient();
        await client.ConnectAsync(server.Endpoint);
        await client.GetStream().WriteAsync("GET "u8.ToArray());
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    public void HeaderValueChecksCoverVectorTails(int length)
    {
        string prefix = Post + "X: ";
        var input = Encoding.ASCII.GetBytes(prefix + new string('x', length) + "\r\n");
        Assert.Equal(0, HttpRequestParser.Parse(input, out _));
        for (int i = prefix.Length; i < prefix.Length + length; i++)
        {
            input[i] = 0x7f;
            Assert.Equal(400, HttpRequestParser.Parse(input, out _));
            input[i] = (byte)'x';
        }
    }

    [Fact]
    public async Task ExactHeaderLimitSucceeds()
    {
        const string prefix = "GET / HTTP/1.1\r\nHost:x\r\nConnection: close\r\nX: ";
        string request = prefix + new string('a', 16384 - prefix.Length - 4) + "\r\n\r\n";
        Assert.EndsWith("\r\n\r\nPONG", await Exchange(request));
    }

    [Fact]
    public async Task ChunkLimitIsCheckedBeforeWaitingForPayload()
    {
        const string chunks = "Transfer-Encoding: chunked\r\n\r\n1\r\nx\r\n100000\r\n";
        Assert.StartsWith("HTTP/1.1 413 ", await Exchange(Post + chunks));
    }
}
