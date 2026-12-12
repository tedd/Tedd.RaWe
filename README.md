# Tedd.RaWe

RaWe is a .NET 11 HTTP/1.1 server built on TCP sockets. It passes a synchronous handler four borrowed byte spans for the method, raw request target, header fields and decoded body. The handler returns an HTTP status and a response body. The server copies the reply before reusing the receive buffer.

## Run

```powershell
dotnet build src/Tedd.RaWe.sln -c Release
dotnet test src/Tedd.RaWe.sln -c Release --no-build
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

The listener accepts origin-form HTTP/1.1 requests with one Host field, Content-Length or chunked framing, 100-continue, keep-alive and ordered pipelines. Conflicting lengths or transfer encodings close the connection. Header sections are limited to 16 KiB, decoded bodies to 1 MiB and chunk framing to 16 KiB. Each request has a 30-second socket I/O deadline. The default connection limit is 1,024. A connection retains its expanded buffers until it closes.

Use on a trusted test network. The parser handles a subset of HTTP, with limited authority and chunk-extension validation. Nonempty chunk trailers are rejected. The server buffers bodies and supports synchronous handlers only. TLS, upgrades, streaming and general response headers are outside this implementation. The previous SAEA prototype and unsafe pool utilities remain excluded from compilation.

## Compare against Kestrel

After the Release build, run from the repository root.

```powershell
$bin = 'bin/Release/net11.0'
dotnet "src/Tedd.RaWe.Benchmarks/$bin/Tedd.RaWe.Benchmarks.dll" `
  "src/Tedd.RaWe.ConsoleUI/$bin/Tedd.RaWe.ConsoleUI.dll" `
  "src/Tedd.RaWe.KestrelTest.ConsoleUI/$bin/Tedd.RaWe.KestrelTest.ConsoleUI.dll"
```

The driver holds an exclusive file handle on `%TEMP%\Tedd.DotNetLab\measurement.lock` for each pair. Each pair starts fresh servers in alternating order on ephemeral loopback ports. At each depth, 32 concurrent connections run for one second of warmup and three seconds of measurement. Requests cycle through ping with a query, a 256-byte POST echo, health and a missing route. Every response must match the expected status, Content-Length and payload.

[Six pairs on Windows x64](src/Tedd.RaWe.Benchmarks/loopback-win-x64.csv) with .NET 11.0.1 and a Ryzen 9 5950X yielded these medians, rounded to whole requests per second.

| Pipeline depth | RaWe req/s | Kestrel req/s | Ratio of medians |
| ---: | ---: | ---: | ---: |
| 1 | 97,758 | 78,904 | 1.24× |
| 16 | 1,380,273 | 827,137 | 1.67× |

RaWe led in each pair. Variation was substantial. Kestrel ranged from 21,728 to 81,786 requests/s at depth 1. Client and server shared a machine. These short runs measure the complete local exchange including client validation. Kestrel provides broader protocol handling, and the two hosts use different routing and body implementations. Results apply to this workload only.
