using Microsoft.Extensions.ObjectPool;

using System.Net.Sockets;

namespace Tedd.RaWe.Server.ObjectPools;

/// <summary>
/// A specialized, encapsulated object pool for System.Net.Sockets.Socket instances.
/// This class acts as a facade, simplifying the use of DefaultObjectPool by
/// internally managing the required SocketPooledObjectPolicy.
/// </summary>
public sealed class SocketPool : IDisposable
{
    private readonly DefaultObjectPool<Socket> _pool;

    ///// <summary>
    ///// Initializes a new instance of the SocketPool class with a default policy.
    ///// </summary>
    ///// <param name="maximumRetained">The maximum number of objects to retain in the pool.</param>
    //public SocketPool(int maximumRetained = 100)
    //{
    //    // The policy is an implementation detail, hidden from the consumer.
    //    var policy = new SocketPooledObjectPolicy();
    //    _pool = new DefaultObjectPool<Socket>(policy, maximumRetained);
    //}

    /// <summary>
    /// Initializes a new instance of the SocketPool class with a specific socket configuration.
    /// </summary>
    /// <param name="addressFamily">The address family for the sockets.</param>
    /// <param name="socketType">The socket type.</param>
    /// <param name="protocolType">The protocol type.</param>
    /// <param name="maximumRetained">The maximum number of objects to retain in the pool.</param>
    public SocketPool(
        AddressFamily addressFamily = AddressFamily.InterNetworkV6,
        SocketType socketType = SocketType.Stream,
        ProtocolType protocolType = ProtocolType.Tcp,
        int maximumRetained = 100)
    {
        // This constructor still hides the policy, but allows configuration.
        var policy = new SocketPooledObjectPolicy(addressFamily, socketType, protocolType);
        _pool = new DefaultObjectPool<Socket>(policy, maximumRetained);
    }

    /// <summary>
    /// Retrieves a Socket from the pool.
    /// </summary>
    /// <returns>A Socket instance.</returns>
    public Socket Get()
    {
        return _pool.Get();
    }

    /// <summary>
    /// Returns a Socket to the pool.
    /// </summary>
    /// <param name="socket">The Socket to return.</param>
    public void Return(Socket socket)
    {
        _pool.Return(socket);
    }

    /// <summary>
    /// Disposes of the resources used by the pool.
    /// Note: DefaultObjectPool does not implement IDisposable. If the pooled
    /// objects themselves were IDisposable and the policy handled their disposal,
    /// you might add more complex logic here. In this simplified facade,
    /// we primarily rely on GC for the pool object itself.
    /// </summary>
    public void Dispose()
    {
        // DefaultObjectPool<T> itself doesn't implement IDisposable.
        // If the policy or the objects it creates needed explicit cleanup
        // when the pool is destroyed, you would handle that here.
        // For this scenario, letting the pool be garbage collected is sufficient.
    }
}