using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace Microsoft.AspNetCore.Hosting;

internal sealed class RaWeResponse : IHttpResponseFeature
{
    private readonly Stream transport;
    private readonly CancellationToken aborted;
    private readonly bool head;
    private readonly Stack<(Func<object, Task> Run, object State)> starting = new(), completed = new();
    private bool chunked, suppressed, ended;
    private long? remaining;
    private int status = 200;
    private string? reason;
    private IHeaderDictionary headers = new HeaderDictionary();

    public RaWeResponse(Stream transport, bool head, bool close, CancellationToken aborted)
    {
        this.transport = transport;
        this.head = head;
        this.aborted = aborted;
        Close = close;
        Body = new ResponseStream(this);
        Output = new ResponseBody(this);
    }

    public bool HasStarted { get; private set; }
    public bool Close { get; private set; }
    public Stream Body { get; set; }
    public IHttpResponseBodyFeature Output { get; }
    public int StatusCode { get => status; set { CheckMutable(); status = value; } }
    public string? ReasonPhrase { get => reason; set { CheckMutable(); reason = value; } }
    public IHeaderDictionary Headers { get => headers; set { CheckMutable(); headers = value; } }

    private void CheckMutable()
    {
        if (HasStarted) throw new InvalidOperationException("Response already started.");
    }

    public void OnStarting(Func<object, Task> callback, object state)
    {
        CheckMutable();
        starting.Push((callback, state));
    }

    public void OnCompleted(Func<object, Task> callback, object state) => completed.Push((callback, state));

    internal async Task FinishAsync(ILogger logger)
    {
        while (completed.TryPop(out var action))
        {
            try { await action.Run(action.State); }
            catch (Exception ex) { logger.LogError(ex, "Response completion callback failed"); }
        }
    }

    private static string Validate(string value)
    {
        foreach (char c in value)
            if ((c < ' ' && c != '\t') || c == 127) throw new InvalidOperationException("Invalid HTTP field value.");
        return value;
    }

    internal async Task UpgradeAsync()
    {
        StatusCode = 101;
        headers.Connection = "Upgrade";
        await StartAsync(upgrade: true);
        Close = ended = true;
    }

    private async Task StartAsync(bool upgrade = false)
    {
        if (HasStarted) return;
        aborted.ThrowIfCancellationRequested();
        while (starting.TryPop(out var action)) await action.Run(action.State);
        if (upgrade ? status != 101 : status is < 200 or > 999)
            throw new InvalidOperationException("Invalid final status code.");
        suppressed = upgrade || head || status is 204 or 205 or 304;
        if (upgrade || status == 204) headers.ContentLength = null;
        if (status == 205) headers.ContentLength = 0;
        if (headers.ContainsKey("Transfer-Encoding"))
            throw new InvalidOperationException("RaWe manages transfer encoding.");
        remaining = headers.ContentLength;
        if (headers.ContainsKey("Content-Length") && (remaining is null or < 0))
            throw new InvalidOperationException("Invalid response length.");
        chunked = !suppressed && remaining == null;
        if (chunked) headers.TransferEncoding = "chunked";
        if (!headers.ContainsKey("Date")) headers.Date = DateTime.UtcNow.ToString("R");
        Close |= headers.GetCommaSeparatedValues("Connection").Contains("close", StringComparer.OrdinalIgnoreCase);
        if (Close) headers.Connection = "close";

        var block = new StringBuilder("HTTP/1.1 ").Append(status).Append(' ')
            .Append(Validate(reason ?? ReasonPhrases.GetReasonPhrase(status))).Append("\r\n");
        foreach (var (key, values) in headers)
        {
            if (key.Length == 0 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c)))
                throw new InvalidOperationException("Invalid HTTP field name.");
            foreach (string? value in values)
                block.Append(key).Append(": ").Append(Validate(value ?? "")).Append("\r\n");
        }
        if (headers is HeaderDictionary dictionary) dictionary.IsReadOnly = true;
        HasStarted = true;
        await transport.WriteAsync(Encoding.UTF8.GetBytes(block.Append("\r\n").ToString()), aborted);
    }

    private async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ended) throw new InvalidOperationException("Response already completed.");
        await StartAsync();
        if (suppressed || bytes.IsEmpty) return;
        if (remaining < bytes.Length) throw new InvalidOperationException("Response exceeds Content-Length.");
        remaining -= bytes.Length;
        using var linked = token.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(token, aborted) : null;
        var cancellation = linked?.Token ?? aborted;
        if (chunked)
            await transport.WriteAsync(Encoding.ASCII.GetBytes(bytes.Length.ToString("X", CultureInfo.InvariantCulture) + "\r\n"), cancellation);
        await transport.WriteAsync(bytes, cancellation);
        if (chunked) await transport.WriteAsync("\r\n"u8.ToArray(), cancellation);
    }

    private sealed class ResponseBody(RaWeResponse response) : StreamResponseBodyFeature(response.Body)
    {
        public override async Task CompleteAsync()
        {
            if (response.ended) return;
            await base.CompleteAsync();
            await response.StartAsync();
            if (!response.suppressed && response.remaining > 0)
                throw new InvalidOperationException("Response shorter than Content-Length.");
            response.ended = true;
            if (response.chunked)
                await response.transport.WriteAsync("0\r\n\r\n"u8.ToArray(), response.aborted);
        }
    }

    private sealed class ResponseStream(RaWeResponse response) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => FlushAsync().GetAwaiter().GetResult();
        public override Task FlushAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return response.StartAsync();
        }
        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer, offset, count).GetAwaiter().GetResult();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            WriteAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) =>
            response.WriteAsync(buffer, token);
    }
}
