# Tedd.RaWe

RaWe is a .NET 11 HTTP/1.1 server built on TCP sockets. It hosts ASP.NET Core applications through `IServer` and provides a separate synchronous API for handlers that work directly with byte spans.

## Run the ASP.NET Core sample

```powershell
dotnet build src/Tedd.RaWe.sln -c Release
dotnet test src/Tedd.RaWe.sln -c Release --no-build
dotnet run --project src/Tedd.RaWe.Web -c Release --no-build -- --urls http://127.0.0.1:5080
```

Open [the Razor Page](http://127.0.0.1:5080/) to submit a form with antiforgery validation. The sample also serves a [controller action](http://127.0.0.1:5080/api/greetings/World), a [minimal API](http://127.0.0.1:5080/health) and static CSS.

## Use RaWe in a .NET 11 web project

Reference [Tedd.RaWe.AspNetCore](src/Tedd.RaWe.AspNetCore/Tedd.RaWe.AspNetCore.csproj) and call `UseRaWe()` before building the application. Keep the application's normal service registration, middleware and endpoints.

```csharp
using Microsoft.AspNetCore.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseRaWe();
builder.Services.AddRazorPages();
var app = builder.Build();
app.UseStaticFiles();
app.MapRazorPages();
app.Run();
```

Configure HTTP origins with `--urls`, `ASPNETCORE_URLS` or `UseUrls`. The default is `http://127.0.0.1:5000`. Use an IP address or `localhost` (IPv4 loopback). Port zero selects a free port and `app.Urls` reports the bound addresses after startup. Choose an HTTP-only launch profile. RaWe rejects HTTPS bindings and path bases.

RaWe buffers each request before invoking middleware. Responses stream through `HttpResponse.Body` or `BodyWriter`. RaWe supplies chunked framing when the length is unknown. Leave `Transfer-Encoding` unset. Use `app.UseWebSockets()` for WebSocket endpoints. Host shutdown cancels active requests through `RequestAborted`.

## Run the synchronous sample

```powershell
dotnet run --project src/Tedd.RaWe.ConsoleUI -c Release --no-build
```

The default listener is `127.0.0.1:1081`. Pass an IP endpoint after `--` to change it. Ctrl+C cancels socket operations and waits for connections to finish.

| Method | Path | Result |
| --- | --- | --- |
| GET, HEAD | / or /ping | PONG |
| GET, HEAD | /health | OK |
| POST | /echo | Decoded request bytes |
| Other | Any | 404 |

HEAD omits the body. The sample handler matches literal paths before the query string. Supply a custom handler to route other methods or inspect headers.

```csharp
using System.Net;
using Tedd.RaWe.Server.Services;

await using var server = new RawHttpServer(new IPEndPoint(IPAddress.Loopback, 8080),
    (method, target, headers, body) =>
        method.SequenceEqual("PUT"u8) && target.SequenceEqual("/item"u8)
            ? new HttpReply(200, body)
            : new HttpReply(404, default));
Console.ReadLine();
```

## Protocol scope

The listener accepts origin-form HTTP/1.1 requests with one Host field, Content-Length or chunked framing, 100-continue, keep-alive and ordered pipelines. Conflicting lengths or transfer encodings close the connection. Header sections are limited to 16 KiB, decoded bodies to 1 MiB and chunk framing to 16 KiB. The default connection limit is 1,024. A connection retains its expanded buffers until it closes.

Use on a trusted test network. The parser has limited authority and chunk-extension validation and rejects nonempty chunk trailers. RaWe allows 30 seconds to receive each request. ASP.NET Core application execution and upgraded streams can run longer. Both APIs use plain HTTP/1.1. Native TLS, HTTP/2 and HTTP/3 are unavailable.

## Compare against Kestrel

### Same ASP.NET Core application

Run from the repository root with the .NET 11 SDK.

```powershell
dotnet run --project src/Tedd.RaWe.Benchmarks -c Release -- --aspnetcore
```

The driver starts the same minimal API in a fresh process for each host, alternating which host runs first across six pairs. Both use HTTP/1.1 over IPv4 loopback with logging disabled. RaWe runs via `UseRaWe()` and Kestrel listens in HTTP/1.1 mode.

- **Text** sends `GET /ping` and receives `PONG`.
- **JSON** sends `POST /api/orders` with `{"product":"widget","quantity":3,"unitPrice":7}`. ASP.NET Core binds the JSON body, the endpoint computes the order total, and ASP.NET Core serializes `{"product":"widget","total":21}`.

Each workload uses 32 concurrent client workers, persistent HTTP connections and one outstanding request per worker. A three-second warmup is followed by five seconds of measurement using the same connection pool. The client verifies HTTP version, status, media type and body for each response. Client and server share the same machine.

[Measured Windows x64 results](src/Tedd.RaWe.Benchmarks/aspnetcore-win-x64.csv)

### Synchronous handler

The remaining benchmarks compare the synchronous RaWe handler with a Kestrel host. After the Release build, run from the repository root.

```powershell
$bin = 'bin/Release/net11.0'
dotnet "src/Tedd.RaWe.Benchmarks/$bin/Tedd.RaWe.Benchmarks.dll" `
  "src/Tedd.RaWe.ConsoleUI/$bin/Tedd.RaWe.ConsoleUI.dll" `
  "src/Tedd.RaWe.KestrelTest.ConsoleUI/$bin/Tedd.RaWe.KestrelTest.ConsoleUI.dll"
```

The driver holds an exclusive file handle on `%TEMP%\Tedd.DotNetLab\measurement.lock` for each pair. Each pair starts fresh servers in alternating order on ephemeral loopback ports. Every response must match the expected status, Content-Length and payload.

#### API and upload workloads

Append `--realistic` to run all three workloads or `--api` to run only the API workload with 32 connections and one outstanding request per connection. Each workload uses two seconds of warmup and five seconds of measurement. Each client waits for its entire batch of replies before sending the next batch.

- **API** uses 32 connections, first at depth 1 and then at depth 8. Equal shares of requests target ping with a query, a 4 KiB POST echo, health and a missing route. Headers include a 256-byte session value, request ID, user agent, language and encoding preferences.
- **Upload** uses eight connections at depth 1. Clients alternate 64 KiB fixed-length and chunked POSTs. The 16 chunks carry distinct data in reverse order so a misplaced chunk or stale response fails validation. Kestrel streams fixed-length echoes and buffers chunked echoes in a MemoryStream. RaWe buffers both.

[Six paired runs](src/Tedd.RaWe.Benchmarks/realistic-win-x64.csv) on Windows x64, .NET 11.0.1 and a Ryzen 9 5950X validated 41,352,109 measured responses. The table shows median requests per second and the number of pairs in which RaWe was faster.

| Workload | Depth | RaWe | Kestrel | RaWe wins |
| --- | ---: | ---: | ---: | ---: |
| API | 1 | 179,684 | 160,793 | 5/6 |
| API | 8 | 483,370 | 502,877 | 2/6 |
| Upload | 1 | 21,570 | 16,374 | 6/6 |

These figures include client validation on the same machine. The [response writer measurements](src/Tedd.RaWe.Benchmarks/response-writer.md) isolate header construction and describe the x64 and EventPipe findings.

In a [separate six-pair API run](src/Tedd.RaWe.Benchmarks/api-depth-one-win-x64.csv) with `--api`, RaWe led in all six pairs. Median throughput was 172,067 requests/s for RaWe and 147,406 for Kestrel (1.17×). The [depth-one profile](src/Tedd.RaWe.Benchmarks/api-depth-one.md) covers socket calls, async allocations and Tier 1 x64 code.

#### Small requests

The default workload uses 32 concurrent connections, one second of warmup and three seconds of measurement per depth. Requests cycle through ping with a query, a 256-byte POST echo, health and a missing route.

[Six pairs on Windows x64](src/Tedd.RaWe.Benchmarks/loopback-win-x64.csv) with .NET 11.0.1 and a Ryzen 9 5950X yielded these medians, rounded to whole requests per second.

| Pipeline depth | RaWe req/s | Kestrel req/s | Ratio of medians |
| ---: | ---: | ---: | ---: |
| 1 | 97,758 | 78,904 | 1.24× |
| 16 | 1,380,273 | 827,137 | 1.67× |

RaWe led in each pair. Variation was substantial. Kestrel ranged from 21,728 to 81,786 requests/s at depth 1. Client and server shared a machine. These short runs measure the complete local exchange including client validation. Kestrel provides broader protocol handling, and the two hosts use different routing and body implementations. Results apply to this workload only.
