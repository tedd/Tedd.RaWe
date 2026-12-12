using Microsoft.Extensions.ObjectPool;

using System;
using System.Collections.Concurrent;
using System.Net.Sockets;

namespace Tedd.RaWe.Server.ObjectPools;

/// <summary>
/// A specialized, high-performance object pool for SocketAsyncEventArgs instances.
/// This class acts as a facade, providing a simplified API while internally using a
/// robust, disposable-aware pooling mechanism to prevent resource leaks.
/// </summary>
public sealed class SocketAsyncEventArgsPool : IDisposable
{
    // The internal pool that correctly handles IDisposable objects.
    // NOTE: This assumes an implementation like 'DisposableObjectPool<T>' is used.
    // For this example, we'll use a conceptual 'IObjectPool<T>' interface
    // that captures the necessary functionality.
    private readonly DisposableObjectPool<SocketAsyncEventArgs> _pool;

    /// <summary>
    /// Initializes a new instance of the SocketAsyncEventArgsPool class.
    /// </summary>
    /// <param name="maximumRetained">The maximum number of objects to retain in the pool.</param>
    public SocketAsyncEventArgsPool(EventHandler<SocketAsyncEventArgs> completionHandler, int maximumRetained = 1024)
    {
        var policy = new SocketAsyncEventArgsPooledObjectPolicy(completionHandler);
        _pool = new(policy, maximumRetained);
    }

    /// <summary>
    /// Retrieves a SocketAsyncEventArgs instance from the pool.
    /// </summary>
    /// <returns>A clean SocketAsyncEventArgs instance ready for use.</returns>
    public SocketAsyncEventArgs Get()
    {
        return _pool.Get();
    }

    /// <summary>
    /// Returns a SocketAsyncEventArgs instance to the pool.
    /// </summary>
    /// <remarks>
    /// The consumer MUST unregister any event handlers (e.g., from the 'Completed' event)
    /// before returning the object to the pool to prevent memory leaks.
    /// </remarks>
    /// <param name="args">The instance to return to the pool.</param>
    public void Return(SocketAsyncEventArgs args)
    {
        _pool.Return(args);
    }

    /// <summary>
    /// Disposes of the pool and all retained SocketAsyncEventArgs instances.
    /// After disposal, the pool cannot be used.
    /// </summary>
    public void Dispose()
    {
        _pool.Dispose();
    }
}