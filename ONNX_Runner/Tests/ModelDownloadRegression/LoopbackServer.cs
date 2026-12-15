using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

internal sealed class LoopbackServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<Task> _handlers = [];
    private readonly List<TcpClient> _clients = [];
    private readonly List<Task> _downloads = [];
    private readonly Func<LoopbackServer, NetworkStream, string, int, CancellationToken, Task> _handler;
    private readonly Task _accepting;
    internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal ConcurrentQueue<string> Requests { get; } = new();
    internal string Url { get; }

    internal LoopbackServer(Func<LoopbackServer, NetworkStream, string, int, CancellationToken, Task> handler)
    {
        _handler = handler;
        _listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
        _accepting = Accept();
    }

    internal Task Watch(Task download) { _downloads.Add(download); return download; }

    private async Task Accept()
    {
        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stopping.Token);
                client.NoDelay = true;
                _clients.Add(client);
                _handlers.Add(Serve(client, _clients.Count));
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        catch (SocketException) when (_stopping.IsCancellationRequested) { }
    }

    private async Task Serve(TcpClient client, int index)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var headers = new StringBuilder();
                while (await reader.ReadLineAsync(_stopping.Token) is { Length: > 0 } line) headers.AppendLine(line);
                string request = headers.ToString();
                Requests.Enqueue(request);
                await _handler(this, stream, request, index, _stopping.Token);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
            catch (IOException) { } // A canceled or timed-out client may close its connection first.
            catch (SocketException) { }
        }
    }

    internal static async Task Headers(NetworkStream stream, long? length, CancellationToken token,
        bool chunked = false, int status = 200)
    {
        string framing = chunked ? "Transfer-Encoding: chunked\r\n" : length is long size ? $"Content-Length: {size}\r\n" : "";
        string text = $"HTTP/1.1 {status} Fixture\r\n{framing}Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), token);
        await stream.FlushAsync(token);
    }

    internal static async Task Body(NetworkStream stream, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        await stream.WriteAsync(bytes, token);
        await stream.FlushAsync(token);
    }

    public async ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        _listener.Stop();
        Release.TrySetResult();
        await _accepting;
        foreach (var client in _clients) client.Dispose();
        await Task.WhenAll(_handlers).WaitAsync(TimeSpan.FromSeconds(5));
        foreach (var task in _downloads)
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { }
        }
        _stopping.Dispose();
    }
}
