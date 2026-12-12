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
    private readonly DisposableObjectPool<Socket> _pool;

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
        if (maximumRetained <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumRetained), "Maximum retained must be a positive integer.");

        // This constructor still hides the policy, but allows configuration.
        var policy = new SocketPooledObjectPolicy(addressFamily, socketType, protocolType);
        _pool = new(policy, maximumRetained);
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
    /// </summary>
    public void Dispose()
    {
        _pool.Dispose();
    }
}