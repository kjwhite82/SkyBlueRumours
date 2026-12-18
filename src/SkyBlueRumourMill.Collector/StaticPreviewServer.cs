using System.Net;

namespace SkyBlueRumourMill.Collector;

public static class StaticPreviewServer
{
    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".css"] = "text/css; charset=utf-8",
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".webmanifest"] = "application/manifest+json; charset=utf-8"
    };

    public static async Task RunAsync(string siteDirectory, int port)
    {
        var root = Path.GetFullPath(siteDirectory);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Site directory not found: {root}");
        }

        using var listener = new HttpListener();
        var prefix = $"http://localhost:{port}/";
        listener.Prefixes.Add(prefix);
        listener.Start();
        Console.WriteLine($"Previewing {root}");
        Console.WriteLine($"Open {prefix} (press Ctrl+C to stop).");

        while (listener.IsListening)
        {
            var context = await listener.GetContextAsync();
            await ServeAsync(context, root);
        }
    }

    private static async Task ServeAsync(HttpListenerContext context, string root)
    {
        var relativePath = Uri.UnescapeDataString(context.Request.Url?.AbsolutePath.TrimStart('/') ?? string.Empty);
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            relativePath = "index.html";
        }

        var candidate = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) && !string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            context.Response.Close();
            return;
        }
        if (Directory.Exists(candidate))
        {
            candidate = Path.Combine(candidate, "index.html");
        }
        if (!File.Exists(candidate))
        {
            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            context.Response.Close();
            return;
        }

        context.Response.ContentType = ContentTypes.GetValueOrDefault(Path.GetExtension(candidate), "application/octet-stream");
        context.Response.Headers[HttpResponseHeader.CacheControl] = "no-cache";
        await using var file = File.OpenRead(candidate);
        context.Response.ContentLength64 = file.Length;
        await file.CopyToAsync(context.Response.OutputStream);
        context.Response.Close();
    }
}
