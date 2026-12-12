using Microsoft.Extensions.ObjectPool;

using System.Collections.Concurrent;

namespace Tedd.RaWe.Server;

public class DisposableObjectPool<T> where T : class, IDisposable
{
    private readonly IPooledObjectPolicy<T> _policy;
    private readonly ConcurrentBag<T> _items = new();
    private readonly int _maximumRetained;
    private volatile bool _disposed;

    public DisposableObjectPool(IPooledObjectPolicy<T> policy, int maximumRetained)
    {
        _policy = policy;
        _maximumRetained = maximumRetained;
    }

    public T Get()
    {
        if (_disposed) throw new ObjectDisposedException(GetType().Name);
        if (_items.TryTake(out var item)) return item;
        return _policy.Create();
    }

    public void Return(T obj)
    {
        if (_disposed)
        {
            obj.Dispose();
            return;
        }

        if (_policy.Return(obj) && _items.Count < _maximumRetained)
        {
            _items.Add(obj);
        }
        else
        {
            obj.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        while (_items.TryTake(out var item))
        {
            item.Dispose();
        }
    }
}