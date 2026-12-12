using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Tedd.RaWe.Server;
internal static class ServerHeaders
{
    public static readonly byte[] OverloadedResponse = "HTTP/1.1 503 Service Unavailable\r\nContent-Type: text/plain\r\nRetry-After: 60\r\n\r\nServer is overloaded, please try again later.\r\n"u8.ToArray();
    public static readonly byte[] TooMuchDataResponse = "HTTP/1.1 413 Content Too Large\r\nContent-Type: text/plain\r\nRetry-After: 60\r\n\r\nClient sent too much data.\r\n"u8.ToArray();
    public static readonly byte[] BadRequestResponse = "HTTP/1.1 400 Bad Request\r\nContent-Type: text/plain\r\n\r\nBad request.\r\n"u8.ToArray();
    public static readonly byte[] InternalServerErrorResponse = "HTTP/1.1 500 Internal Server Error\r\nContent-Type: text/plain\r\n\r\nInternal server circuit error.\r\n"u8.ToArray();
    public static readonly byte[] PongResponse = "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n\r\nPONG.\r\n"u8.ToArray();

    public static readonly int i32GET_ = BinaryPrimitives.ReadInt32LittleEndian("GET "u8);
    public static readonly int i32POST = BinaryPrimitives.ReadInt32LittleEndian("POST"u8);
}
