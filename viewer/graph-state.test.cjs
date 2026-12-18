"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const cytoscape = require("cytoscape");
const { visibleElements, isEdge } = require("./graph-state.js");
const node = (id, label, type) => ({ data: { id, entityId: id, label, names: [label], types: [type] } });
const edge = (id, source, target, label) => ({ data: { id, source, target, label,
  evidence: [{ assertionId: id + "-assertion", snippet: "<script>literal text</script>", confidence: { edge: 0 } }] } });
const elements = [node("p1", "Same name", "Person"), node("p2", "Same name", "Person"),
  node("o1", "Company A", "Organization"), node("o2", "Company B", "Organization"),
  node("c1", "City A", "Place"), node("c2", "City B", "Place"),
  edge("e1", "p1", "o1", "worksFor"), edge("e2", "p2", "o2", "worksFor"),
  edge("e3", "o1", "c1", "locatedIn"), edge("e4", "o2", "c2", "locatedIn")];

test("place focus follows reverse multi-hop relationships using IDs, not matching names", () => {
  const visible = visibleElements(elements, { place: "c1" });
  assert.deepEqual(visible.filter(e => !isEdge(e)).map(e => e.data.id), ["p1", "o1", "c1"]);
  assert.equal(visible.filter(isEdge).length, 2);
  assert.equal(visible.find(e => e.data.id === "e1").data.evidence[0].confidence.edge, 0);
});

test("search preserves distinct same-name nodes and valid one-hop context", () => {
  const visible = visibleElements(elements, { search: "same NAME", place: "c1" });
  assert.deepEqual(visible.filter(e => !isEdge(e)).map(e => e.data.id), ["p1", "o1"]);
  const all = visibleElements(elements, { search: "Same name" });
  assert.equal(all.filter(e => !isEdge(e)).length, 4);
  assert.equal(all.find(e => e.data.id === "e1").data.evidence[0].snippet, "<script>literal text</script>");
  assert.equal(visibleElements(elements, { search: "no such entity" }).length, 0);
});

test("all filter combinations produce a renderable graph without dangling edges or mutation", () => {
  const before = JSON.stringify(elements);
  for (const filters of [{}, { type: "Place" }, { type: "Person", place: "c2" }, { search: "City" }, { place: "unknown" }]) {
    const visible = visibleElements(elements, filters);
    const cy = cytoscape({ headless: true, elements: structuredClone(visible) });
    assert.equal(cy.elements().length, visible.length);
    for (const edge of cy.edges()) { assert.equal(edge.source().length, 1); assert.equal(edge.target().length, 1); }
    cy.destroy();
  }
  assert.equal(JSON.stringify(elements), before);
});

test("place traversal terminates when the returned graph contains a cycle", () => {
  const cyclic = [...elements, edge("cycle", "c1", "p1", "relatedTo")];
  assert.equal(visibleElements(cyclic, { place: "c1" }).length, 6);
});

const business = [node("i", "Flood incident", "Incident"), node("s", "Primary supplier", "Supplier"),
  node("a", "Approved supplier", "Supplier"), node("u", "Capability without approval", "Supplier"),
  node("f", "Reported factory", "Factory"), node("f2", "Other factory of same supplier", "Factory"),
  node("fa", "Candidate factory", "Factory"), node("fu", "Other capable factory", "Factory"),
  node("c", "Shared component", "Component"), node("c2", "Other component", "Component"),
  node("p", "Exposed product", "Product"), node("p2", "No incident dependency", "Product"),
  node("b", "Customer of both products", "Customer"), node("b2", "Other customer", "Customer"),
  edge("incident", "i", "f", "affects"), edge("owner1", "s", "f", "operates"), edge("owner2", "s", "f2", "operates"),
  edge("primary", "f", "c", "produces"), edge("unaffected", "f2", "c2", "produces"),
  edge("requires", "p", "c", "requires"), edge("requires2", "p2", "c2", "requires"),
  edge("customer1", "b", "p", "purchases"), edge("customer2", "b", "p2", "purchases"), edge("customer3", "b2", "p2", "purchases"),
  edge("approval", "a", "c", "approvedFor"), edge("approved-owner", "a", "fa", "operates"), edge("approved-capability", "fa", "c", "produces"),
  edge("no-approval-owner", "u", "fu", "operates"), edge("no-approval-capability", "fu", "c", "produces"),
  edge("wrong-part-approval", "u", "c2", "approvedFor"), edge("primary-approval", "s", "c", "approvedFor")];

