using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

if (args.Length != 2) throw new ArgumentException("Supply RaWe and Kestrel host DLL paths.");
string directory = Path.Combine(Path.GetTempPath(), "Tedd.DotNetLab");
Directory.CreateDirectory(directory);
string mutex = Path.Combine(directory, "measurement.lock");
Console.WriteLine("pair,server,depth,requests,rps");
for (int pair = 1; pair <= 6; pair++)
{
    if (pair > 1) await Task.Delay(750);
    using var lease = await AcquireAsync(mutex);
    foreach (int index in new[] { pair % 2, 1 - pair % 2 })
    {
        bool raw = index == 0;
        var info = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Path.GetFullPath(args[index]), raw ? "127.0.0.1:0" : "0" },
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        };
        using var host = Process.Start(info)!;
        try
        {
            string line = await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15))
                ?? throw new IOException("Host exited before binding.");
            int port = raw ? IPEndPoint.Parse(line.Split(' ')[^1]).Port : new Uri(line).Port;
            foreach (int depth in new[] { 1, 16 })
            {
                await MeasureAsync(port, depth, 1);
                var result = await MeasureAsync(port, depth, 3);
                Console.WriteLine($"{pair},{(raw ? "RaWe" : "Kestrel")},{depth},{result.Count},{result.Rate:F0}");
            }
        }
        finally
        {
            if (!host.HasExited) host.Kill();
            await host.WaitForExitAsync();
        }
    }
}

static async Task<FileStream> AcquireAsync(string path)
{
    while (true)
    {
        try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33 or 11) { await Task.Delay(250); }
    }
}

static async Task<(long Count, double Rate)> MeasureAsync(int port, int depth, int seconds)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 10));
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int connected = 0;
    var timer = new Stopwatch();
    const int clients = 32;
    string data = new('x', 256);
    string[] requests = [
        "GET /ping?i=1 HTTP/1.1\r\nHost: localhost\r\n\r\n",
        "POST /echo HTTP/1.1\r\nHost: localhost\r\nContent-Length: 256\r\n\r\n" + data,
        "GET /health HTTP/1.1\r\nHost: localhost\r\n\r\n",
        "GET /missing HTTP/1.1\r\nHost: localhost\r\n\r\n"
    ];
    byte[][] bodies = ["PONG"u8.ToArray(), Encoding.ASCII.GetBytes(data), "OK"u8.ToArray(), []];
    var lengths = bodies.Select(b => Encoding.ASCII.GetBytes($"\r\nContent-Length: {b.Length}\r\n")).ToArray();
    var batches = Enumerable.Range(0, 4).Select(i => Encoding.ASCII.GetBytes(string.Concat(
        Enumerable.Range(0, depth).Select(j => requests[(i + j) % 4])))).ToArray();
    long[] counts = await Task.WhenAll(Enumerable.Range(0, clients).Select(Worker));
    return (counts.Sum(), counts.Sum() / timer.Elapsed.TotalSeconds);

    async Task<long> Worker(int id)
    {
        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, port, deadline.Token);
        var stream = tcp.GetStream();
        byte[] buffer = new byte[8192];
        if (Interlocked.Increment(ref connected) == clients)
        {
            timer.Start();
            start.SetResult();
        }
        await start.Task.WaitAsync(deadline.Token);
        long count = 0;
        while (timer.Elapsed.TotalSeconds < seconds)
        {
            int first = (int)((id + count) % 4);
            await stream.WriteAsync(batches[first], deadline.Token);
            int offset = 0, end = 0;
            for (int j = 0; j < depth; j++)
            {
                int route = (first + j) % 4;
                byte[] expected = bodies[route];
                int header;
                while ((header = buffer.AsSpan(offset, end - offset).IndexOf("\r\n\r\n"u8)) < 0 ||
                       end - offset < header + 4 + expected.Length)
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(end), deadline.Token);
                    if (n == 0) throw new IOException("Missing or oversized response");
                    end += n;
                }
                var fields = buffer.AsSpan(offset, header + 2);
                if (!fields.StartsWith(route == 3 ? "HTTP/1.1 404 "u8 : "HTTP/1.1 200 "u8) ||
                    fields.IndexOf(lengths[route]) < 0 ||
                    !buffer.AsSpan(offset + header + 4, expected.Length).SequenceEqual(expected))
                    throw new InvalidDataException(Encoding.ASCII.GetString(fields));
                offset += header + 4 + expected.Length;
            }
            if (offset != end) throw new InvalidDataException("Unexpected data after batch");
            count += depth;
        }
        return count;
    }
}
