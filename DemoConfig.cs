using System.Text.Json;
using System.Text.RegularExpressions;

namespace EntityGraphDemo;

internal sealed record DemoConfig
{
    public required string SubscriptionId { get; init; }
    public required string ResourceGroup { get; init; }
    public required string SearchEndpoint { get; init; }
    public required string StorageAccount { get; init; }
    public required string CacheStorageAccount { get; init; }
    public required string Container { get; init; }
    public required string SourceName { get; init; }
    public required string KnowledgeBaseName { get; init; }
    public required string GraphName { get; init; }
    public required string ModelEndpoint { get; init; }
    public required string ChatDeployment { get; init; }
    public required string ChatModel { get; init; }
    public string? RetrievalDeployment { get; init; }
    public string? RetrievalModel { get; init; }
    public required string EmbeddingDeployment { get; init; }
    public required string EmbeddingModel { get; init; }
    public string SourceDescription { get; init; } = "Fictional employees, employers, and employer locations.";

    public string StorageId(string account) =>
        $"/subscriptions/{SubscriptionId}/resourceGroups/{ResourceGroup}/providers/Microsoft.Storage/storageAccounts/{account}";

    public void Validate(bool live)
    {
        if (!Guid.TryParse(SubscriptionId, out var subscription) ||
            (live && subscription == Guid.Empty))
            throw new ArgumentException("Set a valid subscriptionId in the configuration.");
        if (ResourceGroup != "GraphDemo")
            throw new ArgumentException("This demo is scoped to resource group GraphDemo.");
        foreach (var account in new[] { StorageAccount, CacheStorageAccount })
            if (!Regex.IsMatch(account, "^[a-z0-9]{3,24}$"))
                throw new ArgumentException("Storage account names must be 3-24 lowercase letters or digits.");
        foreach (var name in new[] { Container, SourceName, KnowledgeBaseName, GraphName })
            if (!Regex.IsMatch(name, "^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$") || name.Contains("--"))
                throw new ArgumentException("Use 3-63 lowercase letters, digits, or single hyphens for demo names.");
        ValidateEndpoint(SearchEndpoint, ".search.windows.net");
        ValidateEndpoint(ModelEndpoint, ".openai.azure.com");
        if (string.IsNullOrWhiteSpace(SourceDescription) || SourceDescription.Any(char.IsControl))
            throw new ArgumentException("Source description must be nonempty and contain no control characters.");
        if ((RetrievalDeployment is null) != (RetrievalModel is null))
            throw new ArgumentException("Set both retrievalDeployment and retrievalModel, or omit both to reuse the ingestion chat model.");
        foreach (var value in new[] { ChatDeployment, ChatModel, EmbeddingDeployment, EmbeddingModel }
            .Concat(new[] { RetrievalDeployment, RetrievalModel }.OfType<string>()))
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
                throw new ArgumentException("Model and deployment names must not be empty or contain control characters.");
        if (live && (SearchEndpoint.Contains("replace-me") || ModelEndpoint.Contains("replace-me") ||
                     StorageAccount == "replaceme" || CacheStorageAccount == "replaceme"))
            throw new ArgumentException("Replace all example resource settings before making Azure calls.");
    }

    private static void ValidateEndpoint(string value, string suffix)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.Host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort || uri.AbsolutePath != "/" || uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new ArgumentException($"Use an HTTPS Azure endpoint ending in {suffix}, with no path or credentials.");
    }

    public static DemoConfig Load(string path) =>
        JsonSerializer.Deserialize<DemoConfig>(File.ReadAllText(path), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        }) ?? throw new ArgumentException("The configuration must be a JSON object.");
}
