using System.Runtime;

using Tedd.ZeroAllocationLogger;
 

public class Program
{
    public static async Task<int> Main(string[] args)
    {
        // DOTNET_GCRetainVM=1

        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        //ThreadPool.SetMinThreads(Environment.ProcessorCount * 2, Environment.ProcessorCount * 2);
        //ThreadPool.SetMaxThreads(Environment.ProcessorCount * 10, Environment.ProcessorCount * 10);
        Console.WriteLine(GCSettings.IsServerGC ? "Server GC enabled" : "Server GC NOT enabled");
        using var cancellationTokenSource = new CancellationTokenSource();

        // Hook up to CTRL+C to gracefully shut down the server
        Console.CancelKeyPress += (sender, e) =>
        {
            e.Cancel = true; // Prevent the process from terminating immediately
            cancellationTokenSource.Cancel();
            Console.WriteLine("Cancellation requested. Shutting down server...");
            Log.WriteLine("Cancellation requested. Shutting down server..."u8);
        };

        Log.Open("Log.txt");
        var server = new Tedd.RaWe.Server.Services.SaeaWebServer(1081);
        //var server = new Tedd.RaWe.Server.Services.SimpleHttpServer();
        Log.WriteLine("Server starting...."u8);
        server.Start();
        //await server.StartAsync(port: 1081, cancellationToken: cancellationTokenSource.Token);
        Console.ReadLine();

        Thread.Sleep(1_000);
        Log.WriteLine("Server shut down."u8);
        return 0;
    }
}
