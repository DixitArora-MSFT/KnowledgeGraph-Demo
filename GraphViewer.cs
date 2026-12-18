using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;

namespace EntityGraphDemo;

internal static class GraphViewer
{
    public static async Task RunAsync(DemoConfig config, int port)
    {
        string assetRoot = Path.Combine(AppContext.BaseDirectory, "viewer");
        var routes = new Dictionary<string, (string File, string Type)>(StringComparer.Ordinal)
        {
            ["/"] = ("index.html", "text/html; charset=utf-8"),
            ["/viewer.css"] = ("viewer.css", "text/css; charset=utf-8"),
            ["/viewer.js"] = ("viewer.js", "text/javascript; charset=utf-8"),
            ["/graph-state.js"] = ("graph-state.js", "text/javascript; charset=utf-8"),
            ["/vendor/cytoscape.min.js"] = (Path.Combine("vendor", "cytoscape.min.js"), "text/javascript; charset=utf-8"),
            ["/vendor/LICENSE.cytoscape.txt"] = (Path.Combine("vendor", "LICENSE.cytoscape.txt"), "text/plain; charset=utf-8")
        };
        var assets = routes.ToDictionary(r => r.Key,
            r => (Content: File.ReadAllBytes(Path.Combine(assetRoot, r.Value.File)), r.Value.Type), StringComparer.Ordinal);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(120) };
        var reader = new GraphViewData(config, new AzureConnection(http, config, AzureConnection.CliTokens(config)));
        using var gate = new SemaphoreSlim(1, 1);
        Console.WriteLine("Reading existing graph relationships and hydrated evidence. No model calls or Azure writes.");
        using var startup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        JsonObject snapshot = await reader.LoadAsync(startup.Token);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(options => { options.AddServerHeader = false; options.Listen(IPAddress.Loopback, port); });
        await using var app = builder.Build();
        string authority = $"127.0.0.1:{port}";
        string origin = $"http://{authority}";
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
                "connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; object-src 'none'; form-action 'none'";
            if (!string.Equals(context.Request.Host.Value, authority, StringComparison.OrdinalIgnoreCase) ||
                (context.Request.Headers.TryGetValue("Origin", out var supplied) && supplied.ToString() != origin))
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { error = "Use this viewer's exact loopback origin." });
                return;
            }
            await next(context);
        });
        foreach (var (route, asset) in assets)
            app.MapGet(route, () => Results.Bytes(asset.Content, asset.Type));
        app.MapGet("/api/health", () => Results.Json(new { status = "ready", sourceName = config.SourceName }));
        app.MapGet("/api/graph", () => Results.Json(snapshot));
        app.MapPost("/api/refresh", async (HttpContext context) =>
        {
            if (context.Request.Headers["X-Graph-Viewer"] != "1")
                return Results.Json(new { error = "Use the viewer's Refresh from Search button." }, statusCode: 403);
            if (!await gate.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "A graph read is already running. Wait for it to finish." }, statusCode: 409);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, app.Lifetime.ApplicationStopping);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                var current = await reader.LoadAsync(timeout.Token);
                snapshot = current;
                return Results.Json(current);
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or JsonException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
            {
                string message = error is OperationCanceledException ? "Graph read was canceled or timed out. The previous snapshot was not refreshed." : error.Message;
                Console.Error.WriteLine($"Graph refresh failed: {message}");
                return Results.Json(new { error = message, previousSnapshotAt = snapshot["fetchedAt"]?.GetValue<string>() }, statusCode: 502);
            }
            finally { gate.Release(); }
        });
        await app.StartAsync();
        Console.WriteLine($"Graph viewer ready: {origin}/");
        Console.WriteLine($"Loaded {snapshot["nodeCount"]} entities and {snapshot["edgeCount"]} relationships. Click Refresh only when another Search read is needed.");
        Console.WriteLine("Keep this window open. Press Ctrl+C to stop the local viewer. No Azure source or knowledge base is modified by this viewer.");
        await app.WaitForShutdownAsync();
    }
}
