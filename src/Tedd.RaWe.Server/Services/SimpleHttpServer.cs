//using Microsoft.Extensions.ObjectPool;

//using System;
//using System.Buffers;
//using System.Collections.Generic;
//using System.ComponentModel.DataAnnotations;
//using System.Diagnostics;
//using System.IO.Pipelines;
//using System.Linq;
//using System.Net;
//using System.Net.Sockets;
//using System.Net.WebSockets;
//using System.Runtime.InteropServices;
//using System.Text;
//using System.Threading;
//using System.Threading.Tasks;

//using Tedd.RaWe.Server.ObjectPools;
//using Tedd.RaWe.Server.Structs;
//using Tedd.RaWe.Server.Utils;
//using Tedd.ZeroAllocationLogger;

//namespace Tedd.RaWe.Server.Services;
//public class SimpleHttpServer : IDisposable
//{
//    private readonly SocketPool _socketPool = new(maximumRetained: Constants.MaxRequestSize);
//    private readonly SocketAsyncEventArgsPool _socketAsyncEventArgsPool = new(maximumRetained: Constants.MaxRequestSize);
//    private readonly AlignedMemoryManager<HttpServerData> _httpServerData = new();
//    private readonly ClientDataPool _clientDataPool = new(Constants.MaxSimultaneousClients);

//    // Pre-encoded ASCII bytes for "GET /ping" for efficient comparison.
//    // Using ASCII as HTTP headers are ASCII-encoded.
//    private static readonly byte[] HttpGetPingRequest = Encoding.ASCII.GetBytes("GET /ping");
//    // Pre-encoded UTF8 bytes for the JSON response.
//    private readonly SemaphoreSlim _connectionSemaphore = new(Constants.MaxSimultaneousClients, Constants.MaxSimultaneousClients);
//    private CancellationToken _cancellationToken = CancellationToken.None;
//    //public static Lock Lock = new();

//    #region StartAsync
//    public async Task StartAsync(int port, CancellationToken cancellationToken)
//    {
//        if (_cancellationToken != CancellationToken.None)
//            throw new InvalidOperationException("Server is already running.");
//        _cancellationToken = cancellationToken;

//        {
//            var sockets = new List<Socket>(Constants.SocketPoolWarmup);
//            var socketArgs = new List<SocketAsyncEventArgs>(Constants.SocketPoolWarmup);
//            // Warm up the socket pool with a number of sockets.

//            for (var i = 0; i < Constants.SocketPoolWarmup; i++)
//            {
//                sockets.Add(_socketPool.Get());
//                socketArgs.Add(_socketAsyncEventArgsPool.Get());
//            }
//            // Return the warmed up sockets to the pool.
//            foreach (var socket in sockets)
//                _socketPool.Return(socket);
//            foreach (var socketArg in socketArgs)
//                _socketAsyncEventArgsPool.Return(socketArg);
//        }
//        //// Get direct reference to HttpServerData
//        //ref HttpServerData clientData = ref _httpServerData.Value;

//        // Define the endpoint to listen on. IPAddress.Any listens on all network interfaces.
//        var endpoint = new IPEndPoint(IPAddress.IPv6Any, port);
//        using var listener = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
//        {
//            DualMode = true // Enable dual mode for IPv4 and IPv6
//        };

//        try
//        {
//            listener.Bind(endpoint);
//            listener.Listen(Constants.MaxPendingConnections);
//            //listener.Listen();
//            Log.Write("Listening on "u8);
//            Log.WriteLine(endpoint);

//            async Task AcceptLoop()
//            {
//                while (true)
//                {
//                    // Wait until we have a free slot
//                    await _connectionSemaphore.WaitAsync(_cancellationToken);
//                    // Accept new connection
//                    var socket = _socketPool.Get();
//                    var clientSocket = await SocketIoUtils.SafeAcceptAsync(listener, socket, _cancellationToken)
//                        .ConfigureAwait(false);

//                    // We were not able to accept the connection?
//                    if (clientSocket == null)
//                    {
//                        // Return the socket
//                        _socketPool.Return(socket);
//                        continue;
//                    }

//                    //                var clientSocket = await listener.AcceptAsync(socket, _cancellationToken).ConfigureAwait(false);
//                    // Start a new session for the accepted client socket
//                    _ = StartSession(clientSocket).ConfigureAwait(false);
//                }
//            }

