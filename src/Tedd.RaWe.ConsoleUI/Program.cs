using System.Net;
using Tedd.RaWe.Server.Services;

using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    shutdown.Cancel();
};
var address = args.Length == 0 ? new IPEndPoint(IPAddress.Loopback, 1081) : IPEndPoint.Parse(args[0]);
await using var server = new RawHttpServer(address, RawHttpServer.Route);
Console.WriteLine($"RaWe listening on {server.Endpoint}");
await Task.Delay(Timeout.Infinite, shutdown.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
