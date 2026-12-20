using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal static class HostedBenchmark
{
    public static async Task ServeAsync(bool useRaWe)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        if (useRaWe)
        {
            builder.WebHost.UseRaWe();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        }
        else
        {
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http1);
            });
        }

        await using var app = builder.Build();
        app.MapGet("/ping", () => "PONG");
        app.MapPost("/api/orders", (Order order) => new { order.Product, Total = order.Quantity * order.UnitPrice });
        await app.StartAsync();
        Console.WriteLine(app.Urls.Single());
        await app.WaitForShutdownAsync();
    }

    public static async Task<(long Count, double Rate)> MeasureAsync(int port, string workload, int workers)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, MaxConnectionsPerServer = workers })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        bool json = workload == "json";
        byte[] payload = """{"product":"widget","quantity":3,"unitPrice":7}"""u8.ToArray();
        byte[] expected = json ? """{"product":"widget","total":21}"""u8.ToArray() : "PONG"u8.ToArray();
        string mediaType = json ? "application/json" : "text/plain";

        await RunAsync(3);
        return await RunAsync(5);

        async Task<(long Count, double Rate)> RunAsync(int seconds)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 10));
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var timer = new Stopwatch();
            var tasks = Enumerable.Range(0, workers).Select(_ => WorkerAsync()).ToArray();
            timer.Start();
            start.SetResult();
            long count = (await Task.WhenAll(tasks)).Sum();
            return (count, count / timer.Elapsed.TotalSeconds);

            async Task<long> WorkerAsync()
            {
                await start.Task;
                long count = 0;
                while (timer.Elapsed.TotalSeconds < seconds)
                {
                    using var request = new HttpRequestMessage(json ? HttpMethod.Post : HttpMethod.Get,
                        json ? "/api/orders" : "/ping");
                    if (json)
                    {
                        request.Content = new ByteArrayContent(payload);
                        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    }

                    using var response = await client.SendAsync(request, deadline.Token);
                    byte[] body = await response.Content.ReadAsByteArrayAsync(deadline.Token);
                    if (response.StatusCode != HttpStatusCode.OK || response.Version != HttpVersion.Version11 ||
                        response.Content.Headers.ContentType?.MediaType != mediaType || !body.AsSpan().SequenceEqual(expected))
                        throw new InvalidDataException($"Unexpected {workload} response: HTTP/{response.Version} {(int)response.StatusCode}, {response.Content.Headers.ContentType}.");
                    count++;
                }
                return count;
            }
        }
    }

    private sealed record Order(string Product, int Quantity, int UnitPrice);
}
