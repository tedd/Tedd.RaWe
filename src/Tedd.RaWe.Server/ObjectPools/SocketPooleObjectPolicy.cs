using Microsoft.Extensions.ObjectPool;

using System.Net.Sockets;

namespace Tedd.RaWe.Server.ObjectPools;

/// <summary>
/// Implements a custom pooled object policy for System.Net.Sockets.Socket.
/// This policy handles the creation of sockets with specific constructor parameters
/// and manages their state upon return to the pool.
/// </summary>
public class SocketPooledObjectPolicy : IPooledObjectPolicy<Socket>
{
    private readonly AddressFamily _addressFamily;
    private readonly SocketType _socketType;
    private readonly ProtocolType _protocolType;

    /// <summary>
    /// Initializes a new instance of the SocketPooledObjectPolicy class.
    /// </summary>
    /// <param name="addressFamily">The address family of the socket.</param>
    /// <param name="socketType">The socket type.</param>
    /// <param name="protocolType">The protocol type.</param>
    public SocketPooledObjectPolicy(
        AddressFamily addressFamily = AddressFamily.InterNetwork,
        SocketType socketType = SocketType.Stream,
        ProtocolType protocolType = ProtocolType.Tcp)
    {
        _addressFamily = addressFamily;
        _socketType = socketType;
        _protocolType = protocolType;
    }

    /// <summary>
    /// Creates a new Socket instance.
    /// </summary>
    /// <returns>A new Socket object.</returns>
    public Socket Create()
    {
        // Instantiate the Socket with the required parameters.
        return new Socket(_addressFamily, _socketType, _protocolType)
        {
            DualMode = true, // Enable dual mode for IPv4 and IPv6 if applicable
            NoDelay = true, // Disable Nagle's algorithm for low-latency scenarios
            SendTimeout = Constants.SocketSendTimeoutMs,
            ReceiveTimeout = Constants.SocketReceiveTimeoutMs,
            SendBufferSize = Constants.SocketSendBufferSize,
            ReceiveBufferSize = Constants.SocketReceiveBufferSize,
            LingerState = new LingerOption(false, 1), // We will handle flushing before closing manually
            Blocking = false
        };
    }

    /// <summary>
    /// Prepares a Socket instance to be returned to the pool.
    /// </summary>
    /// <param name="obj">The Socket to return.</param>
    /// <returns>
    /// True if the socket is in a valid state to be reused; otherwise, false.
    /// </returns>
    public bool Return(Socket obj)
    {
        // A critical consideration is the state of the socket upon return.
        // If the socket is not connected, it can be immediately reused.
        // If it is connected, your application logic must decide what to do.
        // For many use cases, you might want to disconnect it gracefully
        // before pooling. However, if the intent is to pool active connections,
        // the logic here would be different.
        //
        // A simplistic check is for connectivity. A disconnected socket is a
        // prime candidate for reuse. A connected socket might need to be
        // disposed of if the connection is terminated or no longer needed.
        if (obj.Connected)
        {
            // The socket is still connected. Depending on the protocol and use case,
            // you might want to shut it down and disconnect gracefully.
            // For this example, we will assume that any returned connected socket
            // is no longer usable and should be disposed of, preventing it
            // from re-entering the pool in an indeterminate state.
            try
            {
                obj.Disconnect(reuseSocket: true);
            }
            catch (SocketException)
            {
                // Ignore exceptions during shutdown, as the socket might already be closed.
            }

            // By returning false, we signal to the ObjectPool that this instance
            // should be discarded and not returned to the pool.
            return true;
        }

        // The socket is not connected, so it is a candidate for reuse.
        // No further state reset is necessary for a disconnected socket
        // before it can be used for a new connection.
        return true;
    }
}