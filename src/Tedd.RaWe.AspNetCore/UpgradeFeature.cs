using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Tedd.RaWe.Server.Services;

namespace Microsoft.AspNetCore.Hosting;

internal sealed class UpgradeFeature(Socket socket, IncomingRequest input, IHttpRequestFeature request,
    RaWeResponse response, CancellationToken aborted) : IHttpUpgradeFeature, IDisposable
{
    private UpgradeStream? stream;
    private CancellationTokenRegistration registration;

    public bool IsUpgradableRequest { get; } = !input.Close && input.Body.IsEmpty &&
        request.Headers.Upgrade.Count > 0 &&
        request.Headers.GetCommaSeparatedValues("Connection").Contains("Upgrade", StringComparer.OrdinalIgnoreCase);

    public async Task<Stream> UpgradeAsync()
    {
        if (!IsUpgradableRequest || response.HasStarted || stream != null)
            throw new InvalidOperationException("Cannot upgrade this request.");
        await response.UpgradeAsync();
        registration = aborted.Register(socket.Dispose);
        return stream = new UpgradeStream(socket, input.ReadAhead.ToArray());
    }

    public void Dispose()
    {
        registration.Dispose();
        stream?.Dispose();
    }

    // The HTTP receive buffer may already contain the first protocol frame.
    private sealed class UpgradeStream(Socket socket, ReadOnlyMemory<byte> prefix) : NetworkStream(socket)
    {
        private int Drain(Span<byte> destination)
        {
            int count = Math.Min(prefix.Length, destination.Length);
            prefix.Span[..count].CopyTo(destination);
            prefix = prefix[count..];
            return count;
        }

        public override int Read(Span<byte> buffer) =>
            prefix.IsEmpty ? base.Read(buffer) : Drain(buffer);

        public override int Read(byte[] buffer, int offset, int count) =>
            prefix.IsEmpty ? base.Read(buffer, offset, count) : Drain(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            prefix.IsEmpty ? base.ReadAsync(buffer, token) : ValueTask.FromResult(Drain(buffer.Span));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
    }
}
