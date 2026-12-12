using Microsoft.Extensions.ObjectPool;
using Tedd.RaWe.Server.Services;

namespace Tedd.RaWe.Server.ObjectPools;

/// <summary>
/// Implements the lifecycle policy for PooledResource objects.
/// </summary>
internal sealed class ConnectionStatePolicy : IPooledObjectPolicy<ConnectionState>
{

    /// <summary>
    /// Called by the pool only when a new instance is needed.
    /// This is where you place your creation-time initialization logic.
    /// </summary>
    public ConnectionState Create()
    {
        return new ConnectionState();
    }

    /// <summary>
    /// Called when an instance is returned to the pool.
    /// This is where you reset the object's state for reuse.
    /// </summary>
    public bool Return(ConnectionState obj)
    {
        obj.Reset();
        return true; // Return true to indicate the object can be reused.
    }
}