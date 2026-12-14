# HTTP/1.1 API throughput at depth one

The [six paired runs](api-depth-one-win-x64.csv) validated 9,531,666 measured responses on Windows x64 with .NET 11.0.1 and the servers from `dbdec1b`. Run the [loopback benchmark](../../README.md) with `--api`. Each pair alternates the starting server. Each host starts in a fresh process and receives two seconds of warmup followed by five seconds of measurement.

With 32 connections and one outstanding request per connection, the ratio of median request rates was 1.17×. Matching ten times Kestrel's median would require 1,474,060 requests/s. At that rate the 32 clients would have an average budget of 21.7 µs per exchange, including client validation and issuing the next request. Requests on a single connection cannot be batched across exchanges because each client waits for its reply.

## Socket and allocation profiles

Separate DotNetLab 1.3.0 EventPipe captures of the RaWe host attributed 28.03% of self samples to WSASend, 2.73% to WSARecv and 2.21% to WriteResponse. The worker semaphore wait accounted for 57.70%. These sample shares include waits and cannot establish the fraction of elapsed time recoverable by optimizing a method.

The ReadAsync and FindAsync state machine boxes triggered 87.97% and 11.92% of sampled allocation bytes respectively. Sampling attributes an interval of allocations to the object that triggered the sample. It cannot determine exact bytes per type.

## State machine pooling experiment

The candidate used the runtime's pooling ValueTask builders on ReadAsync and FindAsync. Each returned ValueTask has one consumer. DotNetLab reported the following Tier 1 x64 MoveNext metrics with dynamic PGO.

| Method | Code bytes, default → pooled | Stack bytes | Range-check helpers | SIMD instructions |
| --- | ---: | ---: | ---: | ---: |
| FindAsync | 1,556 → 2,642 | 136 → 144 | 0 → 0 | 8 → 9 |
| ReadAsync | 2,567 → 3,477 | 136 → 120 | 0 → 0 | 7 → 7 |

The paired screen used one process for both server variants and clients, 12 randomized blocks, two warmup batches, 65,536 validated requests per batch and seed 14122026. Each batch included connection setup and shutdown. Process allocation fell by about 260 bytes/request. The paired geometric mean ratio for elapsed time per request was 1.012 (pooled/default). The shared process makes these estimates descriptive. Pooling showed no clear throughput benefit, so both methods use the default builders.
