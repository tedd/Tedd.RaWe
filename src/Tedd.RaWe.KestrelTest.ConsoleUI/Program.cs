using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 1048576;
    options.Listen(IPAddress.Loopback, args.Length == 0 ? 1082 : int.Parse(args[0]), l => l.Protocols = HttpProtocols.Http1);
});
var app = builder.Build();
app.Run(async context =>
{
    var request = context.Request;
    var response = context.Response;
    if (request.Method == "POST" && request.Path.Value == "/echo")
    {
        if (request.ContentLength is long length)
        {
            response.ContentLength = length;
            await request.Body.CopyToAsync(response.Body);
        }
        else
        {
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer);
            response.ContentLength = buffer.Length;
            await response.Body.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
        }
        return;
    }
    string? text = request.Method is "GET" or "HEAD" ? request.Path.Value switch
    {
        "/" or "/ping" => "PONG",
        "/health" => "OK",
        _ => null
    } : null;
    response.ContentLength = text?.Length ?? 0;
    if (text == null) response.StatusCode = 404;
    else if (request.Method != "HEAD") await response.WriteAsync(text);
});
await app.StartAsync();
Console.WriteLine(app.Urls.Single());
await app.WaitForShutdownAsync();
