#define DISABLELOG

using Microsoft.Extensions.ObjectPool;

using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

using Tedd.RaWe.Server.ObjectPools;
using Tedd.ZeroAllocationLogger;

namespace Tedd.RaWe.Server.Services;


/// <summary>
/// A high-performance, low-allocation web server using the SocketAsyncEventArgs (SAEA) pattern.
/// This implementation includes per-connection buffering and the original diagnostic logging.
/// </summary>
public sealed class SaeaWebServer : IDisposable
{

    // Pre-computed response for maximum speed.
    private static readonly byte[] s_responsePayload = Encoding.UTF8.GetBytes(
        "HTTP/1.1 200 OK\r\n" +
        "Content-Type: text/plain\r\n" +
        "Content-Length: 6\r\n" +
        "Connection: keep-alive\r\n" +
        "\r\n" +
        "PONG\r\n"
    );

    // Using "GET " as a 32-bit integer for a fast check.
    private static readonly int s_get_as_int = BinaryPrimitives.ReadInt32LittleEndian("GET "u8);

    private readonly Socket _listenSocket;
    private readonly SocketPool _socketPool = new(maximumRetained: Constants.MaxSimultaneousClients);
    private readonly SocketAsyncEventArgsPool _argsPool;
    private readonly CancellationTokenSource _cts = new();
    //private readonly DefaultObjectPool<ConnectionState> _connectionStatePool = new(new DefaultPooledObjectPolicy<ConnectionState>());
    private readonly DefaultObjectPool<ConnectionState> _connectionStatePool = new(new DefaultPooledObjectPolicy<ConnectionState>());

    public SaeaWebServer(int port)
    {
        Log.WriteDateTimeStamp(DateTime.UtcNow);
        Log.WriteLine(" Server starting..."u8);

        _argsPool = new(OnIOCompleted, maximumRetained: Constants.MaxSimultaneousClients);

        // Warm up the socket pool
        {
            Log.WriteDateTimeStamp(DateTime.UtcNow);
            Log.Write(" Preallocating "u8);
            Log.Write(Constants.SocketPoolWarmup);
            Log.WriteLine(" SocketAsyncEventArgs objects into pool."u8);

            var sw = Stopwatch.StartNew();
            var socketArgs = new List<SocketAsyncEventArgs>(Constants.SocketPoolWarmup);
            var sockets = new List<Socket>(Constants.SocketPoolWarmup);
            var connectionStates = new List<ConnectionState>(Constants.SocketPoolWarmup);
            // Warm up the pool (separately to avoid interleaving memory)
            for (var i = 0; i < Constants.SocketPoolWarmup; i++)
                socketArgs.Add(_argsPool.Get());
            for (var i = 0; i < Constants.SocketPoolWarmup; i++)
                sockets.Add(_socketPool.Get());
            for (var i = 0; i < Constants.SocketPoolWarmup; i++)
                connectionStates.Add(_connectionStatePool.Get());

            // Return the warmed up objets to the pool.
            foreach (var socketArg in socketArgs)
                _argsPool.Return(socketArg);
            foreach (var socket in sockets)
                _socketPool.Return(socket);
            foreach (var connectionState in connectionStates)
                _connectionStatePool.Return(connectionState);

            sw.Stop();
            Log.WriteDateTimeStamp(DateTime.UtcNow);
            Log.Write(" Preallocate took "u8);
            Log.Write((double)sw.ElapsedTicks / Stopwatch.Frequency);
            Log.WriteLine(" ms."u8);
        }

        Log.WriteDateTimeStamp(DateTime.UtcNow);
        Log.WriteLine(" Setting up listening socket..."u8);

        var endpoint = new IPEndPoint(IPAddress.Any, port);
        _listenSocket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);

        if (OperatingSystem.IsLinux())
        {
            Log.WriteDateTimeStamp(DateTime.UtcNow);
            Log.WriteLine(" Optimizing socket for Linux high-perf..."u8);
            _listenSocket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        }

        _listenSocket.Bind(endpoint);
        _listenSocket.Listen(Constants.MaxPendingConnections);

