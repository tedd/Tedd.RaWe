using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Tedd.RaWe.Server.Services;

namespace Microsoft.AspNetCore.Hosting;

public static class RaWeHostingExtensions
{
    public static IWebHostBuilder UseRaWe(this IWebHostBuilder builder) =>
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IServer>();
            services.AddSingleton<IServer, RaWeServer>();
        });
}

internal sealed class RaWeServer : IServer
{
    private readonly ServerAddressesFeature addresses = new();
    private readonly List<RawHttpServer> listeners = [];
    private readonly ILogger logger;
    private Task? stopping;
    public IFeatureCollection Features { get; } = new FeatureCollection();

    public RaWeServer(ILogger<RaWeServer> logger)
    {
        this.logger = logger;
        Features.Set<IServerAddressesFeature>(addresses);
    }

    public async Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken)
        where TContext : notnull
    {
        if (listeners.Count != 0 || stopping != null) throw new InvalidOperationException("Server already started or stopped.");
        var app = new RaWeApplication<TContext>(application, logger);
        try
        {
            foreach (var address in addresses.Addresses.DefaultIfEmpty("http://127.0.0.1:5000"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var binding = new Uri(address.Replace("://*:", "://0.0.0.0:").Replace("://+:", "://0.0.0.0:"));
                if (binding.Scheme != "http" || binding.PathAndQuery != "/" || binding.Fragment != "" || binding.UserInfo != "")
                    throw new NotSupportedException($"RaWe requires an HTTP origin without a path base. Received {address}.");
                IPAddress ip = binding.Host.ToLowerInvariant() switch
                {
                    "localhost" => IPAddress.Loopback,
                    _ => IPAddress.Parse(binding.Host.Trim('[', ']'))
                };
                listeners.Add(new RawHttpServer(new IPEndPoint(ip, binding.Port), app.ProcessAsync));
            }
            addresses.Addresses.Clear();
            foreach (var listener in listeners) addresses.Addresses.Add($"http://{listener.Endpoint}");
        }
        catch
        {
            await StopAsync(CancellationToken.None);
            throw;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (listeners)
            return (stopping ??= Task.WhenAll(listeners.Select(l => l.DisposeAsync().AsTask())))
                .WaitAsync(cancellationToken);
    }

    public void Dispose() => StopAsync(CancellationToken.None).GetAwaiter().GetResult();
}
