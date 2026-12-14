using System.Buffers;
using System.Buffers.Text;
using System.Net.Sockets;
using static Tedd.RaWe.Server.Services.HttpRequestParser;

namespace Tedd.RaWe.Server.Services;

// Memory remains valid until the application returns. True ends the HTTP connection.
internal delegate ValueTask<bool> AsyncRequestHandler(Socket socket, IncomingRequest request, CancellationToken token);

internal readonly record struct IncomingRequest(ReadOnlyMemory<byte> Method, ReadOnlyMemory<byte> Target,
    ReadOnlyMemory<byte> Headers, ReadOnlyMemory<byte> Body, ReadOnlyMemory<byte> ReadAhead, bool Close);

internal sealed class HttpConnection(Socket socket, RequestHandler? handler, CancellationTokenSource timeout,
    AsyncRequestHandler? application) : IDisposable
{
    private byte[] input = ArrayPool<byte>.Shared.Rent(MaxHeaders);
    private readonly ArrayBufferWriter<byte> output = new(4096);
    private static readonly byte[] HeaderEnd = "\r\n\r\n"u8.ToArray();
    private static readonly byte[] LineEnd = "\r\n"u8.ToArray();
    private int start, end;

    public void Dispose() => ArrayPool<byte>.Shared.Return(input);

    public async Task RunAsync()
    {
        while (true)
        {
            timeout.CancelAfter(30000);
            int headerSize = await FindAsync(start, HeaderEnd, MaxHeaders);
            if (headerSize < 0) { await FailAsync(431); return; }
            int error = Parse(input.AsSpan(start, headerSize - 2), out var head);
            if (error != 0) { await FailAsync(error); return; }

            int body = start + headerSize;
            if (head.Continue && (head.Chunked || head.Length > end - body))
            {
                output.Write("HTTP/1.1 100 Continue\r\n\r\n"u8);
                await FlushAsync();
            }

            int next;
            if (head.Chunked)
            {
                var result = await DecodeAsync(body);
                if (result.Error != 0) { await FailAsync(result.Error); return; }
                head.Length = result.Length;
                next = result.Next;
            }
            else
            {
                next = body + head.Length;
                while (end < next) await ReadAsync();
            }

            if (application != null)
            {
                int target = start + head.MethodLength + 1;
                int fields = target + head.TargetLength + 11;
                var request = new IncomingRequest(input.AsMemory(start, head.MethodLength),
                    input.AsMemory(target, head.TargetLength), input.AsMemory(fields, body - fields - 2),
                    input.AsMemory(body, head.Length), input.AsMemory(next, end - next), head.Close);
                timeout.CancelAfter(Timeout.Infinite);
                if (await application(socket, request, timeout.Token)) return;
            }
            else if (!Dispatch(head, body)) { await FailAsync(500); return; }
            start = next;
            if (head.Close || start == end || output.WrittenCount >= 32768) await FlushAsync();
            if (head.Close) return;
            if (start == end) start = end = 0;
            else if (start >= MaxHeaders)
            {
                input.AsSpan(start, end - start).CopyTo(input);
                end -= start;
                start = 0;
            }
        }
    }

    private bool Dispatch(RequestHead head, int body)
    {
        var method = input.AsSpan(start, head.MethodLength);
        int target = start + method.Length + 1;
        int fields = target + head.TargetLength + 11;
        HttpReply reply;
        try
        {
            reply = handler!(method, input.AsSpan(target, head.TargetLength),
                input.AsSpan(fields, body - fields - 2), input.AsSpan(body, head.Length));
        }
        catch (Exception) { return false; }
        WriteResponse(reply.Status, reply.Body, head.Close, method.SequenceEqual("HEAD"u8));
        return true;
    }

    private async ValueTask<int> FindAsync(int offset, byte[] separator, int limit)
    {
        int scan = offset;
        while (true)
        {
            int i = input.AsSpan(scan, Math.Min(end, offset + limit) - scan).IndexOf(separator);
            if (i >= 0) return scan - offset + i + separator.Length;
            if (end - offset >= limit) return -1;
            scan = Math.Max(offset, end - separator.Length + 1);
            await ReadAsync();
        }
    }

    // Decoded bytes always trail the read cursor. Leave any next request untouched.
    private async ValueTask<(int Error, int Length, int Next)> DecodeAsync(int body)
    {
        int pos = body, written = 0, overhead = 0;
        while (true)
        {
            int size = await FindAsync(pos, LineEnd, 1024);
            if (size < 3 || (overhead += size + 2) > MaxHeaders) return (400, 0, 0);
            var line = input.AsSpan(pos, size - 2);
            int ext = line.IndexOf((byte)';');
            if (ext >= 0)
            {
                if (line[ext..].ContainsAnyExceptInRange((byte)' ', (byte)'~')) return (400, 0, 0);
                line = line[..ext];
            }
            if (!Utf8Parser.TryParse(line, out uint count, out int used, 'X') || used != line.Length)
                return (400, 0, 0);
            if (count > MaxBody - written) return (413, 0, 0);
            pos += size;
            int tail = pos + (int)count;
            while (end < tail + 2) await ReadAsync();
            if (!input.AsSpan(tail, 2).SequenceEqual("\r\n"u8)) return (400, 0, 0);
            if (count == 0) return (0, written, tail + 2);
            input.AsSpan(pos, (int)count).CopyTo(input.AsSpan(body + written));
            written += (int)count;
            pos = tail + 2;
        }
    }

    private async ValueTask ReadAsync()
    {
        // A pipelined client may be waiting for earlier replies before sending more.
        if (output.WrittenCount != 0) await FlushAsync();
        if (end == input.Length)
        {
            var larger = ArrayPool<byte>.Shared.Rent(end * 2);
            input.CopyTo(larger, 0);
            ArrayPool<byte>.Shared.Return(input);
            input = larger;
        }
        int read = await socket.ReceiveAsync(input.AsMemory(end), SocketFlags.None, timeout.Token);
        if (read == 0) throw new EndOfStreamException();
        end += read;
    }

    private async ValueTask FlushAsync()
    {
        var pending = output.WrittenMemory;
        while (!pending.IsEmpty)
        {
            int sent = await socket.SendAsync(pending, SocketFlags.None, timeout.Token);
            if (sent == 0) throw new EndOfStreamException();
            pending = pending[sent..];
        }
        output.ResetWrittenCount();
    }

    private ValueTask FailAsync(int status)
    {
        WriteResponse(status, default, true, false);
        return FlushAsync();
    }

    private void WriteResponse(int status, ReadOnlySpan<byte> body, bool close, bool head)
    {
        // One reservation covers the longest reason, both decimal fields and Connection: close.
        var header = output.GetSpan(160);
        "HTTP/1.1 "u8.CopyTo(header);
        int pos = "HTTP/1.1 "u8.Length;
        Utf8Formatter.TryFormat(status, header[pos..], out int n);
        pos += n;
        ReadOnlySpan<byte> reason = status switch
        {
            200 => " OK"u8,
            400 => " Bad Request"u8,
            404 => " Not Found"u8,
            413 => " Payload Too Large"u8,
            417 => " Expectation Failed"u8,
            431 => " Request Header Fields Too Large"u8,
            500 => " Internal Server Error"u8,
            _ => " "u8
        };
        reason.CopyTo(header[pos..]);
        pos += reason.Length;
        "\r\nDate: "u8.CopyTo(header[pos..]);
        pos += "\r\nDate: "u8.Length;
        Utf8Formatter.TryFormat(DateTime.UtcNow, header[pos..], out n, 'R');
        pos += n;
        "\r\nContent-Length: "u8.CopyTo(header[pos..]);
        pos += "\r\nContent-Length: "u8.Length;
        Utf8Formatter.TryFormat(body.Length, header[pos..], out n);
        pos += n;
        ReadOnlySpan<byte> end = close ? "\r\nConnection: close\r\n\r\n"u8 : "\r\n\r\n"u8;
        end.CopyTo(header[pos..]);
        output.Advance(pos + end.Length);
        if (!head) output.Write(body);
    }
}