        Log.WriteDateTimeStamp(DateTime.UtcNow);
        Log.Write(" Listening on "u8);
        Log.WriteLine(endpoint);
    }

    public void Start()
    {
        Log.WriteDateTimeStamp(DateTime.UtcNow);
        Log.WriteLine(" Socket processing starting..."u8);
        for (var i = 0; i < Constants.SocketAcceptThreads; i++)
        {

            Log.WriteDateTimeStamp(DateTime.UtcNow);
            Log.Write(" Starting socket accept: "u8);
            Log.WriteLine(i);
            StartAccept();
        }
    }

    private void StartAccept()
    {
        var acceptEventArgs = _argsPool.Get();
        //acceptEventArgs.Completed += OnIOCompleted;
        StartAccept(acceptEventArgs);
    }

    private void StartAccept(SocketAsyncEventArgs acceptEventArgs)
    {
        // Get a socket from the pool for accepting connections
        acceptEventArgs.AcceptSocket = _socketPool.Get();
        // Hook up to accept, or call immediately if ready
        if (!_listenSocket.AcceptAsync(acceptEventArgs))
            ProcessAccept(acceptEventArgs);
    }

    private void ProcessAccept(SocketAsyncEventArgs e)
    {
        if (e.SocketError == SocketError.Success)
        {
            var clientSocket = e.AcceptSocket!;
            clientSocket.NoDelay = true;

#if !DISABLELOG
                Log.WriteDateTimeStamp(DateTime.UtcNow);
                Log.Write(" Connection from "u8);
                if (clientSocket.RemoteEndPoint is not null)
                    Log.WriteLine(clientSocket.RemoteEndPoint);
                else
                    Log.WriteLine("<null>"u8);
#endif

            var readArgs = _argsPool.Get();
            //readArgs.Completed += OnIOCompleted;

            var connectionState = _connectionStatePool.Get();
            connectionState.Reset();
            connectionState.ClientSocket = clientSocket;
            readArgs.UserToken = connectionState;
            readArgs.SetBuffer(connectionState.ReceiveBuffer, 0, connectionState.ReceiveBuffer.Length);

            if (!clientSocket.ReceiveAsync(readArgs))
                ProcessReceive(readArgs);
        }
        else
        {
            // Accept failed, return the socket to the pool
            if (e.AcceptSocket is not null)
            {
#if !DISABLELOG
                    Log.WriteDateTimeStamp(DateTime.UtcNow);
                    Log.Write(" Accept error: "u8);
#pragma warning disable LOG_ALLOCATES
                    Log.WriteLine(e.SocketError.ToString());
#pragma warning restore LOG_ALLOCATES
#endif
                _socketPool.Return(e.AcceptSocket);
            }

        }

        // Reset socket event args for the next accept operation
        e.AcceptSocket = null;
        StartAccept(e);
    }

    private void ProcessReceive(SocketAsyncEventArgs e)
    {
        var state = (ConnectionState)e.UserToken!;
        var clientSocket = state.ClientSocket;

        if (e.BytesTransferred > 0 && e.SocketError == SocketError.Success)
        {
            state.BytesReceived += e.BytesTransferred;

            if (state.BytesReceived >= 4)
            {
                if (BinaryPrimitives.ReadInt32LittleEndian(state.ReceiveBuffer) == s_get_as_int)
                {
                    e.SetBuffer(s_responsePayload, 0, s_responsePayload.Length);
                    if (!clientSocket.SendAsync(e))
                    {
                        ProcessSend(e);
                    }
                }
                else
                {
                    CloseClientSocket(e);
                }
            }
            else
            {
                e.SetBuffer(state.ReceiveBuffer, state.BytesReceived, state.ReceiveBuffer.Length - state.BytesReceived);
                if (!clientSocket.ReceiveAsync(e))
                {
                    ProcessReceive(e);
                }
            }
        }
        else
        {
            CloseClientSocket(e);
        }
    }

    private void ProcessSend(SocketAsyncEventArgs e)
    {
        if (e.SocketError == SocketError.Success)
        {
            var state = (ConnectionState)e.UserToken!;
            var clientSocket = state.ClientSocket;

            // A null socket here implies it was closed elsewhere, which CloseClientSocket now handles robustly.
            if (clientSocket is null)
            {
                // The socket has already been handled for closure. We can exit.
                // The SAEA and State object will be cleaned up by the thread that initiated the close.
                return;
            }

            // The request/response cycle is complete for a keep-alive connection.
            // Prepare for the next receive operation by resetting the byte count,
            // but preserving the socket.
            //  state.BytesReceived = 0;
            state.RentMemory();
            e.SetBuffer(state.ReceiveBuffer);

            if (!clientSocket.ReceiveAsync(e))
            {
                ProcessReceive(e);
            }
        }
        else
        {
            CloseClientSocket(e);
        }
    }
    private void ProcessDisconnect(SocketAsyncEventArgs e)
    {
        var state = (ConnectionState)e.UserToken!;
        if (e.SocketError == SocketError.Success && e.DisconnectReuseSocket)
        {
            // Successfully disconnected, return the socket to the pool
            _socketPool.Return(state.ClientSocket);
        }
        else
        {
#if !DISABLELOG
                Log.WriteDateTimeStamp(DateTime.UtcNow);
                Log.Write(" Disconnect error: "u8);
#pragma warning disable LOG_ALLOCATES
                Log.WriteLine(e.SocketError.ToString());
#pragma warning restore LOG_ALLOCATES
#endif
            // Disconnect failed or was not for reuse; socket is considered tainted and must be closed.
            state.ClientSocket.Close();
        }


        // Clean up the event args
        if (e.UserToken is ConnectionState connectionState)
            // Return the connection state to the pool
            _connectionStatePool.Return(connectionState);
        e.UserToken = null;
        //e.Completed -= OnIOCompleted;

        // Return the event args to the pool
        _argsPool.Return(e);
    }

    private void OnIOCompleted(object? sender, SocketAsyncEventArgs e)
    {
        if (_cts.IsCancellationRequested)
        {
            CloseClientSocket(e);
            return;
        }

        try
        {
            switch (e.LastOperation)
            {
                case SocketAsyncOperation.Accept:
                    ProcessAccept(e);
                    break;
                case SocketAsyncOperation.Receive:
                    ProcessReceive(e);
                    break;
                case SocketAsyncOperation.Send:
                    ProcessSend(e);
                    break;
                case SocketAsyncOperation.Disconnect:
                    ProcessDisconnect(e);
                    break;
                default:
                    CloseClientSocket(e, forceClose: true);
                    break;
            }
        }
        catch (Exception ex)
        {
#if !DISABLELOG
                Log.WriteDateTimeStamp(DateTime.UtcNow);
                Log.Write("OnIOCompleted exception: "u8);
#pragma warning disable LOG_ALLOCATES
                Log.WriteLine(ex);
#pragma warning restore LOG_ALLOCATES
#endif
            CloseClientSocket(e);
        }
    }
    private void CloseClientSocket(SocketAsyncEventArgs e, bool forceClose = false)
    {
        if (e.UserToken is not ConnectionState state)
        {
            // This can happen if an error occurs on an accept SAEA which has no UserToken.
            // In that case, the socket is in e.AcceptSocket.
            if (e.AcceptSocket is not null)
            {
                _socketPool.Return(e.AcceptSocket);
                e.AcceptSocket = null;
            }
            return;
        }

        // Atomically check and set the closing flag. If another thread wins the race, we exit.
        if (!state.TryMarkAsClosing())
        {
            return;
        }

        // This thread has now acquired the exclusive right to close this connection.
        var clientSocket = state.ClientSocket;

        // Although we won the race, the socket could theoretically be null if state management
        // was compromised prior to this call. This check ensures we don't proceed with a null socket.
        if (clientSocket is null)
        {
            // The state is inconsistent. Clean up the SAEA and State objects.
            _connectionStatePool.Return(state);
            e.UserToken = null;
            _argsPool.Return(e);
            return;
        }

        if (forceClose)
        {
            clientSocket.Close();
            // Since we are not doing a graceful disconnect, we must manually clean up resources.
            // The state object and SAEA are now free.
            _connectionStatePool.Return(state);
            e.UserToken = null;
            _argsPool.Return(e);
            return;
        }

        // Standard path: attempt a graceful disconnect for reuse.
        e.DisconnectReuseSocket = true;
        if (!clientSocket.DisconnectAsync(e))
        {
            // Synchronous completion. We must manually process it.
            // ProcessDisconnect will handle the cleanup of 'e' and 'state'.
            ProcessDisconnect(e);
        }
        // Asynchronous completion: OnIOCompleted -> ProcessDisconnect will handle cleanup.
    }


    public void Dispose()
    {
        _cts.Cancel();
        _listenSocket.Close();
        _argsPool.Dispose();
        _socketPool.Dispose();
        _cts.Dispose();
    }
}
internal sealed class ConnectionState
{
    private int _isClosing; // 0 = open, 1 = closing
    private IMemoryOwner<byte>? _bufferOwner;

    /// <summary>
    /// Atomically marks this connection state as closing.
    /// </summary
    /// <returns>True if the state was successfully transitioned from open to closing; false if it was already closing.</returns>
    public bool TryMarkAsClosing()
    {
        // Atomically set _isClosing to 1. If it was already 1, return false.
        return Interlocked.CompareExchange(ref _isClosing, 1, 0) == 0;
    }

    public void RentMemory()
    {
        BytesReceived = 0;
        _bufferOwner = MemoryPool<byte>.Shared.Rent(Constants.SocketReceiveBufferSize); // Rent buffer
    }

    public void FreeMemory()
    {
        _bufferOwner?.Dispose();
        _bufferOwner = null; // Clear the reference to allow GC to collect it
    }

    /// <summary>
    /// Resets the state for reuse. Called when an object is retrieved from the pool.
    /// </summary>
    public void Reset()
    {
        FreeMemory();
        BytesReceived = 0;
        ClientSocket = null!;
        _isClosing = 0; // Ensure the closing flag is reset for the next connection.
    }

    public Socket ClientSocket = null!;
    public Memory<byte> ReceiveBuffer => _bufferOwner!.Memory;
    public int BytesReceived;
}