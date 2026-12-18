using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EntityGraphDemo;

internal sealed record GraphRelationship(string Predicate, string SourceType, string TargetType)
{
    public const int RowLimit = 500;
    public string Gql => $"MATCH (s:{SourceType})-[r]->(t:{TargetType}) WHERE r.predicate = '{Predicate}' " +
        "RETURN s.id AS source_id, s.name AS source_name, t.id AS target_id, t.name AS target_name " +
        $"ORDER BY source_id, target_id LIMIT {RowLimit + 1}";
}

internal sealed class GraphViewData(DemoConfig config, AzureConnection connection)
{
    public async Task<JsonObject> LoadAsync(CancellationToken cancellation)
    {
        var source = await connection.SendAsync(HttpMethod.Get,
            connection.SearchUri($"knowledgesources('{config.SourceName}')"), null, cancellation);
        if (source["azureBlobParameters"]?["graphExtraction"]?["graphName"]?.GetValue<string>() != config.GraphName)
            throw new InvalidOperationException("The source's graph name does not match the configured demo graph.");
        string graphIndex = Required(source["azureBlobParameters"]?["createdResources"] as JsonObject, "graphIndex");
        var relationships = DiscoverRelationships(source);
        var results = new List<(GraphRelationship Relationship, JsonObject Result)>();
        foreach (var relationship in relationships)
        {
            string index = Uri.EscapeDataString(graphIndex.Replace("'", "''", StringComparison.Ordinal));
            var result = await connection.SendAsync(HttpMethod.Post,
                connection.SearchUri($"indexes('{index}')/docs/search.graph"), Query(config, relationship), cancellation);
            results.Add((relationship, result));
        }
        return Build(config, graphIndex, results, DateTimeOffset.UtcNow);
    }

    internal static IReadOnlyList<GraphRelationship> DiscoverRelationships(JsonObject source)
    {
        var ontology = source["azureBlobParameters"]?["graphExtraction"]?["ontology"] as JsonObject;
        if (ontology?["kind"]?.GetValue<string>() != "inline" ||
            JsonNode.Parse(Required(ontology, "value")) is not JsonObject document || document["@graph"] is not JsonArray entries)
            throw new InvalidOperationException("The viewer requires the source's inline JSON-LD ontology.");
        var relationships = new List<GraphRelationship>();
        foreach (var entry in entries.OfType<JsonObject>())
        {
            if (entry["@type"]?.GetValue<string>() != "owl:ObjectProperty") continue;
            relationships.Add(new GraphRelationship(LocalName(Required(entry, "@id")),
                LocalName(Required(entry["rdfs:domain"] as JsonObject, "@id")),
                LocalName(Required(entry["rdfs:range"] as JsonObject, "@id"))));
        }
        if (relationships.Count is 0 or > 8)
            throw new InvalidOperationException("The demo viewer supports one to eight inline ontology relationship definitions.");
        return relationships.Distinct().ToArray();
    }

    private static string LocalName(string value)
    {
        string name = value[(value.LastIndexOfAny(['#', '/', ':']) + 1)..];
        if (!Regex.IsMatch(name, "^[A-Za-z][A-Za-z0-9_]{0,62}$"))
            throw new InvalidOperationException("The viewer supports only simple ontology type and relationship identifiers.");
        return name;
    }

    internal static JsonObject Query(DemoConfig config, GraphRelationship relationship)
    {
        var query = Requests.GraphQuery();
        query["gql"] = relationship.Gql;
        query["filter"] = $"graph_name eq '{config.GraphName}'";
        return query;
    }

