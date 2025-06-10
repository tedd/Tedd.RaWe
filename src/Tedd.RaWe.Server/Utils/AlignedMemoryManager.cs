using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RaWe.Server.Utils;

/// <summary>
/// Manages a block of unmanaged memory with a specified alignment for a single
/// instance of an unmanaged struct type T.
/// This class is intended for high-performance scenarios where memory alignment,
/// such as cache line alignment, is critical to prevent issues like false sharing.
/// </summary>
/// <typeparam name="T">The type of the struct. Must be an unmanaged type.</typeparam>
public unsafe class AlignedMemoryManager<T> : IDisposable where T : unmanaged
{
    /// <summary>
    /// A pointer to the starting address of the aligned, unmanaged memory block.
    /// </summary>
    private readonly T* _ptr;

    /// <summary>
    /// A flag to prevent redundant disposal.
    /// </summary>
    private bool _disposed = false;

    /// <summary>
    /// Provides a managed reference to the instance of T in unmanaged memory.
    /// This is the primary mechanism for safe interaction with the allocated struct.
    /// </summary>
    public ref T Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref *_ptr;
    }

    /// <summary>
    /// Allocates unmanaged memory for a single instance of type T, ensuring the
    /// memory address is aligned to the specified boundary.
    /// </summary>
    /// <param name="alignment">The alignment boundary, in bytes. Must be a power of two.
    /// Defaults to 64, a common L1 cache line size.</param>
    /// <exception cref="ArgumentException">Thrown if alignment is not a power of two.</exception>
    /// <exception cref="OutOfMemoryException">Thrown if the aligned allocation fails.</exception>
    public AlignedMemoryManager(nuint alignment = Constants.CacheLineSize)
    {
        // Precondition: The alignment value must be a power of two, as required by the underlying API.
        if (!BitOperations.IsPow2(alignment))
        {
            throw new ArgumentException("Alignment must be a power of two.", nameof(alignment));
        }

        // Allocate a block of memory of size T, aligned to the specified boundary.
        _ptr = (T*)NativeMemory.AlignedAlloc(
            byteCount: (nuint)sizeof(T),
            alignment: alignment);

        if (_ptr == null)
        {
            throw new OutOfMemoryException($"Failed to allocate {sizeof(T)} bytes with {alignment}-byte alignment.");
        }

        // It is prudent to initialize the allocated memory to a known state (zero).
        NativeMemory.Clear(_ptr, (nuint)sizeof(T));
    }

    /// <summary>
    /// Releases the unmanaged memory resource.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            if (_ptr != null)
            {
                // Free the unmanaged memory block.
                NativeMemory.AlignedFree(_ptr);
            }
            _disposed = true;
            // Suppress the finalizer call as we have now cleaned up deterministically.
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// Finalizer to act as a safeguard in case Dispose is not called by the consumer.
    /// This provides a non-deterministic cleanup of the unmanaged resource.
    /// </summary>
    ~AlignedMemoryManager()
    {
        Dispose();
    }
}