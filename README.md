# Portable Foundry IQ entity-graph demos (.NET 10)

Reproduce the employee and supply-chain demos from this clone in a **new, dedicated GraphDemo resource group** in your subscription. No ignored local snapshots, plugin runtime, Fabric workspace, SDK packages, or second graph database are required.

The application uses .NET 10 built-in HTTP, Azure CLI Entra tokens kept in memory, and Search REST **2026-11-01-preview**. Search stores the managed graph and chunks; GPv2 Storage stores documents and reprocessing caches. The bundled Cytoscape.js viewer is local and read-only. Source documents are fictional.

## 1. Clone the public repository

No enterprise Git access is required to clone this public source. Azure authentication and permissions are separate prerequisites for deployment; never put tokens in URLs or config files.

```powershell
git clone https://github.com/DixitArora-MSFT/KnowledgeGraph-Demo.git
Set-Location .\KnowledgeGraph-Demo
```

All subsequent commands run **from this repository root**, not the original author's machine path. For a second terminal, open a terminal in the same clone. Do not copy somebody else's ignored local configs or deployment inventory.

## 2. Check local prerequisites (no Azure calls)

- PowerShell **7.2 or newer** (`pwsh`) for provisioning/setup/tests, including .NET's SHA256 HashData API. Do not run deployment in Windows PowerShell 5.1. Presentation launchers remain compatible with Windows PowerShell 5.1 and PowerShell 7.
- .NET **10 SDK** (includes .NET and ASP.NET Core 10 runtimes).
- Git and an existing Azure CLI with current Entra token support (`expires_on`).
- Existing Bicep CLI for infrastructure compilation (or Azure CLI with Bicep already installed).
- Node/npm only for developer viewer tests, **not** to run the bundled viewer.

```powershell
$PSVersionTable.PSVersion
dotnet --version
dotnet build -c Release --verbosity quiet -warnaserror
dotnet .\bin\Release\net10.0\EntityGraphDemo.dll self-test
.\Test-ShowDemo.ps1
.\Test-Setup.ps1
dotnet .\bin\Release\net10.0\EntityGraphDemo.dll plan --config .\demo.example.json
dotnet .\bin\Release\net10.0\EntityGraphDemo.dll plan --config .\supply-chain.example.json --ontology .\data\supply-chain\ontology.json
```

These are offline checks; fixtures are not live evidence. The project has no NuGet package dependencies. Do not use any command other than `plan` or `self-test` against placeholder configs.

## 3. Select Azure scope and obtain approval

Have the customer administrator confirm:

1. The target tenant/subscription and a **nonexistent GraphDemo group**. The fixed group name is an intentional application/provisioning safety boundary; use a separate subscription if it already exists. The script refuses group reuse and existing local configs/inventory.
2. Eligibility for graph-enabled **Serverless Search** and **2026-11-01-preview** in the chosen region. **Not all regions/subscriptions support graph preview.** Provider registration and preview enrollment must be arranged by the administrator before deployment.
3. Availability/quota for all three model/version/SKU/capacity combinations below. Capacity is throughput allocation, **not a spending cap**. GlobalStandard processing is not a promise of in-region processing.
4. Permission to create the subscription deployment/group/resources and the exact scoped role assignments. Use an authorized signed-in **user**: `Deploy.ps1` resolves that user's object ID, not a service principal. It does not sign in or change the selected subscription.
5. Approved network paths from the operator to Search/Storage, and from Search to Blob, Table and models. The fresh templates use **public, Entra-authenticated endpoints**, not private-only connectivity. Keys and anonymous Blob access remain disabled.
6. Azure Policy compliance. Policies can reject these defaults or enforce different networking. Stop and have the administrator review/customize the templates/connectivity/DNS before provisioning. **No policy exemption/bypass, firewall weakening, or automatic perimeter workaround is included.**

When authorized, the customer signs in and selects their scope (these commands are **not** part of the offline checks):

```powershell
$TenantId = '<customer-tenant-guid>'
$SubscriptionId = '<customer-subscription-guid>'
$Location = 'westus3' # recorded example only; confirm preview + model availability here
az login --tenant $TenantId
az account set --subscription $SubscriptionId
az account show --subscription $SubscriptionId --query '{tenant:tenantId,subscription:id,name:name}' --output json
```

The app pins token acquisition to the configured subscription. All source/cache/model accounts must be in that subscription's GraphDemo group. No application command changes login, networking, quota or RBAC.

## 4. Review infrastructure and model profiles

Fresh deployment uses **only `infra\main.bicep` and `infra\resources.bicep`**. It creates one keyless GPv2 Storage account (Blob soft delete enabled before ingestion, versioning/HNS disabled), two private-access Blob containers, managed-identity Search and an AIServices model account.