    internal static JsonObject Build(DemoConfig config, string graphIndex,
        IEnumerable<(GraphRelationship Relationship, JsonObject Result)> results, DateTimeOffset fetchedAt)
    {
        var nodes = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var edges = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        var queries = new JsonArray();
        int assertionRows = 0;
        foreach (var (relationship, result) in results)
        {
            queries.Add(new JsonObject { ["relationship"] = relationship.Predicate, ["gql"] = relationship.Gql });
            if (result["value"] is not JsonArray rows)
                throw new InvalidOperationException("The graph response contains no projection row collection.");
            if (result["@search.graphDiagnostics"] is JsonArray diagnostics)
                foreach (var diagnostic in diagnostics.OfType<JsonObject>())
                {
                    string? severity = diagnostic["severity"]?.GetValue<string>();
                    if (severity == "error") throw new InvalidOperationException("Search returned a graph execution error; no snapshot was accepted.");
                    if (severity == "warning") warnings.Add($"{Required(diagnostic, "code")}: {Required(diagnostic, "message")}");
                }
            if (rows.Count > GraphRelationship.RowLimit)
                warnings.Add($"{relationship.Predicate}: only the first {GraphRelationship.RowLimit} rows are displayed; this is a bounded view.");
            var documents = result["@search.graphProvenanceDocuments"] as JsonObject;
            foreach (var item in rows.Take(GraphRelationship.RowLimit))
            {
                if (item is not JsonObject row) throw new InvalidOperationException("A graph projection row is not an object.");
                assertionRows++;
                string from = Required(row, "source_id"), to = Required(row, "target_id");
                AddNode(nodes, from, Required(row, "source_name"), relationship.SourceType);
                AddNode(nodes, to, Required(row, "target_name"), relationship.TargetType);
                string key = JsonSerializer.Serialize(new[] { from, relationship.Predicate, to });
                if (!edges.TryGetValue(key, out var edge))
                {
                    string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
                    edge = new JsonObject
                    {
                        ["id"] = "edge:" + hash, ["source"] = "node:" + from, ["target"] = "node:" + to,
                        ["label"] = relationship.Predicate, ["evidence"] = new JsonArray(), ["evidenceBounded"] = false
                    };
                    edges.Add(key, edge);
                }
                if (row["@search.graphProvenance"] is not JsonObject provenance || provenance["evidence"] is not JsonArray evidence)
                {
                    warnings.Add("Some returned relationships have no assertion evidence; inspect the evidence panel before using them as grounded facts.");
                    continue;
                }
                if (provenance["evidenceCount"]?["relation"]?.GetValue<string>() == "lowerBound" ||
                    provenance["evidenceCount"]?["value"]?.GetValue<int>() > evidence.Count)
                {
                    edge["evidenceBounded"] = true;
                    warnings.Add("Some source evidence is bounded; displayed assertions are not necessarily all supporting evidence.");
                }
                var existing = edge["evidence"]!.AsArray();
                foreach (var assertion in evidence.OfType<JsonObject>())
                {
                    string assertionId = Required(assertion, "edgeId"), chunkId = Required(assertion, "chunkId");
                    string parentId = Required(assertion, "parentId");
                    if (existing.OfType<JsonObject>().Any(e => e["assertionId"]!.GetValue<string>() == assertionId &&
                        e["chunkId"]!.GetValue<string>() == chunkId && e["parentId"]!.GetValue<string>() == parentId)) continue;
                    var document = documents?[chunkId] as JsonObject;
                    string? snippet = document?["snippet"]?.GetValue<string>();
                    string? blobUrl = document?["blob_url"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(snippet)) warnings.Add("Some assertion evidence has no hydrated text chunk.");
                    if (blobUrl is not null && !AllowedSourceUrl(config, blobUrl))
                    {
                        warnings.Add("A source URL outside the configured HTTPS Blob container was not made clickable.");
                        blobUrl = null;
                    }
                    existing.Add(new JsonObject
                    {
                        ["assertionId"] = assertionId, ["chunkId"] = chunkId, ["parentId"] = parentId,
                        ["snippet"] = snippet, ["url"] = blobUrl, ["confidence"] = assertion["confidence"]?.DeepClone()
                    });
                }
            }
        }
        var elements = new JsonArray();
        foreach (var data in nodes.Values.Concat(edges.Values)) elements.Add(new JsonObject { ["data"] = data });
        var sources = edges.Values.SelectMany(e => e["evidence"]!.AsArray().OfType<JsonObject>())
            .Select(e => e["parentId"]!.GetValue<string>()).Distinct(StringComparer.Ordinal).ToArray();
        return new JsonObject
        {
            ["fetchedAt"] = fetchedAt.ToString("O"), ["sourceName"] = config.SourceName, ["graphName"] = config.GraphName,
            ["graphIndex"] = graphIndex, ["apiVersion"] = Requests.ApiVersion, ["searchEndpoint"] = config.SearchEndpoint,
            ["nodeCount"] = nodes.Count, ["edgeCount"] = edges.Count, ["sourceDocumentCount"] = sources.Length,
            ["projectionRows"] = assertionRows, ["modelCalls"] = 0, ["rowLimitPerRelationship"] = GraphRelationship.RowLimit,
            ["scope"] = "Bounded ontology relationship view. Isolated entities and literal attributes are not queried; this is not an unbounded graph export.",
            ["elements"] = elements, ["queries"] = queries,
            ["warnings"] = new JsonArray(warnings.Select(w => JsonValue.Create(w)).ToArray())
        };
    }

    private static void AddNode(Dictionary<string, JsonObject> nodes, string entityId, string name, string type)
    {
        if (!nodes.TryGetValue(entityId, out var node))
        {
            node = new JsonObject { ["id"] = "node:" + entityId, ["entityId"] = entityId, ["label"] = name,
                ["types"] = new JsonArray(), ["names"] = new JsonArray() };
            nodes.Add(entityId, node);
        }
        foreach (var (property, value) in new[] { ("types", type), ("names", name) })
        {
            var values = node[property]!.AsArray();
            if (!values.Any(v => v?.GetValue<string>() == value)) values.Add(value);
        }
    }

    internal static bool AllowedSourceUrl(DemoConfig config, string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.Host.Equals($"{config.StorageAccount}.blob.core.windows.net", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith($"/{config.Container}/", StringComparison.Ordinal);

    private static string Required(JsonObject? value, string name) =>
        value?[name] is JsonValue field && field.TryGetValue<string>(out string? text) && !string.IsNullOrWhiteSpace(text)
            ? text : throw new InvalidOperationException($"Graph data is missing the required '{name}' string.");
}
