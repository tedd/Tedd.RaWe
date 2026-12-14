using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Tedd.RaWe.Server.Tests;

public class ComponentTests
{
    public sealed class Greeting : ComponentBase
    {
        [Parameter] public string Name { get; set; } = "";

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "h1");
            builder.AddContent(1, $"Hello, {Name}!");
            builder.CloseElement();
        }
    }

    public sealed class EchoHub : Hub
    {
        public string Echo(string message) => message;
    }

    [Fact]
    public async Task RendersComponentAndInvokesSignalRHub()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseRaWe().UseUrls("http://127.0.0.1:0");
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddRazorComponents();
        builder.Services.AddSignalR();
        await using var app = builder.Build();
        app.MapGet("/", () => new RazorComponentResult<Greeting>(new { Name = "Ada" }));
        app.MapHub<EchoHub>("/echo");
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };
        Assert.Contains("<h1>Hello, Ada!</h1>", await client.GetStringAsync("/"));

        using var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(client.Timeout);
        await socket.ConnectAsync(new UriBuilder(client.BaseAddress) { Scheme = "ws", Path = "/echo" }.Uri, timeout.Token);
        async Task<string> Exchange(string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json + "\u001e");
            await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
            var reply = new byte[4096];
            int offset = 0;
            do
            {
                var frame = await socket.ReceiveAsync(reply.AsMemory(offset), timeout.Token);
                Assert.Equal(WebSocketMessageType.Text, frame.MessageType);
                offset += frame.Count;
            } while (offset < reply.Length && reply[offset - 1] != 0x1e);
            Assert.Equal(0x1e, reply[offset - 1]);
            return Encoding.UTF8.GetString(reply, 0, offset - 1);
        }

        Assert.Equal("{}", await Exchange("""{"protocol":"json","version":1}"""));
        var result = await Exchange("""{"type":1,"invocationId":"1","target":"Echo","arguments":["hello"]}""");
        Assert.Contains("\"result\":\"hello\"", result);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
    }
}
