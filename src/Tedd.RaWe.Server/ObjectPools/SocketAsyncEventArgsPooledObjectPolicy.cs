using Microsoft.Extensions.ObjectPool;

using System.Net.Sockets;

namespace Tedd.RaWe.Server.ObjectPools;

/// <summary>
/// Defines the policy for creating and resetting SocketAsyncEventArgs instances
/// for the object pool.
/// </summary>
public sealed class SocketAsyncEventArgsPooledObjectPolicy : IPooledObjectPolicy<SocketAsyncEventArgs>
{
    // The permanent event handler that will be subscribed to every new ConnectionState's Saea.
    private readonly EventHandler<SocketAsyncEventArgs> _completionHandler;

    /// <summary>
    /// Initializes a new instance of the ConnectionStatePolicy.
    /// </summary>
    /// <param name="completionHandler">
    /// The event handler to be permanently subscribed to the Saea.Completed event.
    /// CRITICAL: This should be a static method or a method on a singleton to avoid memory leaks.
    /// </param>
    public SocketAsyncEventArgsPooledObjectPolicy(EventHandler<SocketAsyncEventArgs> completionHandler)
    {
        _completionHandler = completionHandler ?? throw new ArgumentNullException(nameof(completionHandler));
    }
    /// <summary>
    /// Creates a new SocketAsyncEventArgs instance for the pool.
    /// </summary>
    /// <returns>A new, configured SocketAsyncEventArgs object.</returns>
    public SocketAsyncEventArgs Create()
    {
        // Pre-configure the object for optimal reuse.
        var sae = new SocketAsyncEventArgs
        {
            // Enabling socket reuse after a disconnect is a common performance optimization.
            DisconnectReuseSocket = true
        };
        sae.Completed += _completionHandler;
        return sae;
    }

    /// <summary>
    /// Resets a SocketAsyncEventArgs instance to a default state before it is
    /// returned to the pool, making it ready for the next operation.
    /// </summary>
    /// <param name="obj">The object to reset.</param>
    /// <returns>True, indicating the object is suitable for reuse.</returns>
    public bool Return(SocketAsyncEventArgs obj)
    {
        // Reset the state to prevent data from a previous operation from
        // affecting the next one.
        //obj.AcceptSocket = null;
        obj.BufferList = null;
        obj.RemoteEndPoint = null;
        obj.UserToken = null;
        obj.SocketError = SocketError.Success;

        // The consumer of the pool is responsible for unregistering from the 'Completed'
        // event handler before returning the object. This policy cannot enforce that contract.

        // Release any buffer reference held by the object.
        if (obj.Buffer != null)
        {
            obj.SetBuffer(null, 0, 0);
        }

        return true;
    }
}