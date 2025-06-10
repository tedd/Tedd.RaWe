using Tedd.ZeroAllocationLogger;

namespace Tedd.RaWe.ConsoleUI;

public class Program
{
    public static async Task<int> Main(string[] args)
    {
        Log.Open("Log.txt");
        var server = new Tedd.RaWe.Server.Services.SimpleHttpServer();
        await server.StartAsync(port: 1081, cancellationToken: CancellationToken.None);
        Log.WriteLine("Server started successfully."u8);
        return 0;
    }
}
