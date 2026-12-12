using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Tedd.RaWe.Server;
internal static class Constants
{
    public static readonly int SocketAcceptThreads = Environment.ProcessorCount;
    public const int CacheLineSize = 64; // Cache line size in bytes, typically 64 bytes on modern CPUs.
    public const int MaxSimultaneousClients = 1024; // Maximum number of simultaneous connections the server can handle.
    public const int SocketPoolWarmup = 1024; // H ow many sockets to warm up in the pool at startup.
    public const int MaxRequestSize = 1024 * 1024;
    public const int MaxPendingConnections = 40960; // Maximum number of pending connections in the listen queue.

    public const int SocketSendTimeoutMs = 500; // Timeout for sending data over sockets in milliseconds. (0=infinite, 1-499 = 500)
    public const int SocketReceiveTimeoutMs = 500; // Timeout for receiving data over sockets in milliseconds. (0=infinite, 1-499 = 500)
    public const int SocketSendBufferSize = 65536; // Send buffer size for sockets in bytes. (64 KB)
    public const int SocketReceiveBufferSize = 512; // Receive buffer size for sockets in bytes. (64 KB)
    //public const int SocketSendBufferSize = 8192; // Send buffer size for sockets in bytes.
    //public const int SocketReceiveBufferSize = 8192; // Receive buffer size for sockets in bytes.

}
