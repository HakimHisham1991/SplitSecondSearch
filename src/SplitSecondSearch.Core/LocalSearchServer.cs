using System.Net;

namespace SplitSecondSearch;

/// <summary>
/// Local-only search page. It does not download files and it does not listen
/// on anything except 127.0.0.1.
/// </summary>
public sealed class LocalSearchServer : IDisposable
{
    HttpListener? _listener;
    CancellationTokenSource? _cancel;

    public bool IsRunning => _listener?.IsListening == true;
    public int Port { get; private set; }

    public void Start(int port, Func<string, SearchHit> search, Func<SearchHit, CatalogView?> view)
    {
        Stop();
        if (port < 1 || port > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));
        Port = port;
        _cancel = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        _listener.Start();
        var token = _cancel.Token;
        _ = Task.Run(() => Loop(search, view, token));
    }

    public void Stop()
    {
        _cancel?.Cancel();
        try
        {
            _listener?.Stop();
            _listener?.Close();
        }
        catch
        {
            // Closing a listener that already stopped is harmless.
        }

        _listener = null;
    }

    public void Dispose() => Stop();

    async Task Loop(Func<string, SearchHit> search, Func<SearchHit, CatalogView?> viewOf, CancellationToken token)
    {
        var listener = _listener;
        if (listener == null)
            return;
        while (!token.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(token);
            }
            catch
            {
                break;
            }

            try
            {
                var query = context.Request.QueryString["q"] ?? "";
                var hit = search(query);
                var view = viewOf(hit);
                var html = Page(query, hit, view);
                var bytes = Encoding.UTF8.GetBytes(html);
                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes, token);
            }
            catch
            {
                try { context.Response.StatusCode = 500; } catch { /* already closed */ }
            }
            finally
            {
                try { context.Response.Close(); } catch { /* already closed */ }
            }
        }
    }

    static string Page(string query, SearchHit hit, CatalogView? view)
    {
        var rows = new StringBuilder();
        if (view != null)
        {
            var shown = Math.Min(hit.Ids.Length, 500);
            for (var i = 0; i < shown; i++)
            {
                var item = view.Items[hit.Ids[i]];
                var path = view.FullPath(item);
                rows.Append("<tr><td>")
                    .Append(Encode(item.Name))
                    .Append("</td><td>")
                    .Append(Encode(view.DirectoryOf(item)))
                    .Append("</td><td>")
                    .Append(Encode(Searcher.FormatSize(item.Size, item.IsDirectory)))
                    .Append("</td><td>")
                    .Append(Encode(Searcher.FormatWhen(item.ModifiedUtcTicks)))
                    .Append("</td></tr>");
                _ = path;
            }
        }

        var note = hit.Error ?? (hit.Truncated || hit.Count > 500
            ? "Showing the first 500 of " + hit.Count.ToString("N0") + " results. File download is disabled."
            : hit.Count.ToString("N0") + " results. This page only searches. It does not download files.");
        return """
            <!DOCTYPE html>
            <html><head><meta charset="utf-8"><title>SplitSecondSearch</title>
            <style>
            body { font: 15px Segoe UI, sans-serif; margin: 24px; color: #1a1a1a; background: #f3f4f6; }
            form { display: flex; gap: 8px; }
            input { flex: 1; font: inherit; padding: 8px 10px; border: 1px solid #c5cad3; }
            button { font: inherit; padding: 8px 14px; background: #1565c0; color: white; border: 0; }
            table { width: 100%; border-collapse: collapse; background: white; margin-top: 16px; }
            th, td { text-align: left; padding: 6px 8px; border-bottom: 1px solid #e6e8ec; }
            p { color: #444; }
            </style></head><body>
            <h1>SplitSecondSearch</h1>
            <form method="get"><input name="q" value="
            """ + Encode(query) + """
            " autofocus><button>Search</button></form>
            <p>
            """ + Encode(note) + """
            </p>
            <table><thead><tr><th>Name</th><th>Path</th><th>Size</th><th>Modified</th></tr></thead><tbody>
            """ + rows + """
            </tbody></table></body></html>
            """;
    }

    static string Encode(string? text) => WebUtility.HtmlEncode(text ?? "");
}
