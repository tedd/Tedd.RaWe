using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

if (args is ["--serve", "RaWe" or "Kestrel"])
{
    await HostedBenchmark.ServeAsync(args[1] == "RaWe");
    return;
}

bool hosted = args is ["--aspnetcore"];
Workload[] workloads = args switch
{
    ["--aspnetcore"] => [new("text", 32, 1), new("json", 32, 1)],
    [_, _] => [new("small", 32, 1), new("small", 32, 16)],
    [_, _, "--api"] => [new("api", 32, 1)],
    [_, _, "--realistic"] => [new("api", 32, 1), new("api", 32, 8), new("upload", 8, 1)],
    _ => throw new ArgumentException("Use --aspnetcore or supply RaWe and Kestrel host DLL paths and optionally --api or --realistic.")
};
bool includeWorkload = hosted || args.Length == 3;
string directory = Path.Combine(Environment.GetEnvironmentVariable("TEMP") ?? Path.GetTempPath(), "Tedd.DotNetLab");
Directory.CreateDirectory(directory);
string mutex = Path.Combine(directory, "measurement.lock");
Console.WriteLine(includeWorkload
    ? "pair,server,workload,clients,depth,requests,rps"
    : "pair,server,depth,requests,rps");
for (int pair = 1; pair <= 6; pair++)
{
    if (pair > 1) await Task.Delay(750);
    using var lease = await AcquireAsync(mutex);
    foreach (int index in new[] { pair % 2, 1 - pair % 2 })
    {
        bool rawe = index == 0;
        string name = rawe ? "RaWe" : "Kestrel";
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        };
        if (hosted)
        {
            info.ArgumentList.Add(typeof(HostedBenchmark).Assembly.Location);
            info.ArgumentList.Add("--serve");
            info.ArgumentList.Add(name);
        }
        else
        {
            info.ArgumentList.Add(Path.GetFullPath(args[index]));
            info.ArgumentList.Add(rawe ? "127.0.0.1:0" : "0");
        }
        using var host = Process.Start(info)!;
        try
        {
            string line = await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15))
                ?? throw new IOException("Host exited before binding.");
            int port = rawe && !hosted ? IPEndPoint.Parse(line.Split(' ')[^1]).Port : new Uri(line).Port;
            foreach (var workload in workloads)
            {
                (long Count, double Rate) result;
                if (hosted)
                {
                    result = await HostedBenchmark.MeasureAsync(port, workload.Name, workload.Clients);
                }
                else
                {
                    await MeasureAsync(port, workload, includeWorkload ? 2 : 1);
                    result = await MeasureAsync(port, workload, includeWorkload ? 5 : 3);
                }
                string details = includeWorkload ? $",{workload.Name},{workload.Clients}" : "";
                Console.WriteLine(FormattableString.Invariant($"{pair},{name}{details},{workload.Depth},{result.Count},{result.Rate:F0}"));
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

static async Task<(long Count, double Rate)> MeasureAsync(int port, Workload workload, int seconds)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 10));
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int connected = 0;
    var timer = new Stopwatch();
    var (name, clients, depth) = workload;
    string data = name == "small" ? new('x', 256) : new string('a', 4096);
    string headers = "Host: localhost\r\n";
    if (name != "small")
        headers += "User-Agent: RaWeBench/1.0\r\nAccept: application/json, */*\r\n" +
            "Accept-Encoding: gzip, br\r\nAccept-Language: en-US,en;q=0.8\r\n" +
            "X-Request-ID: 12345678-90ab-4cde-8000-0123456789ab\r\n" +
            $"Cookie: session={new string('s', 256)}\r\n";
    string[] requests = [
        $"GET /ping?i=1 HTTP/1.1\r\n{headers}\r\n",
        $"POST /echo HTTP/1.1\r\n{headers}Content-Length: {data.Length}\r\n\r\n{data}",
        $"GET /health HTTP/1.1\r\n{headers}\r\n",
        $"GET /missing HTTP/1.1\r\n{headers}\r\n"
    ];
    byte[][] bodies = ["PONG"u8.ToArray(), Encoding.ASCII.GetBytes(data), "OK"u8.ToArray(), []];
    if (name == "upload")
    {
        string[] chunks = Enumerable.Range(0, 16).Select(i => new string((char)('A' + i), 4096)).ToArray();
        string post = $"POST /echo HTTP/1.1\r\n{headers}Content-Type: application/octet-stream\r\n";
        string fixedBody = string.Concat(chunks);
        string chunked = string.Concat(chunks.Reverse().Select(c => $"1000\r\n{c}\r\n"));
        requests = [post + "Content-Length: 65536\r\n\r\n" + fixedBody,
            post + "Transfer-Encoding: chunked\r\n\r\n" + chunked + "0\r\n\r\n"];
        bodies = [Encoding.ASCII.GetBytes(fixedBody), Encoding.ASCII.GetBytes(string.Concat(chunks.Reverse()))];
    }
    var lengths = bodies.Select(b => Encoding.ASCII.GetBytes($"\r\nContent-Length: {b.Length}\r\n")).ToArray();
    var batches = Enumerable.Range(0, requests.Length).Select(i => Encoding.ASCII.GetBytes(string.Concat(
        Enumerable.Range(0, depth).Select(j => requests[(i + j) % requests.Length])))).ToArray();
    long[] counts = await Task.WhenAll(Enumerable.Range(0, clients).Select(Worker));
    return (counts.Sum(), counts.Sum() / timer.Elapsed.TotalSeconds);

    async Task<long> Worker(int id)
    {
        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, port, deadline.Token);
        var stream = tcp.GetStream();
        byte[] buffer = new byte[depth * (1024 + bodies.Max(b => b.Length))];
        if (Interlocked.Increment(ref connected) == clients)
        {
            timer.Start();
            start.SetResult();
        }
        await start.Task.WaitAsync(deadline.Token);
        long count = 0;
        while (timer.Elapsed.TotalSeconds < seconds)
        {
            int first = (int)((id + count) % requests.Length);
            await stream.WriteAsync(batches[first], deadline.Token);
            int offset = 0, end = 0;
            for (int j = 0; j < depth; j++)
            {
                int route = (first + j) % requests.Length;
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

readonly record struct Workload(string Name, int Clients, int Depth);
