"use strict";
(function () {
  const el = id => document.getElementById(id);
  const state = { snapshot: null, cy: null, selected: null, busy: false, impact: null, businessView: "network" };
  function text(tag, value, className) {
    const element = document.createElement(tag); element.textContent = value;
    if (className) element.className = className;
    return element;
  }
  function showError(message) { el("error").textContent = message; el("error").hidden = false; }
  function detail(label, value, code) {
    const wrapper = document.createElement("div");
    wrapper.append(text("span", label, "detail-label"), text("div", value, code ? "identifier" : ""));
    return wrapper;
  }
  function evidenceCard(evidence) {
    const card = document.createElement("article"); card.className = "evidence";
    if (evidence.url) {
      const link = document.createElement("a"); link.href = evidence.url;
      link.textContent = new URL(evidence.url).pathname.split("/").pop();
      link.target = "_blank"; link.rel = "noopener noreferrer"; card.append(link);
    } else card.append(text("strong", "No source URL returned"));
    card.append(text("blockquote", evidence.snippet || "No hydrated text was returned for this assertion."));
    const extra = document.createElement("details"); extra.append(text("summary", "Assertion identifiers and returned confidence"));
    extra.append(detail("Assertion ID", evidence.assertionId, true), detail("Chunk ID", evidence.chunkId, true),
      detail("Parent document ID", evidence.parentId, true));
    if (evidence.confidence) extra.append(text("pre", JSON.stringify(evidence.confidence, null, 2)));
    card.append(extra); return card;
  }
  function select(id) {
    const element = state.cy.getElementById(id);
    if (element.empty()) return;
    state.selected = id;
    state.cy.elements().removeClass("highlight dimmed");
    state.cy.elements().addClass("dimmed");
    const neighborhood = element.isNode() ? element.closedNeighborhood() : element.union(element.connectedNodes());
    neighborhood.removeClass("dimmed").addClass("highlight");
    const data = element.data();
    const panel = el("selection-details"); panel.replaceChildren();
    el("selection-title").textContent = data.label;
    if (element.isNode()) {
      panel.append(detail("Entity type(s) matched by GQL", data.types.join(", ")),
        detail("Actual Search entity ID", data.entityId, true), detail("Returned name(s)", data.names.join(" / ")));
      panel.append(text("h3", "Connected relationships"), text("p", "Evidence below supports these relationships; it is not a separate entity-property proof.", "muted"));
      for (const edge of element.connectedEdges()) {
        panel.append(text("h3", `${edge.source().data("label")} ${edge.data("label")} ${edge.target().data("label")}`));
        appendEvidence(panel, edge.data());
      }
    } else {
      panel.append(detail("Direction", `${element.source().data("label")} -> ${element.target().data("label")}`),
        detail("Relationship", data.label));
      appendEvidence(panel, data);
    }
    for (const button of document.querySelectorAll(".item-list button")) button.classList.toggle("active", button.dataset.id === id);
  }
  function appendEvidence(panel, data) {
    panel.append(text("p", `${data.evidence.length} returned source assertion(s)${data.evidenceBounded ? " (bounded)" : ""}.`, "muted"));
    if (!data.evidence.length) panel.append(text("p", "No assertion evidence was returned. Do not treat this view alone as source verification."));
    for (const evidence of data.evidence) panel.append(evidenceCard(evidence));
  }
  function clearSelection() {
    state.selected = null;
    if (state.cy) state.cy.elements().removeClass("highlight dimmed");
    el("selection-title").textContent = "Select an entity or relationship";
    el("selection-details").replaceChildren(text("p", "Click a node or arrow to inspect its IDs, relationships and returned source evidence."));
    for (const button of document.querySelectorAll(".item-list button")) button.classList.remove("active");
  }
  function layout() {
    if (state.impact) {
      const order = ["Incident", "Supplier", "Factory", "Component", "Product", "Customer", "Place"];
      const columns = new Map();
      for (const node of state.cy.nodes()) {
        const type = order.find(value => node.data("types").includes(value)) || "Other";
        if (!columns.has(type)) columns.set(type, []);
        columns.get(type).push(node);
      }
      let column = 0;
      const maxRows = Math.max(1, ...[...columns.values()].map(nodes => nodes.length));
      for (const type of [...order, "Other"].filter(type => columns.has(type))) {
        const nodes = columns.get(type).sort((a, b) => a.data("label").localeCompare(b.data("label")));
        nodes.forEach((node, row) => node.position({ x: column * 185, y: (row + (maxRows - nodes.length) / 2) * 112 }));
        column++;
      }
      state.cy.fit(undefined, 45); return;
    }
    const roots = state.cy.nodes().filter(node => node.data("types").includes("Person"));
    state.cy.layout({ name: "breadthfirst", directed: true, roots: roots.length ? roots : undefined,
      padding: 55, spacingFactor: 1.4, nodeDimensionsIncludeLabels: true, animate: false }).run();
    state.cy.fit(undefined, 55);
  }
  function applyFilters() {
    if (!state.snapshot) return;
    const base = state.impact ? GraphViewState.supplyChainElements(state.snapshot.elements, state.impact, state.businessView) : state.snapshot.elements;
    const visible = GraphViewState.visibleElements(base,
      { search: el("search").value, type: el("type").value, place: el("place").value });
    if (state.cy) state.cy.destroy();
    state.cy = cytoscape({ container: el("graph"), elements: structuredClone(visible), minZoom: 0.15, maxZoom: 3,
      wheelSensitivity: 0.2, layout: { name: "preset" }, style: [
        { selector: "node", style: { "background-color": "#76879b", "border-color": "#ffffff", "border-width": 3,
          "label": "data(label)", "color": "#172b44", "font-family": "Segoe UI, Arial", "font-size": 13,
          "font-weight": 600, "text-valign": "bottom", "text-margin-y": 10, "text-wrap": "wrap", "text-max-width": 155,
          "width": 54, "height": 54 } },
        { selector: "node", style: { "background-color": node => GraphViewState.colorForType(node.data("types")[0]),
          "shape": node => node.data("types").includes("Incident") ? "diamond" : node.data("types").includes("Factory") ? "round-rectangle" : "ellipse" } },
        { selector: "edge", style: { "width": 2.5, "line-color": "#91a7c3", "target-arrow-color": "#91a7c3",
          "target-arrow-shape": "triangle", "curve-style": "bezier", "label": "data(label)", "font-size": 11,
          "font-family": "Segoe UI, Arial", "color": "#3b5679", "text-background-color": "#ffffff",
          "text-background-opacity": 1, "text-background-padding": "5px", "text-rotation": "autorotate" } },
        { selector: ".dimmed", style: { opacity: 0.2 } },
        { selector: ".highlight", style: { "border-color": "#153b72", "line-color": "#155dcc", "target-arrow-color": "#155dcc", "z-index": 10 } }
      ] });
    state.cy.on("tap", "node, edge", event => select(event.target.id()));
    state.cy.on("tap", event => { if (event.target === state.cy) clearSelection(); });
    layout(); clearSelection();
    el("empty").hidden = visible.length > 0;
    el("visible-count").textContent = `${state.cy.nodes().length} entities / ${state.cy.edges().length} relationships visible`;
    for (const [list, collection] of [["entity-list", state.cy.nodes()], ["edge-list", state.cy.edges()]]) {
      const target = el(list); target.replaceChildren();
      for (const element of collection) {
        const name = element.isNode() ? `${element.data("label")} (${element.data("types").join(", ")})`
          : `${element.source().data("label")} -> ${element.data("label")} -> ${element.target().data("label")}`;
        const button = text("button", name); button.type = "button"; button.dataset.id = element.id();
        button.addEventListener("click", () => select(element.id())); target.append(button);
      }
    }
  }
  function renderBusiness() {
    const elements = state.snapshot.elements;
    const nodes = elements.filter(element => !GraphViewState.isEdge(element));
    const incidents = nodes.filter(element => element.data.types.includes("Incident"));
    const supplyChain = incidents.length > 0 && nodes.some(element => element.data.types.includes("Factory")) &&
      nodes.some(element => element.data.types.includes("Component"));
    el("business").hidden = !supplyChain;
    document.body.classList.toggle("supply-chain", supplyChain);
    el("viewer-title").textContent = supplyChain ? "Supply-chain disruption explorer" : "Explore the knowledge graph";
    el("viewer-subtitle").textContent = supplyChain ? "Factory disruption. Customer exposure. Evidence-backed sourcing candidates." : "Real entities. Stored relationships. Traceable evidence.";
    if (!supplyChain) { state.impact = null; state.businessView = "network"; return; }
    replaceOptions("incident", incidents.map(element => [element.data.id, element.data.label]), "Choose an incident");
    if (!el("incident").value) el("incident").value = incidents[0].data.id;
    state.impact = GraphViewState.supplyChainImpact(elements, el("incident").value);
    const counts = el("impact-counts"); counts.replaceChildren();
    for (const [ids, label] of [[state.impact.factories, "Reported factories"], [state.impact.components, "Exposed components"],
      [state.impact.products, "Potentially affected products"], [state.impact.customers, "Potentially affected customers"],
      [state.impact.suppliers, "Approved sourcing candidates"]]) {
      const card = document.createElement("div"); card.append(text("strong", ids.length), text("span", label)); counts.append(card);
    }
    const results = el("impact-results"); results.replaceChildren();
    const byId = new Map(nodes.map(element => [element.data.id, element.data]));
    for (const [ids, label] of [[state.impact.products, "Products with a dependency path"],
      [state.impact.customers, "Customers purchasing those products"], [state.impact.suppliers, "Approved candidates at other factories"]]) {
      const group = document.createElement("div"); group.append(text("h3", label));
      if (!ids.length) group.append(text("p", "No matching path found in this loaded snapshot.", "muted"));
      for (const id of ids) {
        const button = text("button", byId.get(id).label); button.type = "button";
        button.addEventListener("click", () => { changeBusinessView("alternatives"); select(id); }); group.append(button);
      }
      results.append(group);
    }
    updateBusinessButtons();
  }
  function updateBusinessButtons() {
    for (const view of ["network", "impact", "alternatives"]) el("show-" + view).setAttribute("aria-pressed", String(state.businessView === view));
  }
  function changeBusinessView(view) {
    state.businessView = view;
    el("search").value = ""; el("type").value = ""; el("place").value = "";
    updateBusinessButtons(); applyFilters();
  }
  function replaceOptions(id, entries, prompt) {
    const select = el(id), before = select.value; select.replaceChildren(new Option(prompt, ""));
    for (const [value, label] of entries) select.append(new Option(label, value));
    select.value = entries.some(entry => entry[0] === before) ? before : "";
  }
  function render(snapshot) {
    if (!Array.isArray(snapshot.elements) || !Array.isArray(snapshot.queries) || !Array.isArray(snapshot.warnings))
      throw new Error("The server did not return a valid graph snapshot.");
    state.snapshot = snapshot;
    document.body.classList.remove("stale"); el("error").hidden = true;
    el("node-count").textContent = snapshot.nodeCount; el("edge-count").textContent = snapshot.edgeCount;
    el("source-count").textContent = snapshot.sourceDocumentCount;
    el("status").textContent = `Read from Search: ${new Date(snapshot.fetchedAt).toLocaleString()} | ${snapshot.sourceName} | Not automatically refreshed`;
    el("scope").textContent = snapshot.scope;
    const nodes = snapshot.elements.filter(element => !GraphViewState.isEdge(element));
    replaceOptions("place", nodes.filter(element => element.data.types.includes("Place")).map(element => [element.data.id, element.data.label]).sort((a,b) => a[1].localeCompare(b[1])), "All places");
    const types = [...new Set(nodes.flatMap(element => element.data.types))].sort();
    replaceOptions("type", types.map(type => [type, type]), "All types");
    const legend = el("legend"); legend.replaceChildren();
    for (const type of types) {
      const entry = text("span", type), dot = document.createElement("i"); dot.style.backgroundColor = GraphViewState.colorForType(type);
      entry.prepend(dot); legend.append(entry);
    }
    legend.append(text("span", "Arrows show stored relationship direction"));
    renderBusiness();
    const metadata = el("metadata"); metadata.replaceChildren();
    for (const [key, value] of [["Search endpoint", snapshot.searchEndpoint], ["Knowledge source", snapshot.sourceName],
      ["Graph index", snapshot.graphIndex], ["Graph name", snapshot.graphName], ["Search API", snapshot.apiVersion],
      ["Row bound", `${snapshot.rowLimitPerRelationship} per ontology relationship`]]) metadata.append(text("dt", key), text("dd", value));
    const queries = el("queries"); queries.replaceChildren();
    for (const query of snapshot.queries) queries.append(text("h3", query.relationship), text("pre", query.gql));
    el("warnings").replaceChildren(...snapshot.warnings.map(warning => text("li", warning)));
    el("warnings-section").hidden = snapshot.warnings.length === 0;
    applyFilters();
  }
  async function load(refresh) {
    if (state.busy) return;
    state.busy = true; el("refresh").disabled = true;
    el("refresh").textContent = refresh ? "Reading Search..." : "Loading...";
    try {
      const response = await fetch(refresh ? "/api/refresh" : "/api/graph",
        refresh ? { method: "POST", headers: { "X-Graph-Viewer": "1" } } : { cache: "no-store" });
      if (!response.ok) {
        const body = await response.text();
        let message = `Graph read failed: HTTP ${response.status}.`;
        try { const error = JSON.parse(body); if (typeof error.error === "string") message = error.error; }
        catch (parseError) { if (!(parseError instanceof SyntaxError)) throw parseError; }
        throw new Error(message);
      }
      render(await response.json());
    } catch (error) {
      document.body.classList.add("stale");
      showError(`${error.message}${state.snapshot ? " Showing the previous snapshot, NOT a refreshed result." : " No graph has been loaded."}`);
      el("status").textContent = state.snapshot ? `Last successful read: ${new Date(state.snapshot.fetchedAt).toLocaleString()} (refresh failed)` : "Graph load failed.";
    } finally { state.busy = false; el("refresh").disabled = false; el("refresh").textContent = "Refresh from Search"; }
  }
  el("refresh").addEventListener("click", () => load(true));
  el("search").addEventListener("input", applyFilters);
  el("type").addEventListener("change", applyFilters);
  el("place").addEventListener("change", applyFilters);
  el("incident").addEventListener("change", () => { renderBusiness(); changeBusinessView(state.businessView); });
  for (const view of ["network", "impact", "alternatives"]) el("show-" + view).addEventListener("click", () => changeBusinessView(view));
  el("fit").addEventListener("click", () => { if (state.cy) state.cy.fit(undefined, 55); });
  el("reset").addEventListener("click", () => changeBusinessView("network"));
  window.addEventListener("resize", () => { if (state.cy) { state.cy.resize(); state.cy.fit(undefined, 55); } });
  load(false);
})();