| Purpose | Deployment | Recorded working model | Version | SKU / capacity |
|---|---|---|---|---|
| Ingestion/extraction | chat | gpt-5.6-luna | 2026-07-09 | GlobalStandard / 10 |
| Native retrieval (Responses-supported profile) | chat-responses | gpt-6-luna | 2026-09-22 | GlobalStandard / 100 |
| Embeddings | embedding | text-embedding-3-small | 1 | GlobalStandard / 120 |

These are recorded working defaults, **not universal availability guarantees**. Retrieval uses its own deployment/model binding in each KB; ingestion continues using chat. The native Search service selects the supported Responses path for that retrieval profile; the client does not invent an OpenAI API identifier or orchestrate an LLM-to-GQL fallback.

All model names, versions, deployment names, SKUs and capacities are parameters. If needed, copy `infra\models.example.parameters.json` to `models.local.json`, change only administrator-confirmed model settings, and pass `-ModelParametersFile .\models.local.json`. Only model parameters are accepted; deployment names must be distinct and capacities positive integers. The generated runtime configs reflect the chosen names/models; versions/capacities belong to infrastructure, not runtime JSON.

RBAC created by the fresh templates:

| Identity | Scope | Role |
|---|---|---|
| Search system-assigned identity | Shared source/cache Storage account | Storage Blob Data Contributor + Storage Table Data Contributor |
| Search system-assigned identity | Model account | Cognitive Services OpenAI User |
| Operator user | Each of the two source containers | Storage Blob Data Contributor |
| Operator user | Search service | Search Service Contributor + Search Index Data Contributor |

Administrator grant authority is required for these assignments. Reconcile already sufficient inherited/custom permissions during review. RBAC does not bypass network controls. Shared Storage is intentional; **each source creates its own cache artifacts**, outside the two ingested source containers. Graph-derived information does not automatically inherit document-level source permissions; do not add confidential documents without an authorization design.

**Historical networking is not a deployment recipe.** `infra\historical\*.bicep` preserves intermediate perimeter stages, not the final working topology. `Configure-Perimeter.ps1` is disabled before any calls. Do not apply those templates: they could restore the rejected Search/model perimeter. The original demonstration eventually used public authenticated Search/models and a separately approved Storage-only NSP. A customer's policies may require a separately designed networking solution; the fresh defaults do not reproduce that customer's policy decisions or claim private routing.

## 5. Provision once (Azure writes and ongoing resource costs)

Review the templates, role assignments, chosen region/models and costs before approving:

```powershell
.\Deploy.ps1 -SubscriptionId $SubscriptionId -Location $Location -Approve
# Optional, instead of the command above:
# .\Deploy.ps1 -SubscriptionId $SubscriptionId -Location $Location -ResourceSuffix 'abcd1234' -ModelParametersFile .\models.local.json -Approve
```

`-Location` defaults to westus3. `-ResourceSuffix` optionally selects eight lowercase letters/digits for globally unique names; otherwise a subscription-scoped deterministic suffix preserves prior behavior. The group remains GraphDemo. A name collision is a failure, not permission to reuse unrelated resources.

The script saves **demo.local.json**, **supply-chain.local.json**, and **deployment.local.json** from deployment outputs, then reads actual Storage public/keyless settings back. It does **not** upload documents, create sources/KBs, invoke models, or apply historical perimeter templates. Inspect all three files and actual deployed settings before continuing. Partial/uncertain deployment or policy-altered settings fail explicitly; inspect the retained subscription deployment `graphdemo-entity-graph` and inventory rather than rerunning or deleting blindly.

If connecting separately provisioned approved resources instead, copy **both** placeholder templates to the corresponding `*.local.json` names and fill them from your resource outputs. Both source containers, all deployments, network paths and RBAC above must already exist. Never copy a real endpoint or tenant setting from a historical presentation example. Configs must keep the profile names below; omitted retrieval overrides remain supported for old configs, but fresh setup deliberately requires a separate retrieval binding.

## 6. Review both dataset plans (offline)

```powershell
.\Setup-Demo.ps1 -Profile Employee
.\Setup-Demo.ps1 -Profile SupplyChain
```

Without `-Approve`, setup only prints the actual C# source/KB request plan. Inspect the selected ontology, model bindings, cache and container. This cannot prove live access.

| Profile | Committed corpus / ontology | Container | Source / graph / KB |
|---|---|---|---|
| Employee | data\avery.txt + data\roster.txt / data\ontology.json | employee-documents | employees-ks / employees / employees-kb |
| SupplyChain | 18 top-level text files in data\supply-chain\documents / data\supply-chain\ontology.json | supply-chain-documents | supply-chain-ks / supply-chain / supply-chain-kb |

No ignored source snapshots are used. Employee upload selects exactly its two documents; supply-chain upload selects only nonempty top-level `.txt` documents, never the ontology or nested files. The supply-chain profile and outputs never replace employee data/config/evidence.

