using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace EntityGraphDemo;

internal sealed class AzureConnection(HttpClient http, DemoConfig config,
    Func<string, CancellationToken, Task<string>> tokenProvider)
{
    public Uri SearchUri(string path) => new($"{config.SearchEndpoint.TrimEnd('/')}/{path}?api-version={Requests.ApiVersion}");

    public async Task<JsonObject> SendAsync(HttpMethod method, Uri uri, JsonObject? body,
        CancellationToken cancellation, string? etag = null, bool createOnly = false, string? blobText = null)
    {
        bool storage = uri.Host == $"{config.StorageAccount}.blob.core.windows.net";
        if (uri.Scheme != "https" || (!storage && uri.Host != new Uri(config.SearchEndpoint).Host))
            throw new InvalidOperationException("Refusing to send credentials to an unconfigured endpoint.");
        var resource = storage ? "https://storage.azure.com/" : "https://search.azure.com";
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokenProvider(resource, cancellation));
        string clientRequestId = Guid.NewGuid().ToString();
        request.Headers.Add("x-ms-client-request-id", clientRequestId);
        if (createOnly) request.Headers.Add("If-None-Match", "*");
        if (etag is not null) request.Headers.Add("If-Match", etag);
        if (blobText is not null)
        {
            request.Headers.Add("x-ms-version", "2023-11-03");
            request.Headers.Add("x-ms-date", DateTimeOffset.UtcNow.ToString("R"));
            request.Headers.Add("x-ms-blob-type", "BlockBlob");
            request.Content = new StringContent(blobText, Encoding.UTF8, "text/plain");
        }
        else if (body is not null)
        {
            request.Headers.Add("Prefer", "return=representation");
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }
        using var response = await http.SendAsync(request, cancellation);
        var content = await response.Content.ReadAsStringAsync(cancellation);
        if (!response.IsSuccessStatusCode)
        {
            string requestId = response.Headers.TryGetValues("x-ms-request-id", out var values)
                ? string.Join(",", values)
                : response.Headers.TryGetValues("request-id", out values)
                    ? string.Join(",", values) : $"not returned (client request ID: {clientRequestId})";
            string diagnostic = response.StatusCode != HttpStatusCode.Forbidden ? "" :
                content.Contains("NetworkSecurityPerimeter", StringComparison.OrdinalIgnoreCase)
                    ? " Network Security Perimeter rejected this request."
                    : content.Contains("publicNetworkAccess", StringComparison.OrdinalIgnoreCase)
                        ? " Public endpoint network settings rejected this request." : "";
            throw new HttpRequestException($"Azure returned HTTP {(int)response.StatusCode} for {method} {uri.AbsolutePath}. " +
                $"Request ID: {requestId}.{diagnostic} No automatic retry was made. Inspect Azure diagnostics before retrying.",
                null, response.StatusCode);
        }
        var result = string.IsNullOrWhiteSpace(content) ? new JsonObject() :
            JsonNode.Parse(content) as JsonObject ?? throw new InvalidOperationException("Azure returned a non-object response.");
        if (response.Headers.ETag is not null) result["@odata.etag"] = response.Headers.ETag.ToString();
        return result;
    }

    public static Func<string, CancellationToken, Task<string>> CliTokens(DemoConfig config)
    {
        var cache = new Dictionary<string, (string Token, DateTimeOffset Expires)>();
        return async (resource, cancellation) =>
        {
            if (cache.TryGetValue(resource, out var cached) && cached.Expires > DateTimeOffset.UtcNow.AddMinutes(2))
                return cached.Token;
            if (resource is not ("https://storage.azure.com/" or "https://search.azure.com"))
                throw new ArgumentException("Unexpected token audience.");
            var start = new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows()
                    ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe" : "az",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var arguments = new[] { "account", "get-access-token", "--subscription", config.SubscriptionId,
                "--resource", resource, "--output", "json", "--only-show-errors" };
            if (OperatingSystem.IsWindows())
            {
                start.ArgumentList.Add("/d"); start.ArgumentList.Add("/s"); start.ArgumentList.Add("/c");
                start.ArgumentList.Add("az " + string.Join(" ", arguments));
            }
            else foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Azure CLI.");
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(cancellation);
                var errors = process.StandardError.ReadToEndAsync(cancellation);
                await process.WaitForExitAsync(cancellation);
                string json = await output;
                await errors;
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("Azure CLI token acquisition failed. Check your tenant sign-in and subscription access; no credentials were printed.");
                var parsed = JsonNode.Parse(json) as JsonObject
                    ?? throw new InvalidOperationException("Azure CLI returned an invalid token response.");
                string token = parsed["accessToken"]?.GetValue<string>()
                    ?? throw new InvalidOperationException("Azure CLI returned no access token.");
                long expires = parsed["expires_on"]?.GetValue<long>()
                    ?? throw new InvalidOperationException("Azure CLI returned no token expiration; update Azure CLI.");
                cache[resource] = (token, DateTimeOffset.FromUnixTimeSeconds(expires));
                return token;
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                throw;
            }
        };
    }
}
