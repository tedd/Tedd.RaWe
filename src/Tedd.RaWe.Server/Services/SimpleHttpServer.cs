using Microsoft.Extensions.ObjectPool;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Tedd.RaWe.Server.ObjectPools;
using Tedd.RaWe.Server.Structs;
using Tedd.RaWe.Server.Utils;
using Tedd.ZeroAllocationLogger;

namespace Tedd.RaWe.Server.Services;
public class SimpleHttpServer : IDisposable
{
    private readonly SocketPool _socketPool = new(maximumRetained: Constants.MaxRequestSize);
    private readonly AlignedMemoryManager<HttpServerData> _httpServerData = new();
    private readonly ClientDataPool _clientDataPool = new(Constants.MaxSimultaneousClients);

    // Pre-encoded ASCII bytes for "GET /ping" for efficient comparison.
    // Using ASCII as HTTP headers are ASCII-encoded.
    private static readonly byte[] HttpGetPingRequest = Encoding.ASCII.GetBytes("GET /ping");
    // Pre-encoded UTF8 bytes for the JSON response.
    private readonly SemaphoreSlim _connectionSemaphore = new(Constants.MaxSimultaneousClients, Constants.MaxSimultaneousClients);
    private CancellationToken _cancellationToken = CancellationToken.None;
    //public static Lock Lock = new();

    #region StartAsync
    public async Task StartAsync(int port, CancellationToken cancellationToken)
    {
        if (_cancellationToken != CancellationToken.None)
            throw new InvalidOperationException("Server is already running.");
        _cancellationToken = cancellationToken;

        // Get direct reference to HttpServerData
        ref HttpServerData clientData = ref _httpServerData.Value;

        // Define the endpoint to listen on. IPAddress.Any listens on all network interfaces.
        var endpoint = new IPEndPoint(IPAddress.IPv6Any, port);
        using var listener = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            DualMode = true // Enable dual mode for IPv4 and IPv6
        };

        try
        {
            listener.Bind(endpoint);
            listener.Listen(Constants.MaxPendingConnections);
            //listener.Listen();
            using (Log.AcquireScopedLock())
            {
                Log.Write("Listening on "u8);
                Log.WriteLine(endpoint);
            }

            while (true)
            {
                // Wait until we have a free slot
                await _connectionSemaphore.WaitAsync();
                // Accept new connection
                var socket = _socketPool.Get();
                var clientSocket = await listener.AcceptAsync(socket).ConfigureAwait(false);
                // Start a new session for the accepted client socket
                _ = StartSession(clientSocket).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Write("An exception occurred: "u8);
#pragma warning disable LOG_ALLOCATES
            Log.Write(ex.Message);
#pragma warning restore LOG_ALLOCATES
        }
        finally
        {
            listener.Close();
            Log.WriteLine("Server stopped."u8);
        }
    }
    #endregion

    #region IDisposable
    public void Dispose()
    {
        _socketPool.Dispose();
        _httpServerData.Dispose();
        _connectionSemaphore.Dispose();
        _cancellationToken = CancellationToken.None; // Reset cancellation token to indicate server is stopped.
    }
    #endregion


