using System.Net;
using System.Net.Sockets;

namespace HaNotes.Tests;

/// <summary>Stellt <see cref="FakeOpenTodo"/> unter http://127.0.0.1:&lt;port&gt; bereit (für Oberflächentests mit echtem Kestrel).</summary>
public sealed class FakeOpenTodoServer : IDisposable
{
    public FakeOpenTodo Fake { get; } = new();
    public string Url { get; }
    private readonly HttpListener _listener = new();
    private readonly HttpMessageInvoker _invoker;
    private readonly CancellationTokenSource _cts = new();

    public FakeOpenTodoServer()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Url = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _invoker = new HttpMessageInvoker(Fake);
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); } catch { return; }
            try
            {
                using var req = new HttpRequestMessage(new HttpMethod(ctx.Request.HttpMethod), ctx.Request.Url);
                if (ctx.Request.Headers["Authorization"] is { } auth) req.Headers.TryAddWithoutValidation("Authorization", auth);
                if (ctx.Request.Headers["Idempotency-Key"] is { } key) req.Headers.TryAddWithoutValidation("Idempotency-Key", key);
                if (ctx.Request.HasEntityBody)
                {
                    using var sr = new StreamReader(ctx.Request.InputStream);
                    req.Content = new StringContent(await sr.ReadToEndAsync(), System.Text.Encoding.UTF8, "application/json");
                }
                using var res = await _invoker.SendAsync(req, _cts.Token);
                ctx.Response.StatusCode = (int)res.StatusCode;
                ctx.Response.ContentType = "application/json";
                var bytes = await res.Content.ReadAsByteArrayAsync();
                await ctx.Response.OutputStream.WriteAsync(bytes);
            }
            catch { ctx.Response.StatusCode = 500; }
            finally { ctx.Response.Close(); }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        _listener.Close();
    }
}
