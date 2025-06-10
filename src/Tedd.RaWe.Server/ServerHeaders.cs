using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Tedd.RaWe.Server;
internal static class ServerHeaders
{
    public static readonly Memory<byte> OverloadedResponse = new("HTTP/1.1 503 Service Unavailable\r\nContent-Type: text/plain\r\nRetry-After: 60\r\n\r\nServer is overloaded, please try again later.\r\n"u8.ToArray());
    public static readonly Memory<byte> TooMuchDataResponse = new("HTTP/1.1 500 Too much data\r\nContent-Type: text/plain\r\nRetry-After: 60\r\n\r\nClient sent too much data.\r\n"u8.ToArray());
    public static readonly Memory<byte> BadRequestResponse = new("HTTP/1.1 400 Bad Request\r\nContent-Type: text/plain\r\n\r\nBad request.\r\n"u8.ToArray());
    public static readonly Memory<byte> PongResponse = new("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n\r\nPONG.\r\n"u8.ToArray());
    // Int32 of string "GET " (with space at the end) in UTF-8 encoding, which is 0x47 0x45 0x54 0x20 in hex.
    public static readonly int i32GET_ = 0x20544547;
    // Int32 of string "POST" in UTF-8 encoding, which is 0x50 0x4F 0x53 0x54 in hex.
    public static readonly int i32POST = 0x54534F50;
}
