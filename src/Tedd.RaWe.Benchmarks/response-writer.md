# HTTP/1.1 response writer measurements

RaWe reserves a single 160-byte span for the status line, Date, Content-Length, optional Connection field and terminating blank line. Only the initialized prefix advances the writer. The body is appended separately after the header span is no longer needed. A buffer expansion during a body write can therefore replace the backing array safely.

## Isolated response cost

DotNetLab 1.2.0 compared the writer from `cc53d82` with the single-reservation implementation on Windows x64, .NET 11.0.1, Ryzen 9 5950X. Both Release harnesses extracted the same method as the server and exposed it to the driver. Each operation reset a preallocated 4 KiB ArrayBufferWriter and wrote a persistent 200 response containing PONG. The harness checked total bytes, status, RFC 1123 date, length and body. A nonzero managed allocation delta on the executing thread during a warmed batch failed validation.

The confirmation used 12 paired blocks with a fresh process per arm, five warmup batches, 500,000 operations per measured batch and seed 14122026. The primary metric was elapsed time per operation. Thread cycles per operation guarded against a CPU regression. The intervals below use the paired log ratio with 97.5% coverage per metric.

| Metric | Candidate / baseline | Interval |
| --- | ---: | ---: |
| Time per response | 0.765 | 0.747–0.783 |
| Thread cycles per response | 0.766 | 0.748–0.784 |

This measures response construction alone. Socket operations, routing, request parsing, buffer growth and client verification are outside the timed loop.

## Tier 1 x64

| DotNetLab disassembly metric | Baseline | Single reservation |
| --- | ---: | ---: |
| Native code bytes | 4,601 | 2,685 |
| Stack frame bytes | 240 | 168 |
| Stack references | 154 | 110 |
| Range-check failure helpers | 0 | 0 |
| SIMD instructions | 6 | 8 |

The emitted code still calls the runtime date formatter. The JIT declined to inline WriteResponse in both server profiles. Static instruction counts do not measure the number of instructions executed for an individual request.

## Remaining costs

EventPipe sampled the API workload with 32 loopback connections at depth 8 in separate diagnostic runs. In the updated server, WSASend accounted for 24.52% of self samples, WriteResponse for 1.37% and WSARecv for 0.83%. The inclusive FlushAsync share was 24.61% and overlaps the send samples. Thread pool and wait frames dominate the trace, so these shares cannot establish the fraction of elapsed time saved by changing a method.

The three-second allocation capture recorded ten generation-zero collections and 9.56 ms of GC suspensions. Process allocation counters were roughly 15 MB/s. The capture did not synchronize request counts to the counter windows, so it cannot establish bytes per request. The zero-allocation check applies only to the warmed writer.
