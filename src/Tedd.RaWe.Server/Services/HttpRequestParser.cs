using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace Tedd.RaWe.Server.Services;

internal struct RequestHead
{
    public int MethodLength, TargetLength, Length;
    public bool Chunked, Close, Continue;
}

internal static class HttpRequestParser
{
    internal const int MaxHeaders = 16384;
    internal const int MaxBody = 1048576;
    private static readonly SearchValues<byte> Token = SearchValues.Create(
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!#$%&'*+-.^_~|`"u8);
    private static readonly SearchValues<byte> Controls = SearchValues.Create(
        "\0\x01\x02\x03\x04\x05\x06\x07\x08\n\v\f\r\x0e\x0f\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1a\x1b\x1c\x1d\x1e\x1f\x7f"u8);

    // Input ends at the final field CRLF, excluding the empty line.
    internal static int Parse(ReadOnlySpan<byte> input, out RequestHead head)
    {
        head = default;
        int lineEnd = input.IndexOf("\r\n"u8);
        if (lineEnd < 0) return 400;
        var line = input[..lineEnd];
        int space = line.IndexOf((byte)' ');
        if (space <= 0 || line[..space].ContainsAnyExcept(Token) ||
            !line.EndsWith(" HTTP/1.1"u8) || line.Length <= space + 10) return 400;
        var target = line[(space + 1)..^9];
        if (target[0] != '/' || target.ContainsAnyExceptInRange((byte)'!', (byte)'~') ||
            target.Contains((byte)'#')) return 400;

        head.MethodLength = space;
        head.TargetLength = target.Length;
        bool host = false, length = false;
        input = input[(lineEnd + 2)..];
        while (!input.IsEmpty)
        {
            int end = input.IndexOf("\r\n"u8);
            if (end < 0) return 400;
            var field = input[..end];
            input = input[(end + 2)..];
            int colon = field.IndexOf((byte)':');
            if (colon <= 0 || field[..colon].ContainsAnyExcept(Token)) return 400;
            var name = field[..colon];
            var value = field[(colon + 1)..].Trim(" \t"u8);
            if (value.ContainsAny(Controls)) return 400;

            if (Ascii.EqualsIgnoreCase(name, "Host"u8))
            {
                if (host || value.IsEmpty || value.ContainsAny(" \t,/@\\?#"u8) || !Ascii.IsValid(value)) return 400;
                host = true;
            }
            else if (Ascii.EqualsIgnoreCase(name, "Content-Length"u8))
            {
                if (length || head.Chunked || value.IsEmpty ||
                    value.ContainsAnyExceptInRange((byte)'0', (byte)'9')) return 400;
                if (!Utf8Parser.TryParse(value, out head.Length, out int used) ||
                    used != value.Length || head.Length > MaxBody) return 413;
                length = true;
            }
            else if (Ascii.EqualsIgnoreCase(name, "Transfer-Encoding"u8))
            {
                if (length || head.Chunked || !Ascii.EqualsIgnoreCase(value, "chunked"u8)) return 400;
                head.Chunked = true;
            }
            else if (Ascii.EqualsIgnoreCase(name, "Connection"u8))
            {
                foreach (var part in value.Split((byte)','))
                    head.Close |= Ascii.EqualsIgnoreCase(value[part].Trim(" \t"u8), "close"u8);
            }
            else if (Ascii.EqualsIgnoreCase(name, "Expect"u8))
            {
                if (!Ascii.EqualsIgnoreCase(value, "100-continue"u8)) return 417;
                head.Continue = true;
            }
        }
        return host ? 0 : 400;
    }
}