//            var acceptLoops = new List<Task>();
//            for (var i = 0; i < Constants.SocketAcceptThreads; i++)
//                acceptLoops.Add(AcceptLoop());

//            Task.WaitAll(acceptLoops, _cancellationToken);

//        }
//        catch (Exception ex)
//        {
//            Log.Write("An exception occurred: "u8);
//#pragma warning disable LOG_ALLOCATES
//            Log.Write(ex.Message);
//#pragma warning restore LOG_ALLOCATES
//        }
//        finally
//        {
//            listener.Close();
//            Log.WriteLine("Server stopped."u8);
//        }
//    }
//    #endregion

//    #region IDisposable
//    public void Dispose()
//    {
//        _socketPool.Dispose();
//        _httpServerData.Dispose();
//        _connectionSemaphore.Dispose();
//        _cancellationToken = CancellationToken.None; // Reset cancellation token to indicate server is stopped.
//    }
//    #endregion


//    private async Task StartSession(Socket socket)
//    {
//        var clientId = -1;
//        try
//        {
//            // First, check if the socket is valid. If not, return it to the pool and exit.
//            var rep = socket.RemoteEndPoint;
//            if (rep is null)
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.WriteLine(" Client connected with no remote endpoint. Closing."u8);
//                return;
//            }

//            // Lease a ClientConnectionData from the pool, it comes out of the pool with a reset state.
//            ref ClientConnectionData clientData = ref _clientDataPool.Get();
//            clientId = clientData.Id;

//            //
//            // Log it
//            //
//            //Log.WriteDateTimeStamp(DateTime.UtcNow);
//            Log.Write(" Slot "u8);
//            Log.Write(clientId);
//            Log.Write(": Client connect: "u8);
//            Log.WriteLine(rep);

//            //
//            // Check if we are at capacity
//            //
//            if (Constants.MaxSimultaneousClientsServed - _connectionSemaphore.CurrentCount >
//                Constants.MaxSimultaneousClientsServed)
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.Write(" Slot "u8);
//                Log.Write(clientId);
//                Log.WriteLine(": Server is overloaded."u8);

//                // Send 503 Service Unavailable response
//                await SocketIoUtils.SafeSendAsync(clientId, socket, ServerHeaders.OverloadedResponse, _cancellationToken).ConfigureAwait(false);
//                return;
//            }

//            //
//            // We good, we can proceed with the session.
//            //
//            var pipe = new Pipe();
//            var writing = FillPipeAsync(socket, pipe.Writer, clientId);
//            var reading = ReadPipeAsync(socket, pipe.Reader, clientId);

//            // Await both the reading and writing tasks to complete.
//            await Task.WhenAll(reading, writing).ConfigureAwait(false);
//            // Both tasks have completed, we are done.
//        }
//        catch (Exception ex)
//        {
//            Log.WriteDateTimeStamp(DateTime.UtcNow);
//            Log.Write(" Slot "u8);
//            Log.Write(clientId);
//            Log.Write(": Exception in StartSession: "u8);
//#pragma warning disable LOG_ALLOCATES
//            Log.WriteLine(ex.ToString());
//#pragma warning restore LOG_ALLOCATES
//        }
//        finally
//        {
//            // Clean up by putting stuff back into the pools (if they can be reused)
//            var reuseSocket = await SocketIoUtils.SafeShutdownAsync(clientId, socket, _cancellationToken).ConfigureAwait(false);
//            if (reuseSocket)
//                _socketPool.Return(socket);
//            if (clientId > -1)
//                _clientDataPool.Return(clientId);
//            _connectionSemaphore.Release();
//        }
//    }

//    private async Task FillPipeAsync(Socket socket, PipeWriter writer, int clientId)
//    {
//        var startTime = Environment.TickCount64;
//        var lastByteAt = startTime;
//        const int minimumBufferSize = 512;
//        var totalBytesRead = 0;
//        while (true)
//        {
//            try
//            {
//#pragma warning disable DANGEROUS_RACE_CONDITION
//                bool IsCancelled() => _clientDataPool.GetSpecific(clientId).IsCancelled;
//#pragma warning restore DANGEROUS_RACE_CONDITION
//                if (IsCancelled())
//                    break;


//                // Request a block of memory from the PipeWriter.
//                var memory = writer.GetMemory(minimumBufferSize);

//                // Asynchronously receive data from the socket into the allocated memory.
//                var bytesRead = await SocketIoUtils.SafeReceiveAsync(clientId, socket, memory, _cancellationToken);

