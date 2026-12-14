using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Tedd.RaWe.Server.Tests;

public class HostingTests
{
    private static WebApplication Create(Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseRaWe().UseUrls("http://127.0.0.1:0");
        configure?.Invoke(builder.Services);
        return builder.Build();
    }

    private static HttpClient Client(WebApplication app) =>
        new() { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };

    public record Message(string Text);

    [Fact]
    public async Task StopCancelsAnActiveRequestAndReleasesAllListeners()
    {
        await using var app = Create();
        app.Urls.Add("http://127.0.0.1:0");
        app.Urls.Add("http://localhost:0");
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.MapGet("/wait", async context =>
        {
            using var registration = context.RequestAborted.Register(() => stopped.TrySetResult());
            await context.Response.WriteAsync("started");
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        app.MapGet("/", () => "running");
        await app.StartAsync();
        var urls = app.Urls.Select(address => new Uri(address)).ToArray();
        Assert.Equal(2, urls.Length);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        Assert.Equal("running", await client.GetStringAsync(urls[0]));
        using var active = await client.GetAsync(new Uri(urls[1], "/wait"), HttpCompletionOption.ResponseHeadersRead);
        await app.StopAsync().WaitAsync(client.Timeout);
        Assert.True(stopped.Task.IsCompletedSuccessfully);
        foreach (var url in urls)
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url));
    }

    [Fact]
    public async Task RefusesHttpsInsteadOfBindingPlainHttp()
    {
        await using var app = Create();
        app.Urls.Add("https://127.0.0.1:0");
        await Assert.ThrowsAsync<NotSupportedException>(() => app.StartAsync());
    }

    [Fact]
    public async Task ExplicitCompletionFlushesBufferedWriterAndFreezesHeaders()
    {
        await using var app = Create();
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.MapGet("/", async context =>
        {
            var response = context.Response;
            response.ContentLength = 3;
            "abc"u8.CopyTo(response.BodyWriter.GetSpan(3));
            response.BodyWriter.Advance(3);
            await response.CompleteAsync();
            completed.SetResult(response.HasStarted && response.Headers.IsReadOnly);
        });
        await app.StartAsync();
        using var client = Client(app);
        Assert.Equal("abc", await client.GetStringAsync("/"));
        Assert.True(await completed.Task.WaitAsync(client.Timeout));
    }