test("incident impact follows dependency directions without spreading across supplier or customer ownership", () => {
  const { supplyChainImpact } = require("./graph-state.js");
  const result = supplyChainImpact(business, "i");
  assert.deepEqual(result.factories, ["f"]);
  assert.deepEqual(result.components, ["c"]);
  assert.deepEqual(result.products, ["p"]);
  assert.deepEqual(result.customers, ["b"]);
  assert.deepEqual(result.impactEdgeIds, ["incident", "primary", "requires", "customer1"]);
  const wrongDirection = [...business, edge("reverse", "c", "p2", "requires")];
  assert.deepEqual(supplyChainImpact(wrongDirection, "i").products, ["p"]);
});

test("alternatives require approval and an exact-component manufacturing path outside the reported factories", () => {
  const { supplyChainImpact } = require("./graph-state.js");
  const result = supplyChainImpact(business, "i");
  assert.deepEqual(result.suppliers, ["a"]);
  assert.deepEqual(result.alternateFactories, ["fa"]);
  assert.deepEqual(new Set(result.alternateEdgeIds), new Set(["approval", "approved-owner", "approved-capability"]));
  const missingCapability = business.filter(element => element.data.id !== "approved-capability");
  assert.equal(supplyChainImpact(missingCapability, "i").suppliers.length, 0);
});

test("business views contain actual stored edges only, survive generic filtering and preserve evidence", () => {
  const { supplyChainImpact, supplyChainElements } = require("./graph-state.js");
  const before = JSON.stringify(business), result = supplyChainImpact(business, "i");
  for (const view of ["network", "impact", "alternatives"]) {
    const scoped = supplyChainElements(business, result, view);
    for (const filter of [{}, { type: "Component" }, { search: "Customer" }]) {
      const visible = visibleElements(scoped, filter);
      const cy = cytoscape({ headless: true, elements: structuredClone(visible) });
      assert.equal(cy.elements().length, visible.length);
      cy.destroy();
    }
    for (const edge of scoped.filter(isEdge)) assert.ok(business.includes(edge));
  }
  assert.equal(JSON.stringify(business), before);
  assert.deepEqual(supplyChainElements(business, supplyChainImpact(business, "unknown"), "impact"), []);
});

test("the actual viewer boots both profiles and its business and reset handlers remain in scope", async () => {
  const vm = require("node:vm"), fs = require("node:fs"), path = require("node:path");
  for (const source of [elements, business]) {
    const controls = new Map(), instances = [];
    function element() {
      return { children: [], value: "", hidden: false, textContent: "", style: {}, dataset: {}, listeners: {},
        classList: { toggle() {}, add() {}, remove() {} },
        append(...items) { this.children.push(...items); }, prepend(...items) { this.children.unshift(...items); },
        replaceChildren(...items) { this.children = items; },
        addEventListener(event, handler) { this.listeners[event] = handler; }, setAttribute(name, value) { this[name] = value; } };
    }
    const document = { body: element(), createElement: element,
      getElementById(id) { if (!controls.has(id)) controls.set(id, element()); return controls.get(id); },
      querySelectorAll() { return ["entity-list", "edge-list"].flatMap(id => controls.get(id)?.children || []); } };
    const snapshot = { elements: source, queries: [], warnings: [], fetchedAt: "2026-11-29T00:00:00Z",
      nodeCount: source.filter(e => !isEdge(e)).length, edgeCount: source.filter(isEdge).length, sourceDocumentCount: 1 };
    const context = { document, window: { addEventListener() {} }, structuredClone, URL,
      Option: function(label, value) { return { textContent: label, value }; },
      GraphViewState: require("./graph-state.js"),
      fetch: async url => { assert.equal(url, "/api/graph"); return { ok: true, json: async () => snapshot }; },
      cytoscape: options => { const cy = cytoscape({ ...options, container: undefined, headless: true }); instances.push(cy); return cy; } };
    try {
      vm.runInNewContext(fs.readFileSync(path.join(__dirname, "viewer.js"), "utf8"), context);
      await new Promise(resolve => setImmediate(resolve));
      assert.equal(controls.get("error").hidden, true, controls.get("error").textContent);
      assert.equal(controls.get("entity-list").children.length, snapshot.nodeCount);
      assert.equal(controls.get("business").hidden, source === elements);
      if (source === business) {
        controls.get("show-impact").listeners.click();
        assert.equal(controls.get("entity-list").children.length, 5);
        controls.get("show-alternatives").listeners.click();
        assert.equal(controls.get("entity-list").children.length, 7);
      }
      controls.get("reset").listeners.click();
      assert.equal(controls.get("entity-list").children.length, snapshot.nodeCount);
    } finally { for (const cy of instances) cy.destroy(); }
  }
});
