(function (root, factory) {
  "use strict";
  const api = factory();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraphViewState = api;
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
  "use strict";
  function isEdge(element) { return typeof element.data.source === "string"; }
  function visibleElements(elements, filters) {
    const nodes = elements.filter(element => !isEdge(element));
    const edges = elements.filter(isEdge);
    let allowed = new Set(nodes.map(element => element.data.id));
    if (filters.place) {
      allowed = new Set([filters.place]);
      const pending = [filters.place];
      while (pending.length) {
        const target = pending.pop();
        for (const edge of edges) {
          if (edge.data.target === target && !allowed.has(edge.data.source)) {
            allowed.add(edge.data.source);
            pending.push(edge.data.source);
          }
        }
      }
    }
    const term = (filters.search || "").trim().toLocaleLowerCase();
    if (term || filters.type) {
      const matching = new Set(nodes.filter(element => allowed.has(element.data.id) &&
        (!filters.type || element.data.types.includes(filters.type)) &&
        (!term || [...element.data.names, ...element.data.types, element.data.entityId].some(value => value.toLocaleLowerCase().includes(term))))
        .map(element => element.data.id));
      const context = new Set(matching);
      for (const edge of edges) {
        if (allowed.has(edge.data.source) && allowed.has(edge.data.target) &&
          (matching.has(edge.data.source) || matching.has(edge.data.target))) {
          context.add(edge.data.source); context.add(edge.data.target);
        }
      }
      allowed = context;
    }
    return elements.filter(element => isEdge(element)
      ? allowed.has(element.data.source) && allowed.has(element.data.target)
      : allowed.has(element.data.id));
  }
  function supplyChainImpact(elements, incidentId) {
    const nodes = new Map(elements.filter(element => !isEdge(element)).map(element => [element.data.id, element.data]));
    const hasType = (id, type) => nodes.get(id)?.types.includes(type);
    const relations = (predicate, sourceType, targetType) => elements.filter(element => isEdge(element) &&
      element.data.label === predicate && hasType(element.data.source, sourceType) && hasType(element.data.target, targetType));
    const affects = relations("affects", "Incident", "Factory").filter(edge => edge.data.source === incidentId);
    const factories = new Set(affects.map(edge => edge.data.target));
    const produces = relations("produces", "Factory", "Component");
    const production = produces.filter(edge => factories.has(edge.data.source));
    const components = new Set(production.map(edge => edge.data.target));
    const requirements = relations("requires", "Product", "Component").filter(edge => components.has(edge.data.target));
    const products = new Set(requirements.map(edge => edge.data.source));
    const purchases = relations("purchases", "Customer", "Product").filter(edge => products.has(edge.data.target));
    const customers = new Set(purchases.map(edge => edge.data.source));
    const approvals = relations("approvedFor", "Supplier", "Component").filter(edge => components.has(edge.data.target));
    const operations = relations("operates", "Supplier", "Factory");
    const alternateEdges = new Map(), suppliers = new Set(), alternateFactories = new Set();
    for (const approval of approvals) {
      for (const operation of operations.filter(edge => edge.data.source === approval.data.source && !factories.has(edge.data.target))) {
        const capability = produces.filter(edge => edge.data.source === operation.data.target && edge.data.target === approval.data.target);
        if (!capability.length) continue;
        suppliers.add(approval.data.source); alternateFactories.add(operation.data.target);
        for (const edge of [approval, operation, ...capability]) alternateEdges.set(edge.data.id, edge);
      }
    }
    return { incidentId, factories: [...factories], components: [...components], products: [...products], customers: [...customers],
      suppliers: [...suppliers], alternateFactories: [...alternateFactories],
      impactEdgeIds: [...affects, ...production, ...requirements, ...purchases].map(edge => edge.data.id),
      alternateEdgeIds: [...alternateEdges.keys()] };
  }
  function supplyChainElements(elements, impact, view) {
    if (view === "network") return elements;
    const edgeIds = new Set([...impact.impactEdgeIds, ...(view === "alternatives" ? impact.alternateEdgeIds : [])]);
    const nodeIds = new Set([impact.incidentId]);
    for (const edge of elements.filter(element => isEdge(element) && edgeIds.has(element.data.id))) {
      nodeIds.add(edge.data.source); nodeIds.add(edge.data.target);
    }
    return elements.filter(element => isEdge(element) ? edgeIds.has(element.data.id) : nodeIds.has(element.data.id));
  }
  const typeColors = { Person: "#4b88e6", Organization: "#25a078", Place: "#9b7952", Supplier: "#8258c8",
    Factory: "#367bc0", Component: "#d49a1f", Product: "#138975", Customer: "#485fc1", Incident: "#c54545" };
  function colorForType(type) {
    if (Object.hasOwn(typeColors, type)) return typeColors[type];
    let hash = 0;
    for (const char of type) hash = ((hash * 31) + char.charCodeAt(0)) >>> 0;
    return `hsl(${hash % 360}, 45%, 46%)`;
  }
  return { isEdge, visibleElements, supplyChainImpact, supplyChainElements, colorForType };
});
