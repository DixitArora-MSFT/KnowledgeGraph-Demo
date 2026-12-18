using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EntityGraphDemo;

internal static class SelfTests
{
    public static async Task<int> RunAsync()
    {
        var cases = new (string Name, Func<Task> Run)[]
        {
            ("Source request binds graph, serialized ontology, and keyless reprocessing cache", Sync(SourceRequest)),
            ("Supply-chain requests isolate the corpus and preserve all seven ontology relationships", Sync(SupplyChain)),
            ("Corpus inventory accepts only nonempty top-level text documents", Sync(Corpus)),
            ("Retrieval model selection preserves ingestion and rejects incomplete overrides", Sync(RetrievalModel)),
            ("KB readback and native questions require the selected binding and grounded graph evidence", Sync(RetrievalEvidence)),
            ("Status never mistakes active availability or active ingestion for completion", Sync(Status)),
            ("Ontology update preserves source configuration and requires cache and ETag", Sync(Update)),
            ("Graph validation requires the expected relationship and joined source evidence", Sync(Graph)),
            ("Viewer preserves real entity IDs, duplicate assertions and hydrated evidence", Sync(ViewerData)),
            ("Viewer reports bounds and rejects malformed or failed graph responses", Sync(ViewerBounds)),
            ("Viewer discovers ontology queries and reads only the configured Search graph", ViewerTransport),
            ("HTTP requests use audience-specific tokens and conditional creation", Transport),
            ("HTTP errors are explicit, not retried, and do not echo private response bodies", Errors),
            ("Forbidden errors identify network rejection without exposing response bodies", NetworkErrors),
            ("Unconfigured endpoints are rejected before acquiring a credential", Endpoint)
        };
        foreach (var test in cases)
        {
            await test.Run();
            Console.WriteLine($"PASS {test.Name}");
        }
        Console.WriteLine($"{cases.Length} offline checks passed. No Azure or model calls were made.");
        return 0;
    }