//                // Remote client hung up?
//                if (bytesRead == -1)
//                {
//                    // await SocketIoUtils.SafeShutdownAsync(clientId, socket, _cancellationToken).ConfigureAwait(false);

//                    Log.WriteDateTimeStamp(DateTime.UtcNow);
//                    Log.Write(" Slot "u8);
//                    Log.Write(clientId);
//                    Log.WriteLine(": Client closed connection."u8);

//                    writer.CancelPendingFlush();
//                    break;
//                }

//                // No new data? Loop back and check again.
//                if (bytesRead == 0)
//                {
//                    var lastByteAge = Environment.TickCount64 - lastByteAt;
//                    if (lastByteAge > Constants.MaxTimeSinceLastByteμs)
//                    {
//                        Log.WriteDateTimeStamp(DateTime.UtcNow);
//                        Log.Write(" Slot "u8);
//                        Log.Write(clientId);
//                        Log.Write(": Client read timeout after "u8);
//                        Log.Write(lastByteAge);
//                        Log.WriteLine(" μs."u8);

//                        writer.CancelPendingFlush();
//                        break;
//                    }

//                    // Wait before we loop back
//                    //if (Constants.SocketNoDataRetryDelay > 0)
//                    await Task.Delay(Constants.SocketNoDataRetryDelay, _cancellationToken).ConfigureAwait(false);
//                    continue;
//                }
//                else
//                    lastByteAt = Environment.TickCount64;

//                totalBytesRead += bytesRead;
//                if (totalBytesRead > Constants.MaxRequestSize)
//                {
//                    Log.WriteDateTimeStamp(DateTime.UtcNow);
//                    Log.Write(" Slot "u8);
//                    Log.Write(clientId);
//                    Log.Write(": Client sent too much data, closing connection. Bytes: "u8);
//                    Log.WriteLine(totalBytesRead);

//                    // If the client sends too much data, we send a 413 Too Much Data response.
//                    await SocketIoUtils.SafeSendAsync(clientId, socket, ServerHeaders.TooMuchDataResponse, _cancellationToken).ConfigureAwait(false);
//                    writer.CancelPendingFlush();
//                    break;
//                }

//                // Inform the PipeWriter how much data was actually written.
//                writer.Advance(bytesRead);
//            }
//            catch (Exception ex)
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.Write(" Slot "u8);
//                Log.Write(clientId);
//                Log.Write(": An error occurred while reading from the socket: "u8);
//#pragma warning disable LOG_ALLOCATES
//                Log.WriteLine(ex.Message);
//#pragma warning restore LOG_ALLOCATES

//                await SocketIoUtils.SafeSendAsync(clientId, socket, ServerHeaders.InternalServerErrorResponse, _cancellationToken).ConfigureAwait(false);
//                // If an error occurs, we cancel the connection.
//                writer.CancelPendingFlush();
//                break;
//            }

//            // Make the data available to the PipeReader and check for backpressure.
//            var result = await writer.FlushAsync(_cancellationToken).ConfigureAwait(false);

//            // If cancel is requested we exit
//            if (result.IsCanceled)
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.Write(" Slot "u8);
//                Log.Write(clientId);
//                Log.WriteLine(": PipeWriter was cancelled."u8);

//                break;
//            }

//            // If the PipeReader has completed reading, we can stop writing.
//            if (result.IsCompleted)
//                break;
//        }

//        // Signal to the reader that we are done writing.
//        await writer.CompleteAsync();

//#pragma warning disable DANGEROUS_RACE_CONDITION
//        _clientDataPool.GetSpecific(clientId).IsCancelled = true;
//#pragma warning restore DANGEROUS_RACE_CONDITION
//    }

//    private async Task ReadPipeAsync(Socket socket, PipeReader reader, int clientId)
//    {
//        while (true)
//        {
//#pragma warning disable DANGEROUS_RACE_CONDITION
//            bool IsCancelled() => _clientDataPool.GetSpecific(clientId).IsCancelled;
//#pragma warning restore DANGEROUS_RACE_CONDITION
//            if (IsCancelled())
//                break;
//            // Asynchronously wait for data to be available in the PipeReader.
//            var result = await reader.ReadAsync(_cancellationToken).ConfigureAwait(false);
//            if (result.IsCanceled || result.IsCompleted)
//                break;

//            var buffer = result.Buffer;