    private async Task StartSession(Socket socket)
    {
        // First, check if the socket is valid. If not, return it to the pool and exit.
        var rep = socket.RemoteEndPoint;
        if (rep is null)
        {
            using (Log.AcquireScopedLock())
            {
                Log.WriteDateTimeStamp(DateTime.UtcNow);
                Log.WriteLine("Client connected with no remote endpoint."u8);
            }

            // Disconnect the socket immediately.
            await socket.DisconnectAsync(reuseSocket: true, _cancellationToken).ConfigureAwait(false);
            // Return the socket to the pool.
            _socketPool.Return(socket);
            return;
        }

        // Get direct reference to HttpServerData.
        ref HttpServerData httpServerData = ref _httpServerData.Value;
        // Lease a ClientConnectionData from the pool, it comes out of the pool with a reset state.
        ref ClientConnectionData clientData = ref _clientDataPool.Get();
        var clientId = clientData.Id;
        try
        {


            // Get endpoint information as ASCII bytes.
            Span<byte> clientEndpointSpan = stackalloc byte[64];
            var clientEndPointSize = EndPointFormatter.WriteEndPointAscii(rep, clientEndpointSpan);
            var clientEndPoint = clientEndpointSpan.Slice(0, clientEndPointSize);

            using (Log.AcquireScopedLock())
            {
                Log.WriteDateTimeStamp(DateTime.UtcNow);
                Log.Write(" Client "u8);
                Log.Write(clientEndPoint);
                Log.Write(" connected to slot "u8);
                Log.WriteLine(clientId);
            }


            // Increment the connection count
            // Not necessary since we have a semaphore limiting connections
            // Interlocked.Increment(ref clientData.Connections);

            // Check if we are at capacity
            if (Constants.MaxSimultaneousClientsServed - _connectionSemaphore.CurrentCount >
                Constants.MaxSimultaneousClientsServed)
            {
                // Send 503 Service Unavailable response
                await socket.SendAsync(ServerHeaders.OverloadedResponse, _cancellationToken).ConfigureAwait(false);
                using (Log.AcquireScopedLock())
                {
                    Log.WriteDateTimeStamp(DateTime.UtcNow);
                    Log.Write(" Slot "u8);
                    Log.Write(clientId);
                    Log.WriteLine(": Server is overloaded."u8);
                }

                await socket.DisconnectAsync(true, _cancellationToken).ConfigureAwait(false);
                return;
            }

            //
            // We good, we can proceed with the session.
            //



            var pipe = new Pipe();
            var writing = FillPipeAsync(socket, pipe.Writer, clientId);
            var reading = ReadPipeAsync(socket, pipe.Reader, clientId);


            // Await both the reading and writing tasks to complete.
            await Task.WhenAll(reading, writing).ConfigureAwait(false);
            // Both tasks have completed, we are done.
        }
        catch (SocketException)
        {
        }
        finally
        {
            try
            {
                if (socket.Connected)
                    await socket.DisconnectAsync(reuseSocket: true, _cancellationToken);
            }
            catch (SocketException) { }

            _socketPool.Return(socket);
            _clientDataPool.Return(clientId);
        }
    }

    private async Task FillPipeAsync(Socket socket, PipeWriter writer, int clientId)
    {
#pragma warning disable DANGEROUS_RACE_CONDITION
        // Immediately get the client data
        ref ClientConnectionData clientData = ref _clientDataPool.GetSpecific(clientId);
#pragma warning restore DANGEROUS_RACE_CONDITION


        const int minimumBufferSize = 512;
        var totalBytesRead = 0;
#pragma warning disable DANGEROUS_RACE_CONDITION
        while (!_clientDataPool.GetSpecific(clientId).IsCancelled)
#pragma warning restore DANGEROUS_RACE_CONDITION
        {
            try
            {
                // Request a block of memory from the PipeWriter.
                Memory<byte> memory = writer.GetMemory(minimumBufferSize);

                // Asynchronously receive data from the socket into the allocated memory.
                int bytesRead = await socket.ReceiveAsync(memory, SocketFlags.None, _cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    break; // Connection closed by the client.
                }

                totalBytesRead += bytesRead;
                if (totalBytesRead > Constants.MaxRequestSize)
                {
                    await socket.SendAsync(ServerHeaders.TooMuchDataResponse, _cancellationToken).ConfigureAwait(false);
                    await socket.DisconnectAsync(reuseSocket: true, _cancellationToken).ConfigureAwait(false);

                    using (Log.AcquireScopedLock())
                    {
                        Log.WriteDateTimeStamp(DateTime.UtcNow);
                        Log.Write(" Slot "u8);
                        Log.Write(clientId);
                        Log.Write(": Client sent too much data, closing connection. Bytes: "u8);
                        Log.Write(totalBytesRead);
                    }

                    break;
                }


                // Inform the PipeWriter how much data was actually written.
                writer.Advance(bytesRead);
            }
            catch (Exception ex)
            {
                using (Log.AcquireScopedLock())
                {
                    Log.WriteDateTimeStamp(DateTime.UtcNow);
                    Log.Write("Slot "u8);
                    Log.Write(clientId);
                    Log.Write(": An error occurred while reading from the socket: "u8);
#pragma warning disable LOG_ALLOCATES
                    Log.WriteLine(ex.Message);
#pragma warning restore LOG_ALLOCATES
                    break;
                }
            }

            // Make the data available to the PipeReader and check for backpressure.
            FlushResult result = await writer.FlushAsync(_cancellationToken).ConfigureAwait(false);

            if (result.IsCompleted)
            {
                break;
            }
        }

        // Signal to the reader that we are done writing.
        await writer.CompleteAsync();
    }