    private static Func<Task> Sync(Action test) => () => { test(); return Task.CompletedTask; };
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("SELF-TEST FAILED: " + message);
    }
    private static void Throws(Action test)
    {
        try { test(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("SELF-TEST FAILED: expected explicit rejection.");
    }
    private static DemoConfig Config() => DemoConfig.Load(Path.Combine(AppContext.BaseDirectory, "demo.example.json")) with
    {
        SubscriptionId = "11111111-1111-1111-1111-111111111111",
        SearchEndpoint = "https://demosearch.search.windows.net",
        ModelEndpoint = "https://demomodel.openai.azure.com",
        StorageAccount = "demosource",
        CacheStorageAccount = "democache"
    };
    private static JsonObject Ontology() => Requests.Ontology(Path.Combine(AppContext.BaseDirectory, "data", "ontology.json"));

    private static void SourceRequest()
    {
        var config = Config();
        config.Validate(live: true);
        var source = Requests.Source(config, Ontology());
        Check(source["azureBlobParameters"]?["graphExtraction"]?["ontology"]?["value"] is JsonValue value &&
            JsonNode.Parse(value.GetValue<string>())?["@graph"] is JsonArray { Count: 5 }, "ontology must be a serialized JSON-LD string");
        Check(source["azureBlobParameters"]?["ingestionParameters"]?["cache"]?["enableReprocessing"]?.GetValue<bool>() == true,
            "cache must be enabled at creation");
        Check(source.ToJsonString().Contains("storageAccounts/democache"), "cache account must be configurable independently of source");
        Check(Requests.Retrieve(config, "Seattle?")["knowledgeSourceParams"]?[0]?["graphParameters"]?["provenance"]?["kind"]?.GetValue<string>() == "hydrate",
            "retrieval must request source evidence");
        Check(Requests.GraphQuery()["provenance"]?["hydrateDocuments"]?["top"] is null, "direct graph hydration does not accept top");
    }

    private static void SupplyChain()
    {
        var original = Config();
        var config = DemoConfig.Load(Path.Combine(AppContext.BaseDirectory, "supply-chain.example.json")) with
        {
            SubscriptionId = original.SubscriptionId, SearchEndpoint = original.SearchEndpoint,
            ModelEndpoint = original.ModelEndpoint, StorageAccount = original.StorageAccount,
            CacheStorageAccount = original.CacheStorageAccount
        };
        config.Validate(live: true);
        var ontology = Requests.Ontology(Path.Combine(AppContext.BaseDirectory, "data", "supply-chain", "ontology.json"));
        var source = Requests.Source(config, ontology);
        Check(source["description"]!.GetValue<string>() == config.SourceDescription &&
            source["azureBlobParameters"]!["containerName"]!.GetValue<string>() == config.Container,
            "supply-chain requests must not retain employee descriptions or the employee container");
        Check(GraphViewData.DiscoverRelationships(source).Count == 7 &&
            GraphViewData.DiscoverRelationships(source).Any(r => r.Predicate == "requires" && r.SourceType == "Product" && r.TargetType == "Component"),
            "supply-chain relationship direction and ontology discovery must be preserved");
        Check(CorpusFiles.TextDocuments(Path.Combine(AppContext.BaseDirectory, "data", "supply-chain", "documents")).Count == 18,
            "the approved supply-chain corpus must contain exactly 18 text documents");
        Check(original.Container == "employee-documents" && Requests.Source(original, Ontology())["description"]!.GetValue<string>().Contains("employees"),
            "employee configuration and defaults must remain unchanged");
        Check(GraphViewData.AllowedSourceUrl(config, "https://demosource.blob.core.windows.net/supply-chain-documents/report.txt") &&
            !GraphViewData.AllowedSourceUrl(config, "https://demosource.blob.core.windows.net/employee-documents/report.txt"),
            "supply-chain evidence links must stay inside the new approved container");
    }

    private static void Corpus()
    {
        string folder = Path.Combine(Directory.GetCurrentDirectory(), "corpus-test-" + Guid.NewGuid().ToString("N") + ".local");
        string nested = Path.Combine(folder, "nested");
        Directory.CreateDirectory(nested);
        try
        {
            File.WriteAllText(Path.Combine(folder, "one.txt"), "Approved top-level text.");
            File.WriteAllText(Path.Combine(folder, "ontology.json"), "{}");
            File.WriteAllText(Path.Combine(nested, "private.txt"), "Not in the approved top-level scope.");
            Check(CorpusFiles.TextDocuments(folder).Select(Path.GetFileName).SequenceEqual(["one.txt"]),
                "inventory must not upload ontology JSON or traverse nested folders");
            File.WriteAllText(Path.Combine(folder, "empty.txt"), "");
            bool rejected = false;
            try { CorpusFiles.TextDocuments(folder); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "an invalid document must reject the entire inventory before upload begins");
        }
        finally
        {
            foreach (string file in new[] { "one.txt", "ontology.json", "empty.txt", Path.Combine("nested", "private.txt") })
                File.Delete(Path.Combine(folder, file));
            Directory.Delete(nested);
            Directory.Delete(folder);
        }
    }

    private static void RetrievalModel()
    {
        var original = Config() with { RetrievalDeployment = null, RetrievalModel = null };
        var config = original with { RetrievalDeployment = "chat-responses", RetrievalModel = "gpt-6-luna" };
        config.Validate(live: true);
        var sourceModel = Requests.Source(config, Ontology())["azureBlobParameters"]?["ingestionParameters"]?["chatCompletionModel"]?["azureOpenAIParameters"];
        var retrievalModel = Requests.KnowledgeBase(config)["models"]?[0]?["azureOpenAIParameters"];
        Check(sourceModel?["deploymentId"]?.GetValue<string>() == original.ChatDeployment &&
            sourceModel?["modelName"]?.GetValue<string>() == original.ChatModel, "retrieval override must not change ingestion");
        Check(retrievalModel?["deploymentId"]?.GetValue<string>() == config.RetrievalDeployment &&
            retrievalModel?["modelName"]?.GetValue<string>() == config.RetrievalModel, "KB must use the selected retrieval deployment and profile");
        Check(Requests.KnowledgeBase(original)["models"]?[0]?["azureOpenAIParameters"]?["deploymentId"]?.GetValue<string>() == original.ChatDeployment,
            "existing configurations must keep their chat deployment");
        foreach (var invalid in new[]
        {
            original with { RetrievalDeployment = "chat-responses" },
            original with { RetrievalModel = "gpt-6-luna" },
            original with { RetrievalDeployment = " ", RetrievalModel = "gpt-6-luna" }
        })
        {
            bool rejected = false;
            try { invalid.Validate(live: true); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "incomplete or empty retrieval overrides must be rejected");
        }

    }

    private static void RetrievalEvidence()
    {
        var config = Config();
        var kb = Requests.KnowledgeBase(config);
        Requests.VerifyKnowledgeBase(config, kb);
        kb["models"]![0]!["azureOpenAIParameters"]!["deploymentId"] = config.ChatDeployment;
        Throws(() => Requests.VerifyKnowledgeBase(config, kb));
        var result = JsonNode.Parse("""
            {
              "response": [{"content": [{"type":"text","text":"Evidence"}]}],
              "activity": [{"type":"graphSearch","graphSearchArguments":{"gql":"MATCH (p:Person) RETURN p.name"}}],
              "references": [
                {"type":"graphSearch","sourceData":{"rows":[{"person":"Avery Chen"}]}},
                {"type":"graphSearch","sourceData":{"blob_url":"https://demosource.blob.core.windows.net/employee-documents/avery.txt"}}
              ]
            }
            """)!.AsObject();
        Requests.VerifyRetrieval(config, result);
        result["references"]![1]!["sourceData"]!["blob_url"] = "https://demosource.blob.core.windows.net/supply-chain-documents/report.txt";
        Throws(() => Requests.VerifyRetrieval(config, result));
        result["references"] = new JsonArray();
        Throws(() => Requests.VerifyRetrieval(config, result));
        result.Remove("activity");
        Throws(() => Requests.VerifyRetrieval(config, result));
    }

    private static void Status()
    {
        Check(!Requests.Finished(JsonNode.Parse("{\"synchronizationStatus\":\"active\"}")!.AsObject()), "active is not complete");
        var status = JsonNode.Parse("{\"currentSynchronizationState\":{},\"lastSynchronizationState\":{\"endTime\":\"2026-11-27T00:00:00Z\",\"itemsUpdatesFailed\":0}}")!.AsObject();
        Check(Requests.Finished(status), "successful completed synchronization must be accepted");
        status["currentSynchronizationState"] = new JsonObject { ["startTime"] = "2026-11-27T00:01:00Z" };
        Check(!Requests.Finished(status), "previous success cannot hide currently running ingestion");
        status["currentSynchronizationState"] = null;
        status["lastSynchronizationState"]!["itemsUpdatesFailed"] = 1;
        Throws(() => Requests.Finished(status));
        status["lastSynchronizationState"]!.AsObject().Remove("itemsUpdatesFailed");
        Throws(() => Requests.Finished(status));
    }

    private static void Update()
    {
        var source = Requests.Source(Config(), Ontology());
        source["@odata.etag"] = "\"version1\"";
        source["description"] = "Keep this custom description";
        source["azureBlobParameters"]!["createdResources"] = new JsonObject { ["graphIndex"] = "returned-index" };
        var ontology = Ontology();
        ontology["@graph"]!.AsArray().Add(new JsonObject { ["@id"] = "ex:Product", ["@type"] = "owl:Class" });
        var update = Requests.UpdateOntology(source, ontology);
        Check(update.Etag == "\"version1\"", "ETag must survive separately for If-Match");
        Check(update.Body["description"]!.GetValue<string>() == "Keep this custom description", "unrelated settings must survive");
        Check(update.Body["azureBlobParameters"]?["createdResources"] is null, "read-only resources cannot be sent back");
        Check(source["azureBlobParameters"]?["createdResources"] is not null, "original GET snapshot must not be mutated");
        source.Remove("@odata.etag");
        Throws(() => Requests.UpdateOntology(source, ontology));
        source["@odata.etag"] = "\"version1\"";
        source["azureBlobParameters"]!["ingestionParameters"]!.AsObject().Remove("cache");
        Throws(() => Requests.UpdateOntology(source, ontology));
    }

    private static void Graph()
    {
        var result = JsonNode.Parse("""
            {
              "value": [{
                "person": "Avery Chen", "organization": "Contoso Robotics", "city": "Seattle",
                "@search.graphProvenance": { "evidence": [{ "edgeId": "edge1", "chunkId": "chunk1", "parentId": "doc1" }] }
              }],
              "@search.graphProvenanceDocuments": { "chunk1": { "snippet": "Avery works for Contoso.", "blob_url": "https://demosource.blob.core.windows.net/employee-documents/avery.txt" } }
            }
            """)!.AsObject();
        Requests.VerifySampleGraph(result);
        result["@search.graphProvenanceDocuments"] = new JsonObject();
        Throws(() => Requests.VerifySampleGraph(result));
        Throws(() => Requests.VerifySampleGraph(new JsonObject { ["value"] = new JsonArray() }));
    }

    private static JsonObject ViewerResult() => JsonNode.Parse("""
        {
          "value":[{
            "source_id":"person-1","source_name":"Same name","target_id":"org-1","target_name":"Same name",
            "@search.graphProvenance":{"evidenceCount":{"value":1,"relation":"exact"},"evidence":[
              {"edgeId":"assertion-1","chunkId":"chunk-1","parentId":"doc-1","confidence":{"edge":0,"predicate":1}}
            ]}
          }],
          "@search.graphProvenanceDocuments":{"chunk-1":{
            "snippet":"<script>not executable</script>",
            "blob_url":"https://demosource.blob.core.windows.net/employee-documents/one.txt"
          }}
        }
        """)!.AsObject();

    private static JsonObject ViewerSnapshot(JsonObject result) => GraphViewData.Build(Config(), "actual-returned-index",
        [(new GraphRelationship("worksFor", "Person", "Organization"), result)], DateTimeOffset.UnixEpoch);

    private static void ViewerData()
    {
        var result = ViewerResult();
        var rows = result["value"]!.AsArray();
        rows.Add(rows[0]!.DeepClone());
        var secondAssertion = rows[0]!.DeepClone();
        secondAssertion["@search.graphProvenance"]!["evidence"]![0]!["edgeId"] = "assertion-2";
        rows.Add(secondAssertion);
        var snapshot = ViewerSnapshot(result);
        Check(snapshot["nodeCount"]!.GetValue<int>() == 2 && snapshot["edgeCount"]!.GetValue<int>() == 1,
            "same display names must not collapse distinct entity IDs; duplicate rows must not create parallel logical edges");
        var edge = snapshot["elements"]!.AsArray().Select(e => e!["data"]!.AsObject()).Single(e => e.ContainsKey("source"));
        Check(edge["source"]!.GetValue<string>() == "node:person-1" && edge["target"]!.GetValue<string>() == "node:org-1",
            "directed edges must retain the actual returned IDs");
        Check(edge["evidence"]!.AsArray().Count == 2 && edge["evidence"]![0]!["confidence"]!["edge"]!.GetValue<int>() == 0,
            "assertion deduplication must preserve distinct assertions and zero confidence");
        Check(edge["evidence"]![0]!["snippet"]!.GetValue<string>() == "<script>not executable</script>" &&
            snapshot["sourceDocumentCount"]!.GetValue<int>() == 1, "hydrated text must remain exact and documents must be deduplicated");
        var repeated = ViewerSnapshot(result);
        Check(repeated["elements"]![2]!["data"]!["id"]!.GetValue<string>() == edge["id"]!.GetValue<string>(),
            "logical edge IDs must remain stable across snapshots");
        foreach (string url in new[] { "javascript:alert(1)", "https://other.example/one.txt",
            "https://demosource.blob.core.windows.net/employee-documents/one.txt?token=private", "https://demosource.blob.core.windows.net/other/one.txt" })
        {
            Check(!GraphViewData.AllowedSourceUrl(Config(), url), "unsafe or out-of-scope source links must not be made clickable");
        }
        result["@search.graphProvenanceDocuments"]!["chunk-1"]!["blob_url"] = "https://other.example/one.txt";
        var unsafeSnapshot = ViewerSnapshot(result);
        Check(unsafeSnapshot["elements"]![2]!["data"]!["evidence"]![0]!["url"] is null &&
            unsafeSnapshot["warnings"]!.AsArray().Count > 0 && unsafeSnapshot["sourceDocumentCount"]!.GetValue<int>() == 1,
            "blocked links must produce a warning without losing evidence-document counts");
    }

    private static void ViewerBounds()
    {
        var result = ViewerResult();
        result["value"]![0]!.AsObject().Remove("source_id");
        Throws(() => ViewerSnapshot(result));
        result = ViewerResult();
        result["@search.graphDiagnostics"] = JsonNode.Parse("""[{"severity":"error","code":"failed","message":"failed"}]""");
        Throws(() => ViewerSnapshot(result));
        result = ViewerResult();
        result["value"]![0]!["@search.graphProvenance"]!["evidenceCount"]!["value"] = 11;
        var bounded = ViewerSnapshot(result);
        Check(bounded["elements"]![2]!["data"]!["evidenceBounded"]!.GetValue<bool>() && bounded["warnings"]!.AsArray().Count > 0,
            "an exact total greater than returned evidence must still be shown as bounded evidence");
        result = ViewerResult();
        result["value"]![0]!["@search.graphProvenance"]!["evidenceCount"]!["relation"] = "lowerBound";
        Check(ViewerSnapshot(result)["elements"]![2]!["data"]!["evidenceBounded"]!.GetValue<bool>(), "lower-bound evidence must be labeled");
        var template = result["value"]![0]!;
        for (int i = 0; i < GraphRelationship.RowLimit; i++) result["value"]!.AsArray().Add(template.DeepClone());
        bounded = ViewerSnapshot(result);
        Check(bounded["projectionRows"]!.GetValue<int>() == 500 && bounded["warnings"]!.ToJsonString().Contains("first 500"),
            "overflow must be detected and labeled, not silently truncated");
    }

    private static async Task ViewerTransport()
    {
        var config = Config();
        var source = Requests.Source(config, Ontology());
        source["azureBlobParameters"]!["createdResources"] = new JsonObject { ["graphIndex"] = "actual-returned-index" };
        var relationships = GraphViewData.DiscoverRelationships(source);
        Check(relationships.Count == 2 && relationships.Any(r => r.Predicate == "worksFor" && r.SourceType == "Person" && r.TargetType == "Organization"),
            "queries must come from the source ontology");
        var invalid = source.DeepClone().AsObject();
        var ontology = Ontology();
        ontology["@graph"]!.AsArray().OfType<JsonObject>().First(e => e["@type"]?.GetValue<string>() == "owl:ObjectProperty")["@id"] = "ex:bad'identifier";
        invalid["azureBlobParameters"]!["graphExtraction"]!["ontology"]!["value"] = ontology.ToJsonString();
        Throws(() => GraphViewData.DiscoverRelationships(invalid));
        int gets = 0, posts = 0;
        using var http = new HttpClient(new FakeHandler(async request =>
        {
            Check(request.RequestUri!.Host == "demosearch.search.windows.net", "viewer may contact only configured Search");
            JsonObject response;
            if (request.Method == HttpMethod.Get)
            {
                gets++;
                Check(request.RequestUri.AbsolutePath.Contains("knowledgesources"), "only source discovery is expected");
                response = source;
            }
            else
            {
                posts++;
                Check(request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.Contains("actual-returned-index") &&
                    request.RequestUri.AbsolutePath.EndsWith("/docs/search.graph"), "no model, retrieve or write request is allowed");
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject();
                Check(body["gql"]!.GetValue<string>().EndsWith("LIMIT 501") && body["filter"]!.GetValue<string>() == "graph_name eq 'employees'" &&
                    body["provenance"]?["kind"]?.GetValue<string>() == "hydrate", "reads must be bounded, graph-scoped and hydrated");
                response = ViewerResult();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response.ToJsonString(), Encoding.UTF8, "application/json") };
        }));
        var connection = new AzureConnection(http, config, (_, _) => Task.FromResult("offline-test-token"));
        var snapshot = await new GraphViewData(config, connection).LoadAsync(CancellationToken.None);
        Check(gets == 1 && posts == 2 && snapshot["graphIndex"]!.GetValue<string>() == "actual-returned-index", "viewer must use returned graph index and one query per relationship");
        source["azureBlobParameters"]!["graphExtraction"]!["graphName"] = "other-graph";
        bool rejected = false;
        try { await new GraphViewData(config, connection).LoadAsync(CancellationToken.None); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && posts == 2, "mismatched graph must be rejected before traversal");
    }

    private static async Task Transport()
    {
        var config = Config();
        int calls = 0;
        var handler = new FakeHandler(async request =>
        {
            calls++;
            Check(request.Headers.Authorization?.Parameter == "offline-test-token", "bearer token missing");
            Check(request.Headers.Contains("If-None-Match"), "create must not overwrite an existing resource");
            if (request.RequestUri!.Host.EndsWith(".blob.core.windows.net"))
            {
                Check(request.Headers.Contains("x-ms-blob-type"), "upload must set BlockBlob");
                Check(await request.Content!.ReadAsStringAsync() == "sample", "blob content changed");
                return new HttpResponseMessage(HttpStatusCode.Created);
            }
            Check(request.RequestUri.Query.Contains(Requests.ApiVersion), "API version missing");
            var response = new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{\"name\":\"employees-ks\"}") };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
            return response;
        });
        using var http = new HttpClient(handler);
        string audience = "";
        var connection = new AzureConnection(http, config, (resource, _) => { audience = resource; return Task.FromResult("offline-test-token"); });
        var result = await connection.SendAsync(HttpMethod.Put, connection.SearchUri("knowledgesources('employees-ks')"),
            Requests.Source(config, Ontology()), CancellationToken.None, createOnly: true);
        Check(audience == "https://search.azure.com" && result["@odata.etag"]!.GetValue<string>() == "\"v1\"", "Search token audience or ETag incorrect");
        await connection.SendAsync(HttpMethod.Put, new Uri("https://demosource.blob.core.windows.net/employee-documents/roster.txt"),
            null, CancellationToken.None, createOnly: true, blobText: "sample");
        Check(audience == "https://storage.azure.com/" && calls == 2, "Storage token audience incorrect");
    }

    private static async Task Errors()
    {
        int calls = 0;
        using var http = new HttpClient(new FakeHandler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            { Content = new StringContent("{\"message\":\"private-response-sentinel\"}", Encoding.UTF8, "application/json") };
            response.Headers.Add("request-id", "offline-request-id");
            return Task.FromResult(response);
        }));
        var connection = new AzureConnection(http, Config(), (_, _) => Task.FromResult("offline-test-token"));
        try { await connection.SendAsync(HttpMethod.Get, connection.SearchUri("knowledgesources('employees-ks')"), null, CancellationToken.None); }
        catch (HttpRequestException error)
        {
            Check(calls == 1 && error.StatusCode == HttpStatusCode.TooManyRequests &&
                error.Message.Contains("offline-request-id") && !error.Message.Contains("private-response-sentinel"),
                "failed requests must not be retried or leak bodies");
            return;
        }
        throw new InvalidOperationException("SELF-TEST FAILED: HTTP failure returned success.");
    }

    private static async Task NetworkErrors()
    {
        foreach (var (message, diagnostic) in new[]
        {
            ("Request is rejected by NetworkSecurityPerimeter.", "Network Security Perimeter rejected this request."),
            ("The service is set publicNetworkAccess: Enabled.", "Public endpoint network settings rejected this request.")
        })
        {
            int calls = 0;
            using var http = new HttpClient(new FakeHandler(_ =>
            {
                calls++;
                var body = new JsonObject { ["error"] = new JsonObject { ["message"] = message + " private-response-sentinel" } };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
                { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") });
            }));
            var connection = new AzureConnection(http, Config(), (_, _) => Task.FromResult("offline-test-token"));
            try
            {
                await connection.SendAsync(HttpMethod.Get, connection.SearchUri("knowledgesources('employees-ks')"), null, CancellationToken.None);
            }
            catch (HttpRequestException error)
            {
                Check(calls == 1 && error.StatusCode == HttpStatusCode.Forbidden &&
                    error.Message.Contains(diagnostic) && !error.Message.Contains("private-response-sentinel"),
                    "network failures must be distinguished without retries or private body disclosure");
                continue;
            }
            throw new InvalidOperationException("SELF-TEST FAILED: network rejection returned success.");
        }
    }

    private static async Task Endpoint()
    {
        bool acquired = false;
        using var http = new HttpClient(new FakeHandler(_ => throw new InvalidOperationException("Unexpected request")));
        var connection = new AzureConnection(http, Config(), (_, _) => { acquired = true; return Task.FromResult("offline-test-token"); });
        try { await connection.SendAsync(HttpMethod.Get, new Uri("https://unconfigured.example/"), null, CancellationToken.None); }
        catch (InvalidOperationException)
        {
            Check(!acquired, "token must not be acquired for an unconfigured endpoint");
            return;
        }
        throw new InvalidOperationException("SELF-TEST FAILED: unconfigured endpoint was accepted.");
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
