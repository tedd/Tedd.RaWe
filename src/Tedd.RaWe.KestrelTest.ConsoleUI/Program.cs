namespace Tedd.RaWe.KestrelTest.ConsoleUI;

internal class Program
{
    private static void Main(string[] args)
    {
        // This single middleware delegate is terminal. It intercepts all incoming requests,
        // irrespective of path or HTTP method, and terminates the pipeline.
        // The response is a plain text payload of "PONG".
        var app = WebApplication.Create(args);
        app.Run(context => context.Response.WriteAsync("PONG"));
        app.Run();
    }
}