    private async Task ReadPipeAsync(Socket socket, PipeReader reader, int clientId)
    {
#pragma warning disable DANGEROUS_RACE_CONDITION
        while (!_clientDataPool.GetSpecific(clientId).IsCancelled)
#pragma warning restore DANGEROUS_RACE_CONDITION
        {
            // Asynchronously wait for data to be available in the PipeReader.
            var result = await reader.ReadAsync(_cancellationToken).ConfigureAwait(false);
            var buffer = result.Buffer;

            // Check if we have enough data to read the first 4 bytes
            if (buffer.Length >= 4)
            {
                bool isGet = false, isPost = false;
                // For efficiency, try to get the first segment directly
                if (buffer.First.Length >= 4)
                {
                    // If the first segment has at least 4 bytes, we can read directly from it
                    var firstInt32 = MemoryMarshal.Read<int>(buffer.First.Span);
                    isGet = firstInt32 == ServerHeaders.i32GET_;
                    isPost = firstInt32 == ServerHeaders.i32POST;
                }
                else
                {
                    // If the first 4 bytes span multiple segments, copy to a temporary span
                    Span<byte> temp = stackalloc byte[4];
                    buffer.Slice(0, 4).CopyTo(temp);
                    var firstInt32 = MemoryMarshal.Read<int>(temp);
                    isGet = firstInt32 == ServerHeaders.i32GET_;
                    isPost = firstInt32 == ServerHeaders.i32POST;
                }

                if (!isGet && !isPost)
                {
                    // If the first 4 bytes are not GET or POST, we can skip processing this request.
                    // This is a simple protocol, so we just ignore other requests.
                    using (Log.AcquireScopedLock())
                    {
                        Log.WriteDateTimeStamp(DateTime.UtcNow);
                        Log.Write(" Slot "u8);
                        Log.Write(clientId);
                        Log.WriteLine(": Ignoring non-GET/POST request."u8);
                    }

                    await socket.SendAsync(ServerHeaders.BadRequestResponse, _cancellationToken).ConfigureAwait(false);
                    await socket.DisconnectAsync(reuseSocket: true, _cancellationToken).ConfigureAwait(false);
#pragma warning disable DANGEROUS_RACE_CONDITION
                    _clientDataPool.GetSpecific(clientId).IsCancelled = true;
#pragma warning restore DANGEROUS_RACE_CONDITION
                    break;
                }
            }

            // In this simple case, we process the request and exit.
            // A more complex server would loop here, processing multiple requests.
            if (TryParseRequest(ref buffer))
            {
                // The request is valid, send the response.
                await socket.SendAsync(ServerHeaders.PongResponse, SocketFlags.None, _cancellationToken).ConfigureAwait(false);
                // The work is done for this simple protocol, so we can stop reading.
                await socket.DisconnectAsync(reuseSocket: true, _cancellationToken).ConfigureAwait(false);
                break;
            }

            // Inform the PipeReader how much of the buffer we have consumed and examined.
            reader.AdvanceTo(buffer.Start, buffer.End);

            // If the client closes the connection, or we're done with the request.
            if (result.IsCompleted)
            {
                break;
            }
        }

        // Signal that we are done reading.
        await reader.CompleteAsync();
    }

    private static bool TryParseRequest(ref ReadOnlySequence<byte> buffer)
    {
        // The ReadOnlySequence can be multi-segmented.
        // For a short, fixed string like this, we can take a shortcut.
        // A more robust parser would need to handle sequences spanning multiple segments.
        if (buffer.Length < HttpGetPingRequest.Length)
        {
            return false; // Not enough data yet.
        }

        // Take a slice of the buffer corresponding to the length of our target request.
        var requestSlice = buffer.Slice(0, HttpGetPingRequest.Length);

        // Compare the slice with our pre-encoded request bytes.
        // SequenceEqual is optimized to handle ReadOnlySequence<T>.
        //if (requestSlice.Slice(0, HttpGetPingRequest.Length) == HttpGetPingRequest)
        {
            return true;
        }

        return false;
    }
}