## 7. Build the employee source, cache, graph and KB

**Explicit write and model-billed extraction boundary:**

```powershell
.\Setup-Demo.ps1 -Profile Employee -Approve
```

This runs the existing C# commands: offline `plan`, create-only `upload-sample`, create-only `create-source --ontology .\data\ontology.json`, `wait`, `query-graph`, `export-graph`, then create-only `create-kb`. Source creation starts managed ingestion, including extraction/embedding model charges; do not run it during a presentation.

`wait` checks real status every 15 seconds for at most 20 minutes: no active synchronization, a completed end time and **zero failed items** are required. Other CLI commands have a five-minute total bound and 120-second HTTP timeout. HTTP failures are surfaced without automatic retries. Source creation success or `synchronizationStatus: active` is not proof of completed extraction.

Expected: **Avery Chen -> Contoso Robotics -> Seattle** with hydrated source evidence; baseline **6 entities / 4 directed relationships / 2 evidence documents**. Setup rejects smaller or ungrounded results, saves `employee-graph.local.json`, and reads the created KB's actual source/retrieval binding back. These checks are a readiness gate, not a guarantee of extraction completeness.

## 8. Build the supply-chain source, cache, graph and KB

**Separate explicit write and model-billed extraction boundary:**

```powershell
.\Setup-Demo.ps1 -Profile SupplyChain -Approve
```

This uses `upload-documents --documents .\data\supply-chain\documents`, `create-source --ontology .\data\supply-chain\ontology.json`, `wait`, ontology-driven `export-graph`, then `create-kb`. All write commands receive `--confirm-writes`. Its source has a reprocessing-enabled cache from creation, independent of the employee source/cache ID. The graph stays in Search.

Baseline: **35 entities / 52 relationships / 18 evidence documents**. Setup rejects smaller results or relationships lacking hydrated snippets/URLs, and saves only this profile's `supply-chain-graph.local.json`. Count checks alone do not prove the intended business paths: use the viewer to verify the Penang incident's factory -> components -> products -> customers and the separately approved alternative suppliers.

Extraction is model-based and may omit relationships even with zero failed items. If verification fails, inspect the real status, source documents, ontology and generated-indexer errors; do not fill missing graph edges by hand or substitute saved answers. Correcting data/reprocessing needs separate approval and may incur more charges. Never run the entire setup again blindly after partial success: uploads/sources/KBs use `If-None-Match: *` and intentionally refuse overwrites.

## 9. Verify native questions (separate model charges)

Only after both setups pass and query charges are approved:

```powershell
.\Show-Demo.ps1
.\Show-SupplyChain.ps1
# Optional employee question (another model-billed request):
.\Show-Demo.ps1 -Question 'Which people work for organizations located in Austin?'
```

Each launcher makes a **real native KB retrieve request**; Search can make multiple upstream model calls. The default employee question should return Avery/Contoso/Seattle; supply-chain asks which products/customers depend on the factory affected by **Penang Flood Disruption SC-2026-017**. Expect generated graphSearch GQL, nonempty rows and hydrated references to the correct corpus. Missing evidence, native failures and generic-only answers fail explicitly. No saved result is used as a live answer.

Employee results go to `retrieval.local.json`; supply-chain results go to `supply-chain-retrieval.local.json`. Prior evidence is not overwritten on a failed request. A successful offline test, direct graph read, or KB creation does not prove a live native model request will work; verify this step in the customer's environment.

## 10. Run the local read-only viewers

```powershell
.\Show-Graph.ps1
# In a second terminal at this clone's root:
.\Show-SupplyChainGraph.ps1
```

Open **http://127.0.0.1:5087/** (employee) and **http://127.0.0.1:5088/** (supply-chain). Keep terminals open; Ctrl+C stops each server. Both accept `-Port` if needed; use the corresponding URL. Stop viewers before rebuilding the Release output on Windows.

The backend reads the configured source's real graph-index name and inline ontology, then issues bounded direct GQL reads. It neither invokes a model nor writes Azure resources. Search usage still applies. Tokens stay server-side; the pinned Cytoscape bundle is local, with no CDN. Filtering/page reloads use the current server snapshot; only explicit Refresh rereads Search. Failed refreshes clearly mark the retained prior snapshot.

The viewer displays up to 500 rows per ontology relationship (501 queried to detect overflow), with bounded hydrated evidence and visible warnings. It does not export isolated entities or literal attributes. Employee **Focus on a place** shows Seattle/Austin branches. Supply-chain **Trace incident impact** should show 11 entities/13 relationships; **Compare approved alternatives** should show 15/19. These are local traversals of returned edges, not generated business conclusions. Capability without approval is not an approved alternative; inventory/spare capacity/shipping delays are not established. Click edges to verify source snippets. Direct Blob links still require authorization.

