using System.Text.Json;
using System.Text.Json.Nodes;
using EntityGraphDemo;

try
{
    return await RunAsync(args);
}
catch (Exception error) when (error is ArgumentException or IOException or JsonException or
    HttpRequestException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine($"ERROR: {error.Message}");
    return 1;
}

static async Task<int> RunAsync(string[] args)
{
    if (args.Length == 0 || args[0] is "help" or "--help")
    {
        Console.WriteLine("Entity Graph demo (.NET 10; Search API 2026-11-01-preview)");
        Console.WriteLine("Commands: plan, self-test, upload-sample, upload-documents, create-source, status, wait, create-kb, query-graph, export-graph, ask, update-ontology, view-graph");
        Console.WriteLine("Options: --config <file>, --confirm-writes, --ontology <file>, --documents <folder> (upload-documents only), --question <text>, --port <1024-65535> (view-graph only)");
        Console.WriteLine("plan and self-test are offline. Live commands require configured Azure resources and Azure CLI sign-in.");
        return 0;
    }
    string command = args[0];
    if (command == "self-test") return await SelfTests.RunAsync();
    var supported = new[] { "plan", "upload-sample", "upload-documents", "create-source", "status", "wait", "create-kb", "query-graph", "export-graph", "ask", "update-ontology", "view-graph" };
    if (!supported.Contains(command)) throw new ArgumentException($"Unknown command: {command}. Run help.");
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    bool confirm = false;
    for (int i = 1; i < args.Length; i++)
    {
        string option = args[i];
        if (option == "--confirm-writes") { confirm = true; continue; }
        if (option is not ("--config" or "--ontology" or "--question" or "--port" or "--documents") || i + 1 >= args.Length || args[i + 1].StartsWith("--"))
            throw new ArgumentException($"Unknown option or missing value: {option}");
        if (!options.TryAdd(option, args[++i])) throw new ArgumentException($"Duplicate option: {option}");
    }
    var config = DemoConfig.Load(options.GetValueOrDefault("--config") ?? Path.Combine(AppContext.BaseDirectory, "demo.example.json"));
    config.Validate(live: command != "plan");
    if (options.ContainsKey("--documents") && command != "upload-documents")
        throw new ArgumentException("--documents is supported only by upload-documents.");
    if (options.ContainsKey("--port") && command != "view-graph")
        throw new ArgumentException("--port is supported only by view-graph.");
    if (command == "view-graph")
    {
        if (!int.TryParse(options.GetValueOrDefault("--port", "5087"), out int port) || port is < 1024 or > 65535)
            throw new ArgumentException("Use a viewer port from 1024 to 65535.");
        await GraphViewer.RunAsync(config, port);
        return 0;
    }
    string ontologyPath = options.GetValueOrDefault("--ontology") ?? Path.Combine(AppContext.BaseDirectory, "data", "ontology.json");
    var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
    if (command == "plan")
    {
        Console.WriteLine("OFFLINE REQUEST PREVIEW ONLY. No Azure resource or model call is made.");
        Console.WriteLine("Resource group: GraphDemo. Infrastructure must be provisioned separately after approval.");
        Console.WriteLine("Requires: graph-capable Search, source and cache GPv2 Storage, chat and embedding deployments, managed identity/RBAC.");
        Console.WriteLine($"Source: {config.SourceDescription} Container: {config.Container}.");
        Console.WriteLine("Costs: Search storage/compute, Storage operations/capacity, and model tokens; amounts are not yet estimated.");
        Console.WriteLine("Knowledge source request:");
        Console.WriteLine(Requests.Source(config, Requests.Ontology(ontologyPath)).ToJsonString(jsonOptions));
        Console.WriteLine("Knowledge base request:");
        Console.WriteLine(Requests.KnowledgeBase(config).ToJsonString(jsonOptions));
        Console.WriteLine("Direct GQL request (no query-planning model call):");
        Console.WriteLine(Requests.GraphQuery().ToJsonString(jsonOptions));
        return 0;
    }
    if (command is "upload-sample" or "upload-documents" or "create-source" or "create-kb" or "update-ontology")
        if (!confirm) throw new ArgumentException("This command changes Azure resources/content and can incur charges. Review plan and pass --confirm-writes explicitly.");
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(command == "wait" ? 20 : 5));
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(120) };
    var connection = new AzureConnection(http, config, AzureConnection.CliTokens(config));
    var ct = timeout.Token;
    string sourcePath = $"knowledgesources('{config.SourceName}')";
    string kbPath = $"knowledgebases('{config.KnowledgeBaseName}')";
    Task<JsonObject> GetSource() => connection.SendAsync(HttpMethod.Get, connection.SearchUri(sourcePath), null, ct);
    Task<JsonObject> GetStatus() => connection.SendAsync(HttpMethod.Get, connection.SearchUri(sourcePath + "/status"), null, ct);
    async Task RequireReady()
    {
        if (!Requests.Finished(await GetStatus()))
            throw new InvalidOperationException("Ingestion is not complete. Run wait before querying or creating the knowledge base.");
    }
    switch (command)
    {
        case "upload-documents":
            if (!options.TryGetValue("--documents", out string? folder))
                throw new ArgumentException("Pass --documents with the approved folder of text documents.");
            foreach (string file in CorpusFiles.TextDocuments(folder))
            {
                string name = Path.GetFileName(file);
                await connection.SendAsync(HttpMethod.Put,
                    new Uri($"https://{config.StorageAccount}.blob.core.windows.net/{config.Container}/{Uri.EscapeDataString(name)}"),
                    null, ct, createOnly: true, blobText: await File.ReadAllTextAsync(file, ct));
                Console.WriteLine($"Created {name}; existing blobs are never overwritten.");
            }
            break;
        case "upload-sample":
            foreach (string name in new[] { "roster.txt", "avery.txt" })
            {
                await connection.SendAsync(HttpMethod.Put,
                    new Uri($"https://{config.StorageAccount}.blob.core.windows.net/{config.Container}/{name}"),
                    null, ct, createOnly: true, blobText: await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "data", name), ct));
                Console.WriteLine($"Created {name}; existing blobs are never overwritten.");
            }
            break;
        case "create-source":
            Console.WriteLine((await connection.SendAsync(HttpMethod.Put, connection.SearchUri(sourcePath),
                Requests.Source(config, Requests.Ontology(ontologyPath)), ct, createOnly: true)).ToJsonString(jsonOptions));
            Console.WriteLine("Creation submitted; this is not proof extraction is complete. Run wait.");
            break;
        case "status":
            Console.WriteLine((await GetStatus()).ToJsonString(jsonOptions));
            break;
        case "wait":
            while (!Requests.Finished(await GetStatus()))
            {
                Console.WriteLine("Ingestion is not complete; checking again in 15 seconds (20-minute total limit).");
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
            var readySource = await GetSource();
            Console.WriteLine("Synchronization finished with zero failed items. Verify relationships with query-graph.");
            Console.WriteLine(readySource["azureBlobParameters"]?["createdResources"]?.ToJsonString(jsonOptions)
                ?? throw new InvalidOperationException("Generated resource names have not appeared. Inspect source status."));
            break;
        case "create-kb":
            await RequireReady();
            Console.WriteLine((await connection.SendAsync(HttpMethod.Put, connection.SearchUri(kbPath),
                Requests.KnowledgeBase(config), ct, createOnly: true)).ToJsonString(jsonOptions));
            Requests.VerifyKnowledgeBase(config, await connection.SendAsync(HttpMethod.Get,
                connection.SearchUri(kbPath), null, ct));
            Console.WriteLine("Knowledge-base source and retrieval model binding read back successfully. No question was asked.");
            break;
        case "query-graph":
            await RequireReady();
            var source = await GetSource();
            string graph = source["azureBlobParameters"]?["createdResources"]?["graphIndex"]?.GetValue<string>()
                ?? throw new InvalidOperationException("Search has not returned createdResources.graphIndex; never guess the graph index name.");
            string encodedGraph = Uri.EscapeDataString(graph.Replace("'", "''", StringComparison.Ordinal));
            var graphResult = await connection.SendAsync(HttpMethod.Post,
                connection.SearchUri($"indexes('{encodedGraph}')/docs/search.graph"), Requests.GraphQuery(), ct);
            Console.WriteLine(graphResult.ToJsonString(jsonOptions));
            Requests.VerifySampleGraph(graphResult);
            Console.WriteLine("Verified Avery Chen / Contoso Robotics / Seattle with hydrated source evidence.");
            break;
        case "export-graph":
            await RequireReady();
            Console.WriteLine((await new GraphViewData(config, connection).LoadAsync(ct)).ToJsonString(jsonOptions));
            break;
        case "ask":
            await RequireReady();
            string question = options.GetValueOrDefault("--question") ?? Requests.Question;
            if (string.IsNullOrWhiteSpace(question)) throw new ArgumentException("Question cannot be blank.");
            Console.WriteLine("This invokes the knowledge base query model and incurs model charges.");
            var retrieval = await connection.SendAsync(HttpMethod.Post, connection.SearchUri(kbPath + "/retrieve"),
                Requests.Retrieve(config, question), ct);
            Console.WriteLine(retrieval.ToJsonString(jsonOptions));
            Requests.VerifyRetrieval(config, retrieval);
            break;
        case "update-ontology":
            if (!options.ContainsKey("--ontology")) throw new ArgumentException("Pass --ontology with the revised JSON-LD file.");
            var ontology = Requests.Ontology(ontologyPath);
            var status = await GetStatus();
            if (status["currentSynchronizationState"] is JsonObject { Count: > 0 })
                throw new InvalidOperationException("Wait until active synchronization finishes before changing ontology.");
            var existing = await GetSource();
            var update = Requests.UpdateOntology(existing, ontology);
            Console.WriteLine((await connection.SendAsync(HttpMethod.Put, connection.SearchUri(sourcePath),
                update.Body, ct, etag: update.Etag)).ToJsonString(jsonOptions));
            Console.WriteLine("Ontology update accepted, not yet validated. Monitor status and verify new relationships before using them.");
            break;
    }
    return 0;
}
