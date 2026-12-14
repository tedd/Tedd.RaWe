using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Tedd.RaWe.Server.Tests;

public class HostingTests
{
    private static WebApplication Create()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseRaWe().UseUrls("http://127.0.0.1:0");
        return builder.Build();
    }

    private static HttpClient Client(WebApplication app) =>
        new() { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };

    public record Message(string Text);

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