//            // Default examined position is the end of the current buffer.
//            SequencePosition examined = buffer.End;
//            SequencePosition consumed = buffer.Start;

//            try
//            {

//                // Check if we have enough data to read the first 4 bytes
//                if (buffer.Length >= 4)
//                {
//                    bool isGet = false, isPost = false;
//                    // For efficiency, try to get the first segment directly
//                    if (buffer.First.Length >= 4)
//                    {
//                        // If the first segment has at least 4 bytes, we can read directly from it
//                        var firstInt32 = MemoryMarshal.Read<int>(buffer.First.Span);
//                        isGet = firstInt32 == ServerHeaders.i32GET_;
//                        isPost = firstInt32 == ServerHeaders.i32POST;
//                    }
//                    else
//                    {
//                        // If the first 4 bytes span multiple segments, copy to a temporary span
//                        Span<byte> temp = stackalloc byte[4];
//                        buffer.Slice(0, 4).CopyTo(temp);
//                        var firstInt32 = MemoryMarshal.Read<int>(temp);
//                        isGet = firstInt32 == ServerHeaders.i32GET_;
//                        isPost = firstInt32 == ServerHeaders.i32POST;
//                    }

//                    if (!isGet && !isPost)
//                    {
//                        // If the first 4 bytes are not GET or POST, we can skip processing this request.
//                        // This is a simple protocol, so we just ignore other requests.
//                        Log.WriteDateTimeStamp(DateTime.UtcNow);
//                        Log.Write(" Slot "u8);
//                        Log.Write(clientId);
//                        Log.WriteLine(": Ignoring non-GET/POST request."u8);

//                        await SocketIoUtils
//                            .SafeSendAsync(clientId, socket, ServerHeaders.BadRequestResponse, _cancellationToken)
//                            .ConfigureAwait(false);

//                        // We done
//                        break;
//                    }

//                    // In this simple case, we process the request and exit.
//                    // A more complex server would loop here, processing multiple requests.
//                    if (isGet && TryParseRequest(ref buffer))
//                    {
//                        Log.WriteDateTimeStamp(DateTime.UtcNow);
//                        Log.Write(" Slot "u8);
//                        Log.Write(clientId);
//                        Log.WriteLine(": Valid test request, sending pong."u8);

//                        // The request is valid, send the response.
//                        await SocketIoUtils
//                            .SafeSendAsync(clientId, socket, ServerHeaders.PongResponse, _cancellationToken)
//                            .ConfigureAwait(false);
//                    }

//                    // This was either a GET request or a POST request, we can exit now.
//                    break;
//                }

//            }
//            finally
//            {
//                // Crucially, advance the reader.
//                // 'consumed' will point to the data processed.
//                // 'examined' will point to the end of the buffer we looked at.
//                // The pipe will now wait for new data if needed.
//                reader.AdvanceTo(consumed, examined);
//            }

//            // If the PipeReader has backpressure, we need to wait until it is ready to read more data.
//            if (result.IsCanceled)
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.Write(" Slot "u8);
//                Log.Write(clientId);
//                Log.WriteLine(": PipeReader was cancelled."u8);
//                break;
//            }

//            // If the client closes the connection, or we're done with the request.
//            if (result.IsCompleted)
//                break;
//        }

//        // Signal that we are done reading.
//        await reader.CompleteAsync();

//#pragma warning disable DANGEROUS_RACE_CONDITION
//        _clientDataPool.GetSpecific(clientId).IsCancelled = true;
//#pragma warning restore DANGEROUS_RACE_CONDITION

//    }

//    private static bool TryParseRequest(ref ReadOnlySequence<byte> buffer)
//    {
//        // The ReadOnlySequence can be multi-segmented.
//        // For a short, fixed string like this, we can take a shortcut.
//        // A more robust parser would need to handle sequences spanning multiple segments.
//        if (buffer.Length < HttpGetPingRequest.Length)
//        {
//            return false; // Not enough data yet.
//        }

//        // Take a slice of the buffer corresponding to the length of our target request.
//        var requestSlice = buffer.Slice(0, HttpGetPingRequest.Length);

//        // Compare the slice with our pre-encoded request bytes.
//        // SequenceEqual is optimized to handle ReadOnlySequence<T>.
//        //if (requestSlice.Slice(0, HttpGetPingRequest.Length) == HttpGetPingRequest)
//        {
//            return true;
//        }

//        return false;
//    }
//}