The HTML guide is presentation material with **historical snapshot** examples, not customer configuration. Use this README and fresh template outputs for setup.

## 11. Troubleshoot without silent retries or changes

| Failure | Action |
|---|---|
| Git clone fails | Confirm the public repository URL, Git installation and network/proxy access; Azure sign-in is not required to clone. |
| Graph preview/model unsupported or insufficient capacity | Administrator verifies region, subscription eligibility and each exact model/version/SKU/quota. Change parameters only after approval; do not auto-select a guessed model or request quota automatically. |
| Group/config exists or a create-only operation fails | Inspect ownership and the previous operation's outcome. Do not overwrite or reset. For a partial source setup, run the matching `status`/`wait` read commands below before deciding the next approved step. |
| 401/403 | Check tenant/subscription, actual caller, token audience, effective scoped RBAC and network diagnostics. Assignment creation alone is not effective-access proof. Do not fall back to keys or broaden rules. |
| NSP/firewall/policy denial or timeout | Review actual resource settings, both Blob and Table paths, DNS and approved customer connectivity. Historical Search/model perimeter stages are not a fix. No policy bypass is provided. |
| Native 502 with upstream 429 | Review model/service diagnostics and deployment throughput. The historical Responses profile needed capacity 100; it is not guaranteed sufficient for every workload. Do not retry repeatedly or change quota/capacity automatically. |
| Ingestion timeout/failures or incomplete graph | Read actual source status and generated-resource names; inspect its generated indexer status/errors in Search. A zero failed-item count can still accompany missing relationships or projection warnings. Resume bounded reads after diagnosis; no automatic reset/replay is provided. |
| Native question lacks graph rows/evidence | Inspect returned activity/references and actual KB binding. Confirm separate retrieval profile and successful source extraction; generic text is not verification. |
| Viewer unavailable or stale | Confirm ready message/port, SDK/runtime, signed-in identity, graph readiness and selected profile. Explicit Refresh reads Search only; it does not ingest changed documents. |

```powershell
# Read-only diagnostics; choose the correct config for the affected profile:
dotnet .\bin\Release\net10.0\EntityGraphDemo.dll status --config .\supply-chain.local.json
dotnet .\bin\Release\net10.0\EntityGraphDemo.dll wait --config .\supply-chain.local.json
dotnet .\bin\Release\net10.0\EntityGraphDemo.dll export-graph --config .\supply-chain.local.json
```

`query-graph` is intentionally employee-specific. Use ontology-driven `export-graph` for supply-chain. For an approved ontology change use `update-ontology --config <profile> --ontology <revised-file> --confirm-writes`: it requires an idle source, its original reprocessing cache and an ETag, preserves unrelated configuration and never guesses a generated index. An accepted update is not proof of replay; verify a **new synchronization after the change** and its relationships. A prior end time is not sufficient.

## 12. Costs, cleanup and developer validation

Live costs include Search compute/storage, Storage operations/capacity, extraction/embedding/query model usage and any customer-added logging/networking. Capacity allocation is not a budget. A managed source may schedule future incremental ingestion (the historical generated indexer used P1D); inspect the actual generated schedule. Cache reuse does not make replay free.

Retain `deployment.local.json`, each source's returned generated-resource/cache IDs, created KB names, and both profile configs for ownership/recovery. Inspect all dependent KBs before approving source removal. Cache artifacts may outlive their source. Delete only approved demo-owned assets after reviewing consequences; delete GraphDemo only if **every** resource is exclusively demo-owned and deletion is approved. No script automatically cleans up Azure or changes networking. Ignored local files are recovery information, not required clone content; build output/logs/runtime evidence stay out of Git.

Offline regression checks:

```powershell
dotnet build -c Release --verbosity quiet -warnaserror
dotnet .\bin\Release\net10.0\EntityGraphDemo.dll self-test
.\Test-ShowDemo.ps1
.\Test-Setup.ps1
# If the existing Bicep CLI is on PATH; no restore or cloud calls:
bicep build .\infra\main.bicep --no-restore --stdout | Out-Null
# Developer-only viewer checks, with existing dependencies:
Push-Location .\viewer
npm test
Pop-Location
git diff --check
```

If viewer tests report missing dependencies, restore the pinned lockfile with `npm ci --ignore-scripts --no-audit --no-fund`, then rerun. No Node installation or frontend build is required for normal demo operation. PowerShell tests use isolated project-local folders and mock all Azure/model-bound commands.

Historical context: the original employee snapshot used employees-clean-kb after failed native Chat Completions/NSP experiments; the successful native Responses binding was chat-responses/gpt-6-luna. The supply-chain snapshot reached 35/52/18 after clarifying two documents that initially lost eight relationships. Those snapshots and their machine-specific resources are **not** fresh customer defaults or proof that this customer's deployment has succeeded.
