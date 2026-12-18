using System.Text.Json.Nodes;

namespace EntityGraphDemo;

internal static class Requests
{
    public const string ApiVersion = "2026-11-01-preview";
    public const string Question = "Which people work for organizations located in Seattle? Return their names, organization names, and city names.";
    public const string Gql = "MATCH (person:Person)-[job]->(org:Organization)-[location]->(city:Place) " +
        "WHERE job.predicate = 'worksFor' AND location.predicate = 'locatedIn' AND city.name = 'Seattle' " +
        "RETURN person.name AS person, org.name AS organization, city.name AS city LIMIT 10";

    public static JsonObject Ontology(string path)
    {
        var ontology = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
            ?? throw new ArgumentException("The ontology must be a JSON-LD object.");
        if (ontology["@context"] is not JsonObject || ontology["@graph"] is not JsonArray { Count: > 0 })
            throw new ArgumentException("The ontology must contain @context and a non-empty @graph.");
        return ontology;
    }

    private static JsonObject Model(DemoConfig config, bool embedding = false) => new()
    {
        ["kind"] = "azureOpenAI",
        ["azureOpenAIParameters"] = new JsonObject
        {
            ["resourceUri"] = config.ModelEndpoint.TrimEnd('/'),
            ["deploymentId"] = embedding ? config.EmbeddingDeployment : config.ChatDeployment,
            ["modelName"] = embedding ? config.EmbeddingModel : config.ChatModel
        }
    };

    public static JsonObject Source(DemoConfig config, JsonObject ontology) => new()
    {
        ["name"] = config.SourceName,
        ["kind"] = "azureBlob",
        ["description"] = config.SourceDescription,
        ["resultsProcessing"] = "none",
        ["azureBlobParameters"] = new JsonObject
        {
            ["connectionString"] = $"ResourceId={config.StorageId(config.StorageAccount)}",
            ["containerName"] = config.Container,
            ["ingestionParameters"] = new JsonObject
            {
                ["contentExtractionMode"] = "minimal",
                ["disableImageVerbalization"] = true,
                ["chatCompletionModel"] = Model(config),
                ["embeddingModel"] = Model(config, embedding: true),
                ["cache"] = new JsonObject
                {
                    ["storageConnectionString"] = $"ResourceId={config.StorageId(config.CacheStorageAccount)}",
                    ["enableReprocessing"] = true
                }
            },
            ["graphExtraction"] = new JsonObject
            {
                ["graphName"] = config.GraphName,
                ["pageDegreeOfParallelism"] = 2,
                ["ontology"] = InlineOntology(ontology)
            }
        }
    };

    public static JsonObject InlineOntology(JsonObject ontology) => new()
    {
        ["kind"] = "inline",
        ["value"] = ontology.ToJsonString()
    };

    public static JsonObject KnowledgeBase(DemoConfig config) => new()
    {
        ["name"] = config.KnowledgeBaseName,
        ["knowledgeSources"] = new JsonArray(new JsonObject { ["name"] = config.SourceName }),
        ["models"] = new JsonArray(Model(config with
        {
            ChatDeployment = config.RetrievalDeployment ?? config.ChatDeployment,
            ChatModel = config.RetrievalModel ?? config.ChatModel
        })),
        ["retrievalReasoningEffort"] = new JsonObject { ["kind"] = "low" },
        ["outputMode"] = "extractiveData",
        ["retrievalInstructions"] = "Use graph_search for entity relationship questions. " +
            "Answer the relationship question by traversing the graph, rather than using ordinary text search."
    };

    public static JsonObject GraphQuery() => new()
    {
        ["gql"] = Gql,
        ["includeStatistics"] = true,
        ["includeDiagnostics"] = true,
        ["provenance"] = new JsonObject
        {
            ["kind"] = "hydrate",
            ["maxEvidencePerRow"] = 10,
            ["hydrateDocuments"] = new JsonObject { ["select"] = "uid,snippet,snippet_parent_id,blob_url" }
        }
    };

