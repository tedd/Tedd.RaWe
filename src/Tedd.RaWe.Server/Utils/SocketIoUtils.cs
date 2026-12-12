//using System.Net.Sockets;

//using Tedd.RaWe.Server;
//using Tedd.ZeroAllocationLogger;

///// <summary>
///// Provides high-performance, exception-averse utility methods for socket I/O operations.
///// These methods use polling to check the socket's state before an operation,
///// avoiding exceptions for predictable network conditions.
///// </summary>
//public static class SocketIoUtils
//{
//    /// <summary>
//    /// Safely accepts an incoming connection request without throwing an exception if the listener is closed.
//    /// </summary>
//    /// <param name="listener">The listening socket to accept a connection from.</param>
//    /// <param name="cancellationToken">A cancellation token to observe for cancellation requests.</param>
//    /// <returns>
//    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous operation.
//    /// The task result contains the accepted <see cref="Socket"/> for the new connection,
//    /// or <c>null</c> if the operation was cancelled or the listener socket was closed or disposed.
//    /// </returns>
//    public static async ValueTask<Socket?> SafeAcceptAsync(Socket listener, Socket clientSocket, CancellationToken cancellationToken)
//    {
//        try
//        {
//            // The parameterless overload returns a new socket for the accepted connection.
//            // This is the most common and robust pattern for modern async servers.
//            return await listener.AcceptAsync(clientSocket, cancellationToken).ConfigureAwait(false);
//        }
//        catch (SocketException ex)
//        {
//            // This can happen if the listener socket is closed while an accept operation is pending.
//            using (await Log.AcquireScopedLockAsync(cancellationToken))
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.Write(" A socket exception occurred during accept, likely from a closed listener: "u8);
//                Log.WriteLine((int)ex.SocketErrorCode);
//            }


//            return null;
//        }
//        catch (ObjectDisposedException)
//        {
//            // This occurs if the listener socket was disposed of.
//            return null;
//        }
//    }

//    /// <summary>
//    /// Asynchronously receives data from a connected socket without throwing an exception for common,
//    /// non-error conditions like a graceful peer shutdown.
//    /// </summary>
//    /// <param name="socket">The connected socket to receive data from. Must be non-blocking.</param>
//    /// <param name="buffer">The memory region to store the received data.</param>
//    /// <param name="cancellationToken">A cancellation token to observe for cancellation requests.</param>
//    /// <returns>
//    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous operation.
//    /// The task result contains the number of bytes read into the buffer.
//    /// A result of <c>0</c> indicates that the remote peer has gracefully closed the connection,
//    ///  or the socket is not currently ready for a read operation.
//    /// The caller should treat a <c>0</c> return as a signal to close the connection.
//    /// </returns>
//    public static async ValueTask<int> SafeReceiveAsync(int clientId, Socket socket, Memory<byte> buffer, CancellationToken cancellationToken)
//    {
//        // A zero-timeout poll provides an instantaneous status check.
//        if (!socket.Poll(Constants.SocketPollMicroseconds, SelectMode.SelectRead))
//        {
//            // The socket is not in a readable state (no data available, not closed).
//            return 0;
//        }

//        // At this point, Poll returning true means one of two things:
//        // 1. Data is available to be read.
//        // 2. The connection has been gracefully closed by the remote peer.
//        // We differentiate by checking the Available property.
//        if (socket.Available == 0)
//        {
//            // A readable socket with 0 bytes available is the definitive,
//            // non-exceptional signal for a graceful shutdown.
//            return -1;
//        }

//        // The socket is readable and has data. Proceed with the receive operation.
//        // This is the "hot path" and is now protected from the most common SocketExceptions.
//        try
//        {
//            return await socket.ReceiveAsync(buffer, SocketFlags.None, cancellationToken).ConfigureAwait(false);
//        }
//        catch (SocketException ex)
//        {
//            // This catch block is for truly exceptional conditions, not predictable state changes.
//            // For example, an abrupt connection reset (RST) rather than a graceful close (FIN).
//            // In a high-performance server, you might log this specific error code and close the socket.
//            using (await Log.AcquireScopedLockAsync(cancellationToken))
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.Write("Slot "u8);
//                Log.Write(clientId);
//                Log.Write(": An unexpected socket exception occurred during receive: "u8);
//                Log.WriteLine((int)ex.SocketErrorCode);
//            }
//            return -1; // Signal to the caller to close the connection.
//        }
//    }

