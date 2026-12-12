using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

using Tedd.RaWe.Server.Structs;

namespace Tedd.RaWe.Server;
internal unsafe class ClientDataPool : IDisposable
{
    private readonly int _maxSimultaneousConnections;
    private ClientConnectionData* _data;
    private readonly ConcurrentQueue<int> _freeIndices;

    public ClientDataPool(int maxSimultaneousConnections)
    {
        _maxSimultaneousConnections = maxSimultaneousConnections;
        nuint byteCount = (nuint)maxSimultaneousConnections * (nuint)sizeof(ClientConnectionData);

        // Allocate memory that is aligned to the cache line size.
        _data = (ClientConnectionData*)NativeMemory.AlignedAlloc(byteCount, Constants.CacheLineSize);

        if (_data == null)
            throw new OutOfMemoryException("Failed to allocate aligned memory for ClientDataPool.");

        // Set id for each ClientConnectionData to its index in the pool.
#pragma warning disable INTERNAL_ONLY
        for (int i = 0; i < maxSimultaneousConnections; i++)
            _data[i] = new(i);
#pragma warning restore INTERNAL_ONLY

        // Fill the queue with indices for free slots.
        _freeIndices = new(Enumerable.Range(0, maxSimultaneousConnections));
    }

    [Experimental("DANGEROUS_RACE_CONDITION")]
    public ref ClientConnectionData GetSpecific(int id)
    => ref _data[id];

    public ref ClientConnectionData Get()
    {
        if (!_freeIndices.TryDequeue(out int index))
            throw new InvalidOperationException("No free client data slots available (memory exhausted).");
        _data[index].Reset();
        return ref _data[index];
    }

    public void Return(ref ClientConnectionData clientConnectionData)
        => _freeIndices.Enqueue(clientConnectionData.Id);

    public void Return(int id)
        => Return(ref _data[id]);



    #region IDisposable
    private void ReleaseUnmanagedResources()
    {
        // Use AlignedFree for memory allocated with AlignedAlloc.
        NativeMemory.AlignedFree(_data);
        _data = null;
    }

    public void Dispose()
    {
        ReleaseUnmanagedResources();
        GC.SuppressFinalize(this);
    }

    ~ClientDataPool()
    {
        ReleaseUnmanagedResources();
    }
    #endregion
}