    public static JsonObject Retrieve(DemoConfig config, string question) => new()
    {
        ["messages"] = new JsonArray(new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = question })
        }),
        ["includeActivity"] = true,
        ["outputMode"] = "extractiveData",
        ["maxRuntimeInSeconds"] = 60,
        ["knowledgeSourceParams"] = new JsonArray(new JsonObject
        {
            ["kind"] = "azureBlob",
            ["knowledgeSourceName"] = config.SourceName,
            ["includeReferences"] = true,
            ["includeReferenceSourceData"] = true,
            ["failOnError"] = true,
            ["graphParameters"] = new JsonObject
            {
                ["includeQuery"] = true,
                ["provenance"] = new JsonObject
                {
                    ["kind"] = "hydrate",
                    ["hydrateDocuments"] = new JsonObject
                    {
                        ["select"] = "uid,snippet,snippet_parent_id,blob_url",
                        ["top"] = 10
                    }
                }
            }
        })
    };

    public static bool Finished(JsonObject status)
    {
        if (status["currentSynchronizationState"] is JsonObject { Count: > 0 })
            return false;
        if (status["lastSynchronizationState"] is not JsonObject last ||
            !DateTimeOffset.TryParse(last["endTime"]?.GetValue<string>(), out _))
            return false;
        if (last["itemsUpdatesFailed"] is not JsonValue failed || !failed.TryGetValue<long>(out var count))
            throw new InvalidOperationException("Synchronization response has no valid itemsUpdatesFailed count; completion is unverified.");
        if (count != 0)
            throw new InvalidOperationException($"Synchronization failed for {count} item(s). Inspect source and indexer status before continuing.");
        return true;
    }

    public static void VerifyKnowledgeBase(DemoConfig config, JsonObject result)
    {
        var binding = result["models"]?[0]?["azureOpenAIParameters"];
        if (result["name"]?.GetValue<string>() != config.KnowledgeBaseName ||
            result["knowledgeSources"] is not JsonArray { Count: 1 } sources ||
            sources[0]?["name"]?.GetValue<string>() != config.SourceName ||
            binding?["deploymentId"]?.GetValue<string>() != (config.RetrievalDeployment ?? config.ChatDeployment) ||
            binding?["modelName"]?.GetValue<string>() != (config.RetrievalModel ?? config.ChatModel) ||
            binding?["resourceUri"]?.GetValue<string>().TrimEnd('/') != config.ModelEndpoint.TrimEnd('/'))
            throw new InvalidOperationException("Knowledge-base readback does not match the approved source and retrieval model. Inspect the created KB before querying.");
    }

    public static void VerifyRetrieval(DemoConfig config, JsonObject result)
    {
        bool traversal = result["activity"] is JsonArray activity && activity.OfType<JsonObject>().Any(item =>
            item["type"]?.GetValue<string>() == "graphSearch" &&
            !string.IsNullOrWhiteSpace(item["graphSearchArguments"]?["gql"]?.GetValue<string>()));
        var evidence = (result["references"] as JsonArray)?.OfType<JsonObject>()
            .Where(item => item["type"]?.GetValue<string>() == "graphSearch")
            .Select(item => item["sourceData"]).OfType<JsonObject>().ToArray() ?? [];
        bool rows = evidence.Any(item => item["rows"] is JsonArray { Count: > 0 });
        bool source = evidence.Any(item => item["blob_url"]?.GetValue<string>() is string url &&
            GraphViewData.AllowedSourceUrl(config, url));
        if (result["response"] is not JsonArray { Count: > 0 } || !traversal || !rows || !source)
            throw new InvalidOperationException("Native graph retrieval is unverified: require generated graph traversal, nonempty rows and hydrated references in the configured corpus. No generic or saved answer is accepted.");
    }

    public static (JsonObject Body, string Etag) UpdateOntology(JsonObject existing, JsonObject ontology)
    {
        var updated = (JsonObject)existing.DeepClone();
        if (updated["azureBlobParameters"] is not JsonObject blob ||
            blob["graphExtraction"] is not JsonObject extraction)
            throw new InvalidOperationException("The existing source is not graph-enabled.");
        if (blob["ingestionParameters"]?["cache"]?["enableReprocessing"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("This source has no reprocessing-enabled cache. Do not try to add it now; create a separately approved new source.");
        string etag = updated["@odata.etag"]?.GetValue<string>()
            ?? throw new InvalidOperationException("The source returned no ETag; refusing an unconditional update.");
        extraction["ontology"] = InlineOntology(ontology);
        updated.Remove("@odata.etag");
        blob.Remove("createdResources");
        return (updated, etag);
    }

    public static void VerifySampleGraph(JsonObject result)
    {
        if (result["value"] is not JsonArray rows)
            throw new InvalidOperationException("The graph response contains no rows; extraction is unverified.");
        var avery = rows.OfType<JsonObject>().FirstOrDefault(row =>
            row["person"]?.GetValue<string>() == "Avery Chen" &&
            row["organization"]?.GetValue<string>() == "Contoso Robotics" &&
            row["city"]?.GetValue<string>() == "Seattle");
        if (avery is null)
            throw new InvalidOperationException("Expected Avery Chen / Contoso Robotics / Seattle was not returned; inspect extraction and ontology.");
        if (avery["@search.graphProvenance"]?["evidence"] is not JsonArray { Count: > 0 } evidence ||
            result["@search.graphProvenanceDocuments"] is not JsonObject documents)
            throw new InvalidOperationException("Expected relationship was returned without hydrated source evidence; provenance is unverified.");
        if (!evidence.OfType<JsonObject>().Any(item =>
            item["chunkId"]?.GetValue<string>() is string chunkId &&
            item["parentId"] is not null && item["edgeId"] is not null &&
            documents[chunkId] is JsonObject doc && doc["snippet"] is not null && doc["blob_url"] is not null))
            throw new InvalidOperationException("No hydrated document could be matched to the graph evidence.");
    }
}