//    /// <summary>
//    /// Asynchronously sends data to a connected socket without throwing an exception if the socket
//    /// is not immediately writable.
//    /// </summary>
//    /// <param name="socket">The connected socket to send data to. Must be non-blocking.</param>
//    /// <param name="data">The memory region containing the data to be sent.</param>
//    /// <param name="cancellationToken">A cancellation token to observe for cancellation requests.</param>
//    /// <returns>
//    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous operation.
//    /// The task result is <c>true</c> if the send operation was successfully initiated;
//    /// otherwise, <c>false</c> if the socket was not in a writable state (e.g., its send buffer is full).
//    /// </returns>
//    public static async ValueTask<bool> SafeSendAsync(int clientId, Socket socket, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
//    {
//        // A zero-timeout poll checks if the socket is immediately writable.
//        if (!socket.Poll(Constants.SocketPollMicroseconds, SelectMode.SelectWrite))
//        {
//            // The socket is not currently writable. This can happen due to TCP flow control
//            // if the remote peer's receive buffer is full. For short-lived, high-volume
//            // requests, waiting is often not desirable.
//            return false;
//        }

//        // The socket reports it is ready to accept data.
//        try
//        {
//            int bytesSent = await socket.SendAsync(data, SocketFlags.None, cancellationToken).ConfigureAwait(false);

//            // A successful send should send all the data unless the buffer was full, which the poll should prevent.
//            // You could add a check here (bytesSent == data.Length) for extra robustness if needed.
//            return bytesSent > 0;
//        }
//        catch (SocketException ex)
//        {
//            // Catches rare, unexpected errors, such as a connection being hard-terminated
//            // (e.g., by an ICMP message) between the Poll and the SendAsync call.
//            using (await Log.AcquireScopedLockAsync(cancellationToken))
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.Write("Slot "u8);
//                Log.Write(clientId);
//                Log.Write(": An unexpected socket exception occurred during send: "u8);
//                Log.WriteLine((int)ex.SocketErrorCode);
//            }
//            return false;
//        }
//    }
//    /// <summary>
//    /// Asynchronously and gracefully shuts down a socket connection, preparing it for reuse.
//    /// This method will not throw exceptions for common conditions like the socket already being closed.
//    /// </summary>
//    /// <param name="socket">The socket to shut down.</param>
//    /// <param name="cancellationToken">A cancellation token to observe for cancellation requests.</param>
//    /// <returns>
//    /// A <see cref="ValueTask{TResult}"/> representing the asynchronous operation.
//    /// The task result is <c>true</c> if the socket is successfully shutdown or was already disconnected;
//    /// otherwise, <c>false</c> if a non-terminal error occurred.
//    /// </returns>
//    public static async ValueTask<bool> SafeShutdownAsync(int clientId, Socket socket, CancellationToken cancellationToken)
//    {
//        // If the socket doesn't report being connected, the desired state is already met.
//        if (!socket.Connected)
//        {
//            return true;
//        }

//        try
//        {
//            // Signals that no more data will be sent or received, initiating the graceful TCP shutdown sequence (FIN).
//            socket.Shutdown(SocketShutdown.Both);

//            // Disconnects the socket and releases resources, allowing it to be reused later.
//            await socket.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);

//            return true;
//        }
//        catch (SocketException ex)
//        {
//            // This exception can occur if the socket is already closed or in an invalid state.
//            // For a "safe" shutdown, we handle this gracefully instead of throwing.
//            using (await Log.AcquireScopedLockAsync(cancellationToken))
//            {
//                Log.WriteDateTimeStamp(DateTime.UtcNow);
//                Log.Write("Slot "u8);
//                Log.Write(clientId);
//                Log.Write(": An unexpected socket exception occurred during  shutdown, which is being handled gracefull (socket will not be reused): "u8);
//                Log.WriteLine((int)ex.SocketErrorCode);
//            }
//            socket.Dispose();
//            return false;
//        }
//        catch (ObjectDisposedException)
//        {
//            // The socket has already been disposed. In this state, it is effectively "shutdown".
//            return false;
//        }
//    }
//}