    [Fact]
    public async Task CookieAuthenticationAndSessionSurviveRedirect()
    {
        await using var app = Create(services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddDistributedMemoryCache();
            services.AddSession();
            services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
            services.AddAuthorization();
        });
        app.UseSession();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPost("/login", async context =>
        {
            context.Session.SetString("value", "abc");
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "Ada")], "test");
            await context.SignInAsync(new ClaimsPrincipal(identity));
            context.Response.Redirect("/private");
        });
        app.MapGet("/private", (HttpContext context) =>
            context.User.Identity!.Name + ":" + context.Session.GetString("value")).RequireAuthorization();
        await app.StartAsync();
        using var client = Client(app);
        using var anonymous = await client.GetAsync("/private");
        Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);
        using var response = await client.PostAsync("/login", null);
        response.EnsureSuccessStatusCode();
        Assert.Equal("Ada:abc", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MultipartFileRoundTripsThroughResponseCompression()
    {
        await using var app = Create(services => services.AddResponseCompression());
        app.UseResponseCompression();
        app.MapPost("/upload", async context =>
        {
            var form = await context.Request.ReadFormAsync();
            context.Response.ContentType = "text/plain";
            await form.Files["file"]!.CopyToAsync(context.Response.Body);
        });
        await app.StartAsync();
        using var client = Client(app);
        client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip");
        using var content = new MultipartFormDataContent();
        string text = new string('x', 4096);
        content.Add(new StringContent(text), "file", "file.txt");
        using var response = await client.PostAsync("/upload", content);
        response.EnsureSuccessStatusCode();
        Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
        using var gzip = new System.IO.Compression.GZipStream(await response.Content.ReadAsStreamAsync(),
            System.IO.Compression.CompressionMode.Decompress);
        Assert.Equal(text, await new StreamReader(gzip).ReadToEndAsync());
    }

    [Fact]
    public async Task WebSocketMiddlewareExchangesFrames()
    {
        await using var app = Create();
        app.UseWebSockets();
        app.MapGet("/", async context =>
        {
            using var ws = await context.WebSockets.AcceptWebSocketAsync();
            var buffer = new byte[16];
            var frame = await ws.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
            await ws.SendAsync(buffer.AsMemory(0, frame.Count), frame.MessageType, true, context.RequestAborted);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, context.RequestAborted);
        });
        await app.StartAsync();
        using var client = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(new UriBuilder(app.Urls.Single()) { Scheme = "ws" }.Uri, timeout.Token);
        await client.SendAsync("hello"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
        byte[] data = new byte[16];
        var received = await client.ReceiveAsync(data.AsMemory(), timeout.Token);
        Assert.Equal("hello"u8.ToArray(), data[..received.Count]);
        await client.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
    }

    [Fact]
    public async Task UpgradePreservesBytesAfterRequestHeaders()
    {
        await using var app = Create();
        app.MapGet("/", async context =>
        {
            context.Response.Headers.Upgrade = "echo";
            using var stream = await context.Features.GetRequiredFeature<IHttpUpgradeFeature>().UpgradeAsync();
            var data = new byte[3];
            await stream.ReadExactlyAsync(data);
            await stream.WriteAsync(data);
        });
        await app.StartAsync();
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, new Uri(app.Urls.Single()).Port);
        using var stream = client.GetStream();
        await stream.WriteAsync("GET / HTTP/1.1\r\nHost: x\r\nConnection: Upgrade\r\nUpgrade: echo\r\n\r\nabc"u8.ToArray());
        string reply = await new StreamReader(stream).ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("HTTP/1.1 101 Switching Protocols", reply);
        Assert.EndsWith("\r\n\r\nabc", reply);
    }

    [Fact]
    public async Task DisconnectCancelsPendingApplicationWork()
    {
        await using var app = Create();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.MapGet("/", async context =>
        {
            using var registration = context.RequestAborted.Register(() => cancelled.TrySetResult());
            await context.Response.WriteAsync("waiting");
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        await app.StartAsync();
        using var client = Client(app);
        using var response = await client.GetAsync("/", HttpCompletionOption.ResponseHeadersRead);
        client.Dispose();
        response.Dispose();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task RoutesJsonAndRunsMiddlewareCallbacks()
    {
        await using var app = Create();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers["X-Value"] += "b";
                return Task.CompletedTask;
            });
            context.Response.OnCompleted(() => { done.SetResult(); return Task.CompletedTask; });
            await next(context);
        });
        app.MapPost("/echo/{name}", (string name, string suffix, Message message, HttpContext context) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers["X-Value"] = "a";
                return Task.CompletedTask;
            });
            context.Response.Cookies.Append("one", "1");
            context.Response.Cookies.Append("two", "2");
            return Results.Created("/echo", new Message(name + message.Text + suffix + context.Connection.RemoteIpAddress));
        });
        await app.StartAsync();
        using var client = Client(app);
        using var response = await client.PostAsJsonAsync("/echo/A%20B?suffix=%2B", new Message("!"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("ab", Assert.Single(response.Headers.GetValues("X-Value")));
        Assert.Equal(2, response.Headers.GetValues("Set-Cookie").Count());
        Assert.Equal("A B!+127.0.0.1", (await response.Content.ReadFromJsonAsync<Message>())!.Text);
        await done.Task.WaitAsync(client.Timeout);
    }

    [Fact]
    public async Task StreamsBeforeCompletionAndReusesConnection()
    {
        await using var app = Create();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.MapGet("/", async context =>
        {
            context.Response.Headers["X-Id"] = context.Connection.Id;
            await context.Response.WriteAsync("a");
            await release.Task.WaitAsync(context.RequestAborted);
            await context.Response.BodyWriter.WriteAsync("b"u8.ToArray());
        });
        app.MapGet("/next", (HttpContext context) => context.Connection.Id);
        await app.StartAsync();
        using var client = Client(app);
        using var response = await client.GetAsync("/", HttpCompletionOption.ResponseHeadersRead);
        var stream = await response.Content.ReadAsStreamAsync();
        byte[] data = new byte[1];
        await stream.ReadExactlyAsync(data).AsTask().WaitAsync(client.Timeout);
        Assert.Equal((byte)'a', data[0]);
        release.SetResult();
        Assert.Equal("b", await new StreamReader(stream).ReadToEndAsync().WaitAsync(client.Timeout));
        Assert.Equal(response.Headers.GetValues("X-Id").Single(), await client.GetStringAsync("/next"));
    }

    [Fact]
    public async Task SuppressesHeadAndNoContentAndIsolatesFailures()
    {
        await using var app = Create();
        app.MapMethods("/", ["HEAD"], () => Results.Text("test"));
        app.MapGet("/empty", () => Results.NoContent());
        app.MapGet("/error", (HttpContext context) =>
        {
            context.Response.Headers["X-Fail"] = "a\r\nInjected: bad";
            return context.Response.WriteAsync("invalid");
        });
        await app.StartAsync();
        using var client = Client(app);
        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/"));
        Assert.Equal(4, head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/empty")).StatusCode);
        using var error = await client.GetAsync("/error");
        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        Assert.False(error.Headers.Contains("Injected"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/missing")).StatusCode);
    }
}
