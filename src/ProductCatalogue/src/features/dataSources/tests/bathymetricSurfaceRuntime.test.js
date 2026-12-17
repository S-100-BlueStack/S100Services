import assert from "node:assert/strict";
import test from "node:test";

import { fetchAnalyzeProducts } from "../../analyze/api/analyzeApi.js";
import { fetchProductArtifacts } from "../../data/api/productArtifactApi.js";
import { resolveFeatureKey } from "../../map/core/featureIdentity.js";
import { createAttributeFilterService } from "../../map/filters/attributeFilterService.js";
import {
  getValidUniqueClickCandidates,
  handleProductClick,
} from "../../map/interactions/productClickInteraction.js";
import { createPopupActionGroups } from "../../map/popups/popupActionConfig.js";
import { fetchPopupProductRefresh } from "../../map/popups/popupBackendSync.js";
import { mutatePopupHeaderCollection } from "../../map/popups/popupHeaderCollectionAction.js";
import { createSourceAwareProductSearchIndex } from "../../map/search/sourceAwareProductSearchIndex.js";
import { getCorrectionSymbol } from "../../map/symbology/correctionSymbols.js";
import { resolveGraphicStatusPresentation } from "../../map/symbology/graphicStatusPresentation.js";
import { createGraphicProperties } from "../../map/transformers/graphicSymbolization.js";
import { getCollectionNavigationAvailability } from "../../productCollection/domain/productCollectionNavigation.js";
import {
  addProductCollectionProduct,
  clearProductCollection,
  getProductCollectionSnapshot,
  hasProductCollectionProduct,
  removeProductCollectionProduct,
} from "../../productCollection/state/productCollectionStore.js";
import { resolveProductContext } from "../../products/domain/productContext.js";
import { createWorkspaceProductService } from "../../products/services/workspaceProductService.js";
import { createWorkspaceWorkUnitService } from "../../products/services/workspaceWorkUnitService.js";
import { loadReviewHistories } from "../../review/services/reviewHistoryLoader.js";
import { packageStatusColorConfig } from "../../../shared/config/colorsConfig.js";
import { fetchProductHistory } from "../../timeline/api/productHistoryApi.js";
import {
  createDataSourceRegistry,
  getDefaultEnabledSourceIds,
  getRuntimeSelectableDataSources,
  isWorkspaceAvailableDataSource,
} from "../config/dataSourceRegistry.js";
import {
  createDataSourcePersistence,
  DATA_SOURCE_STORAGE_KEY,
} from "../domain/dataSourcePersistence.js";
import { createDataSourceMapAdapter } from "../map/dataSourceMapAdapter.js";
import { reconcileSourceInteractions } from "../map/reconcileSourceInteractions.js";
import { createDataSourceController } from "../services/dataSourceController.js";
import { createDataSourceDerivedStateCoordinator } from "../services/dataSourceDerivedStateCoordinator.js";
import { createDataSourceLifecycle } from "../services/dataSourceLifecycle.js";
import { createTargetedProductStatusLoader } from "../services/targetedProductStatusLoader.js";
import { createDataSourceLoader } from "../services/dataSourceLoader.js";
import {
  normalizeMapSourcePayload,
  normalizeTargetedElectronicStatus,
} from "../services/dataSourceNormalizer.js";
import { createDataSourceProductStateCoordinator } from "../services/dataSourceProductStateCoordinator.js";
import { createDataSourceRefreshCoordinator } from "../services/dataSourceRefreshCoordinator.js";

const env = { VITE_ENABLE_S102: "true" };
const s102Path = "packages/map?productSpecification=S-102";
const encPath = "packages/map?productSpecification=S-101";
const sharedName = "SameName.h5";
const geometry = JSON.stringify({
  rings: [
    [
      [10, 55],
      [10, 56],
      [11, 56],
      [11, 55],
      [10, 55],
    ],
  ],
  spatialReference: { wkid: 4326 },
});

function mapPackage(name, status, edition, specification) {
  // Stable synthetic identities survive case-only spelling changes.
  const key = Buffer.from(name.toUpperCase()).toString("hex").padEnd(24, "0").slice(0, 24);
  const guid = (prefix) =>
    `${prefix}-${key.slice(0, 4)}-${key.slice(4, 8)}-${key.slice(8, 12)}-${key.slice(12, 24)}`;
  return {
    packageId: guid("11111111"),
    packageName: name,
    status,
    held: false,
    catalogueConflict: false,
    products: [
      {
        productId: guid("22222222"),
        datasetName: name,
        productSpecification: specification,
        status,
        publishedEdition: edition ?? 0,
        publishedUpdate: 0,
        aoi: geometry,
        specificUsage: 4,
        optimumDisplayScale: 22000,
      },
    ],
  };
}

function s102Aoi(name = sharedName, status = "Idle", edition = 0) {
  return mapPackage(name, status, edition, "S-102");
}

function encAoi() {
  return mapPackage(sharedName, "ReadyForDistribution", 0, "S-101");
}

function createStorage(enabledSourceIds, schemaVersion = 2) {
  return new Map(
    enabledSourceIds
      ? [
          [
            DATA_SOURCE_STORAGE_KEY,
            JSON.stringify({ schemaVersion, initialized: true, enabledSourceIds }),
          ],
        ]
      : []
  );
}

function makePersistence(records) {
  return createDataSourcePersistence({
    storage: {
      getItem: (key) => records.get(key),
      setItem: (key, value) => records.set(key, value),
    },
  });
}

test("deployment config is exact, default-off, and exclusive of explicit mock construction", () => {
  for (const flag of [undefined, null, true, "false", "TRUE", " true ", "1"]) {
    const registry = createDataSourceRegistry({ env: { VITE_ENABLE_S102: flag } });
    assert.deepEqual(
      getRuntimeSelectableDataSources(registry).map(({ id }) => id),
      ["s101"]
    );
    assert.equal(registry.byId.get("s102").loader, null);
  }
  const registry = createDataSourceRegistry({ env });
  assert.deepEqual(
    getRuntimeSelectableDataSources(registry).map(({ label }) => label),
    ["ENC-package", "S-102"]
  );
  assert.deepEqual(getDefaultEnabledSourceIds(registry), ["s101"]);
  assert.equal(registry.definitions.filter(({ id }) => id === "s102").length, 1);
  assert.equal(registry.byId.get("s102").loader.path, s102Path);
  assert.equal(isWorkspaceAvailableDataSource(registry.byId.get("s102")), false);
  assert.equal(isWorkspaceAvailableDataSource(registry.byId.get("s57")), true);
  assert.equal(
    createDataSourceRegistry({ env, configuredSourceIds: ["s101"] }).byId.get("s102").loader,
    null
  );

  for (const fixtureOptions of [{ isDevelopment: true }, { mockDataSourcesEnabled: true }]) {
    const fixtureRegistry = createDataSourceRegistry({ env, ...fixtureOptions });
    assert.equal(fixtureRegistry.definitions.filter(({ id }) => id === "s102").length, 1);
    assert.equal(fixtureRegistry.byId.get("s102").loader.path, "mock/s102");
    assert.equal(
      fixtureRegistry.definitions.some(({ loader }) => loader?.path === s102Path),
      false
    );
  }
});

test("only an explicitly saved production selection restores S-102, with existing ENC migration", async (t) => {
  const registry = createDataSourceRegistry({ env });
  for (const version of [1, 2]) {
    const persistence = makePersistence(
      createStorage(["s57", "s101", "paper-charts", "s102"], version)
    );
    const restored = persistence.read(registry);
    assert.deepEqual(restored.enabledSourceIds, ["s101"]);
    assert.equal(restored.shouldPersist, true);
  }

  const records = createStorage(["s102"]);
  const persistence = makePersistence(records);
  const runtime = createHarness(t, {
    registry,
    persistence,
    async get() {
      return [];
    },
  });
  await runtime.controller.initialize();
  assert.deepEqual(
    runtime.requests.map(({ path }) => path),
    [encPath]
  );
  await runtime.controller.setSourceEnabled("s102", true);
  assert.deepEqual(persistence.read(registry).enabledSourceIds, ["s101", "s102"]);
  assert.deepEqual(persistence.read(createDataSourceRegistry()).enabledSourceIds, ["s101"]);
  assert.deepEqual(
    persistence.read(createDataSourceRegistry({ env, isDevelopment: true })).enabledSourceIds,
    ["s101"]
  );
  const disabled = createHarness(t, {
    registry: createDataSourceRegistry(),
    persistence: makePersistence(new Map(records)),
    async get() {
      return [];
    },
  });
  await disabled.controller.initialize();
  await assert.rejects(disabled.controller.setSourceEnabled("s102", true), /not available/);
  assert.deepEqual(
    disabled.requests.map(({ path }) => path),
    [encPath]
  );

  await runtime.controller.resetToDefaults();
  assert.deepEqual(persistence.read(registry).enabledSourceIds, ["s101"]);
  assert.deepEqual(
    runtime.requests.map(({ path }) => path),
    [encPath, s102Path, encPath]
  );
});

test("canonical S-102 projection rejects foreign members, duplicate owners and invalid footprints", () => {
  const source = createDataSourceRegistry({ env }).byId.get("s102");
  const valid = s102Aoi();
  const invalid = [
    { ...valid, products: [] },
    { ...valid, products: [{ ...valid.products[0], productSpecification: "S-101" }] },
    { ...valid, products: [{ ...valid.products[0], aoi: "{}" }] },
    { ...valid, products: [valid.products[0], valid.products[0]] },
    { ...valid, packageName: "WRONG" },
  ];
  for (const payload of invalid) {
    assert.throws(() => normalizeMapSourcePayload([payload], source));
  }
  assert.throws(() => normalizeMapSourcePayload([valid, valid], source));
  assert.throws(() => normalizeTargetedElectronicStatus(valid, source, "WRONG"));
  const [held] = normalizeMapSourcePayload([{ ...valid, held: true }], source).products;
  assert.equal(held.packageLifecycleLabel, "Hold · Idle");
  assert.equal(held.workUnitStatus.packageStatus, 5);
  assert.equal(held.workUnitStatus.lifecycleStatus, "Idle");
  assert.equal(held.candidateEdition, null);
  const candidate = {
    candidateId: "33333333-3333-3333-3333-333333333333",
    productId: valid.products[0].productId,
    packageId: valid.packageId,
    edition: 5,
  };
  valid.products[0].currentCandidate = candidate;
  assert.equal(normalizeTargetedElectronicStatus(valid, source, sharedName).candidateEdition, 5);
  valid.products[0].currentCandidate = null;
  assert.equal(normalizeTargetedElectronicStatus(valid, source, sharedName).candidateEdition, null);
  valid.products[0].currentCandidate = { ...candidate, packageId: "wrong" };
  assert.throws(() => normalizeTargetedElectronicStatus(valid, source, sharedName), /candidate/);
});

test("S-102 uses the shared credentialed API GET for empty success and HTTP failure", async (t) => {
  const requests = [];
  let response = Response.json([]);
  t.mock.method(globalThis, "fetch", async (url, options) => {
    requests.push({ url, options });
    return response;
  });
  const loader = createDataSourceLoader();
  const source = createDataSourceRegistry({ env }).byId.get("s102");
  const { signal } = new AbortController();
  assert.deepEqual(await loader(source, { signal }), []);
  response = Response.json({}, { status: 503 });
  await assert.rejects(loader(source, { signal }), /S-102 AOI request failed/);
  assert.deepEqual(
    requests.map(({ url }) => url),
    [`/${s102Path}`, `/${s102Path}`]
  );
  for (const { options } of requests) {
    assert.equal(options.credentials, "include");
    assert.equal(options.method ?? "GET", "GET");
    assert.equal(options.signal, signal);
    assert.deepEqual(options.headers, { Accept: "application/json" });
  }
});

test("committed map, overlap, search, popup and Collection preserve same-name source ownership", async (t) => {
  let rows = [s102Aoi(sharedName, "ReadyForDistribution", 4), s102Aoi("Unknown", "Future")];
  const runtime = createHarness(t, {
    async get(path) {
      return path === s102Path ? rows : [encAoi()];
    },
  });
  const { controller, filterService, search, adapter } = runtime;
  await controller.initialize();
  assert.equal(search.search(sharedName).length, 1);
  assert.equal((await controller.setSourceEnabled("s102", true)).success, true);
  const [enc, s102] = search
    .search(sharedName)
    .sort((left, right) => left.sourceId.localeCompare(right.sourceId));
  assert.equal(enc.sourceId, "s101");
  assert.equal(s102.sourceId, "s102");
  assert.notEqual(s102.id, enc.id);
  assert.equal(search.resolve(s102.id).graphic, s102.graphic);
  assert.equal(s102.graphic.geometry.spatialReference.wkid, 4326);
  assert.deepEqual(s102.graphic.symbol, getCorrectionSymbol(undefined));
  assert.deepEqual(resolveGraphicStatusPresentation(s102.graphic), {
    isPackage: false,
    status: null,
    label: "Ready for distribution",
    colors: { header: packageStatusColorConfig[2].header },
  });
  const layer = s102.graphic.layer;
  const otherLayer = enc.graphic.layer;
  const hits = [{ graphic: enc.graphic }, { graphic: s102.graphic }];
  let selected;
  let overlap;
  const click = await handleProductClick({
    event: {},
    view: { hitTest: async () => ({ results: hits }) },
    getInteractiveLayers: () => runtime.map.layers,
    getClickCandidates: getValidUniqueClickCandidates,
    openGraphic: ({ graphic }) => {
      selected = graphic;
    },
    openOverlap: (result) => {
      overlap = result;
    },
    closePopup: () => assert.fail("Expected overlapping products"),
  });
  assert.equal(click.type, "overlap");
  assert.deepEqual(overlap.graphics, [enc.graphic, s102.graphic]);
  overlap.onSelect(s102.graphic);
  assert.equal(selected, s102.graphic);

  const popupCalls = [];
  const popup = {
    selectedFeature: selected,
    visible: true,
    open: () => popupCalls.push("open"),
    close: () => popupCalls.push("close"),
  };
  const documentDescriptor = Object.getOwnPropertyDescriptor(globalThis, "document");
  t.after(() => {
    if (documentDescriptor) Object.defineProperty(globalThis, "document", documentDescriptor);
    else delete globalThis.document;
  });
  globalThis.document = { createElement: () => createElementStub() };
  const content = layer.popupTemplate.content({ graphic: selected });
  assert.equal(layer.popupTemplate.title, "S-102");
  assert.deepEqual(readPopupRows(content), [
    ["Product", sharedName],
    ["Package status", "Ready for distribution"],
    ["Published edition", "4"],
    ["Published update", "0"],
  ]);
  const context = resolveProductContext({ graphic: selected });
  const encContext = resolveProductContext({ graphic: enc.graphic });
  assert.equal(context.identityKey, JSON.stringify(["s102", sharedName.toUpperCase()]));
  assert.equal(hasProductCollectionProduct(sharedName), false);
  assert.equal(mutateCollection(selected).handled, true);
  assert.deepEqual(getProductCollectionSnapshot().datasetNames, [sharedName]);
  for (const destination of ["analyze", "review", "history"]) {
    assert.equal(
      getCollectionNavigationAvailability(getProductCollectionSnapshot().items, destination)
        .allowed,
      false
    );
  }
  addProductCollectionProduct(encContext);
  for (const destination of ["analyze", "review", "history"]) {
    assert.equal(
      getCollectionNavigationAvailability(getProductCollectionSnapshot().items, destination)
        .allowed,
      false
    );
  }
  removeProductCollectionProduct(sharedName);
  assert.equal(getProductCollectionSnapshot().count, 2);
  assert.equal(mutateCollection(selected).removed, true);
  assert.deepEqual(
    getProductCollectionSnapshot().items.map(({ sourceId }) => sourceId),
    ["s101"]
  );
  assert.equal(mutateCollection(selected).handled, true);
  assert.equal(filterService.getLayerMetadata("s102").visibleCount, 2);
  assert.equal(filterService.getLayerMetadata("s101").visibleCount, 1);
  assert.equal(
    filterService
      .getValuesForField("s102", "packageLifecycleMapState")
      .find(({ value }) => value === "unknown").count,
    1
  );
  filterService.setFilter("s102", "packageLifecycleMapState", ["unknown"], 8);
  assert.equal(filterService.matchesGraphic(s102.graphic, layer), false);
  assert.equal(filterService.getLayerMetadata("s101").visibleCount, 1);
  filterService.resetToDefaults();

  rows = [s102Aoi("SAMENAME.h5", "InTransit")];
  await controller.refreshActive();
  reconcileSourceInteractions({
    sourceId: "s102",
    layers: adapter.getSourceLayers("s102"),
    view: { popup },
    refreshPopup: () => assert.fail("No legacy popup refresh"),
  });
  assert.deepEqual(readPopupRows(content), [
    ["Product", "SAMENAME.h5"],
    ["Package status", "In transit"],
    ["Published edition", "0"],
    ["Published update", "0"],
  ]);
  assert.deepEqual(popupCalls, []);
  assert.equal(search.resolve(s102.id).graphic, selected);
  assert.deepEqual(getProductCollectionSnapshot().datasetNames, [sharedName, "SAMENAME.h5"]);

  rows = [s102Aoi("renamed.h5")];
  await controller.refreshActive();
  reconcileSourceInteractions({
    sourceId: "s102",
    layers: adapter.getSourceLayers("s102"),
    view: { popup },
  });
  assert.deepEqual(popupCalls, ["close"]);
  assert.equal(search.resolve(s102.id), null);
  assert.equal(search.resolve(enc.id).graphic.layer, otherLayer);
  assert.deepEqual(
    getProductCollectionSnapshot().items.map(({ sourceId }) => sourceId),
    ["s101"]
  );
  selected = null;
  overlap.onSelect(s102.graphic);
  assert.equal(selected, null);
  assert.equal(mutateCollection(s102.graphic).handled, false);
  assert.equal(mutateCollection(adapter.getSourceLayers("s102")[0].graphics[0]).handled, true);
  await controller.setSourceEnabled("s102", false);
  assert.deepEqual(
    getProductCollectionSnapshot().items.map(({ sourceId }) => sourceId),
    ["s101"]
  );
  assert.equal(filterService.getLayerMetadata("s102"), null);
  assert.deepEqual(
    runtime.requests.map(({ path }) => path),
    [encPath, s102Path, encPath, s102Path, encPath, s102Path]
  );
});

test("retired mock filters cannot select production status facets", async (t) => {
  const runtime = createHarness(t, {
    async get(path) {
      return path === s102Path ? [s102Aoi(), s102Aoi("Unknown", "Future")] : [encAoi()];
    },
  });
  await runtime.controller.initialize();
  assert.equal(
    runtime.filterService.applyFilterSnapshot({
      version: 2,
      sources: [
        { providerId: "s102", fields: [{ fieldName: "status", mode: "values", values: ["Idle"] }] },
      ],
    }),
    true
  );
  await runtime.controller.setSourceEnabled("s102", true);
  assert.equal(runtime.filterService.getSelectedValues("s102", "packageLifecycleMapState"), null);
  assert.equal(runtime.filterService.getLayerMetadata("s102").visibleCount, 2);
  assert.equal(runtime.filterService.getSelectedValues("s101", "packageLifecycleMapState"), null);
  runtime.filterService.resetToDefaults();
  assert.equal(
    runtime.filterService.getSelectedValues("s101", "packageLifecycleMapState").has("0"),
    false
  );
});

test("active bulk refresh isolates failures and clears the committed source on empty success", async (t) => {
  let nextPayload = [s102Aoi()];
  const runtime = createHarness(t, {
    async get(path) {
      if (path === encPath) return [encAoi()];
      if (nextPayload instanceof Error) throw nextPayload;
      return nextPayload;
    },
  });
  const refresh = createDataSourceRefreshCoordinator({
    compatibilityRefreshService: { refresh: async () => ({ success: true }) },
    dataSourceController: runtime.controller,
  });
  t.after(() => refresh.destroy());
  await runtime.controller.initialize();
  await runtime.controller.setSourceEnabled("s102", true);
  const entry = runtime.search.getEntries().find(({ sourceId }) => sourceId === "s102");
  addProductCollectionProduct(resolveProductContext({ graphic: entry.graphic }));
  runtime.filterService.setFilter("s102", "packageLifecycleMapState", ["0"], 8);
  for (const failure of [
    new Error("Endpoint unavailable"),
    { Data: [] },
    [s102Aoi(), s102Aoi("SAMENAME.H5")],
  ]) {
    nextPayload = failure;
    const outcome = await refresh.refresh();
    assert.equal(outcome.success, false);
    assert.deepEqual(outcome.dataSourceResult.failedSourceIds, ["s102"]);
    assert.equal(runtime.search.resolve(entry.id).graphic, entry.graphic);
    assert.equal(runtime.filterService.getLayerMetadata("s102").visibleCount, 1);
    assert.deepEqual(
      [...runtime.filterService.getSelectedValues("s102", "packageLifecycleMapState")],
      ["0"]
    );
    assert.equal(getProductCollectionSnapshot().count, 1);
    assert.equal(runtime.controller.getState("s102").enabled, true);
    assert.equal(runtime.controller.getState("s101").enabled, true);
  }
  assert.equal(runtime.notices.length, 3);
  nextPayload = [];
  assert.equal((await refresh.refresh()).success, true);
  assert.equal(runtime.controller.getState("s102").error, null);
  assert.equal(runtime.search.resolve(entry.id), null);
  assert.equal(runtime.filterService.getLayerMetadata("s102").visibleCount, 0);
  assert.deepEqual(
    [...runtime.filterService.getSelectedValues("s102", "packageLifecycleMapState")],
    ["0"]
  );
  assert.equal(getProductCollectionSnapshot().count, 0);
  assert.deepEqual(
    runtime.requests.map(({ path }) => path),
    [encPath, s102Path, encPath, s102Path, encPath, s102Path, encPath, s102Path, encPath, s102Path]
  );
});

test("disable, re-enable and teardown supersede outstanding S-102 success and error", async (t) => {
  const replies = [];
  const storage = createStorage();
  const runtime = createHarness(t, {
    persistence: makePersistence(storage),
    get(path) {
      if (path === encPath) return Promise.resolve([encAoi()]);
      const response = Promise.withResolvers();
      replies.push(response);
      return response.promise;
    },
  });
  const { controller, requests, search } = runtime;
  await controller.initialize();
  const first = controller.setSourceEnabled("s102", true);
  await controller.setSourceEnabled("s102", false);
  assert.equal(requests.at(-1).signal.aborted, true);
  const second = controller.setSourceEnabled("s102", true);
  replies[1].resolve([s102Aoi("Current.h5")]);
  assert.equal((await second).success, true);
  replies[0].resolve([s102Aoi("Stale.h5")]);
  assert.equal((await first).stale, true);
  assert.equal(search.search("Stale").length, 0);

  const olderRefresh = controller.refreshActive();
  const newerRefresh = controller.refreshActive();
  assert.equal(requests.at(-3).signal.aborted, true);
  replies[3].resolve([s102Aoi("Latest.h5")]);
  assert.equal((await newerRefresh).success, true);
  replies[2].reject(new Error("Stale failure"));
  assert.equal(
    (await olderRefresh).results.find(({ sourceId }) => sourceId === "s102").stale,
    true
  );
  assert.equal(runtime.notices.length, 0);
  assert.equal(search.search("Latest").length, 1);

  const disposedRefresh = controller.refreshActive();
  controller.destroy();
  storage.set(DATA_SOURCE_STORAGE_KEY, "new owner state");
  assert.equal(requests.at(-1).signal.aborted, true);
  replies[4].resolve([s102Aoi("AfterTeardown.h5")]);
  assert.equal(
    (await disposedRefresh).results.find(({ sourceId }) => sourceId === "s102").stale,
    true
  );
  assert.equal(storage.get(DATA_SOURCE_STORAGE_KEY), "new owner state");
  assert.equal(runtime.map.layers.length, 0);
  assert.equal(search.search("AfterTeardown").length, 0);
  assert.equal(runtime.requests.filter(({ path }) => path === s102Path).length, 5);
});

test("S-102 contexts permit only canonical targeted reads; workflow and report reads remain disabled", async (t) => {
  const runtime = createHarness(t, {
    async get(path) {
      return path === s102Path
        ? [s102Aoi()]
        : path === `packages/${sharedName}`
          ? s102Aoi(sharedName, "Validating")
          : [];
    },
  });
  await runtime.controller.initialize();
  await runtime.controller.setSourceEnabled("s102", true);
  const { graphic } = runtime.search.getEntries()[0];
  const product = resolveProductContext({ graphic });
  assert.deepEqual(
    Object.keys(product.capabilities)
      .filter((capability) => product.capabilities[capability])
      .sort(),
    ["productCollection", "productSearch"]
  );
  const actions = createPopupActionGroups({
    graphic,
    productContext: product,
    packageActions: {
      projection: () => null,
      invoke: () => assert.fail("Unexpected package mutation"),
    },
  }).flat();
  assert.ok(actions.every((action) => action.disabled && !action.onClick && !action.items?.length));
  const mustNotDispatch = t.mock.fn(async () => {
    throw new Error("Unexpected backend request");
  });
  assert.deepEqual(
    await fetchPopupProductRefresh({
      productContext: product,
      datasetName: sharedName,
      fetchProduct: mustNotDispatch,
    }),
    { dispatched: false, result: null }
  );
  const originalGeometry = graphic.geometry;
  const result = await runtime.controller.refreshProductStatus("s102", sharedName);
  assert.equal(result.success, true);
  assert.equal(graphic.attributes.workUnitStatus.lifecycleStatus, "Validating");
  assert.equal(graphic.attributes.packageLifecycleLabel, "Validating");
  assert.equal(graphic.geometry, originalGeometry);
  assert.deepEqual(graphic.symbol, getCorrectionSymbol(undefined));
  const history = await fetchProductHistory(sharedName, {
    productContext: product,
    get: mustNotDispatch,
  });
  assert.equal(history.endpointAvailable, false);
  assert.deepEqual(
    await fetchProductArtifacts(sharedName, { productContext: product, get: mustNotDispatch }),
    []
  );

  // A name-only legacy route still uses its existing exact electronic resolver.
  // An identity not supported there cannot fall back to the S-102 bulk AOI.
  let responseStatus = 409;
  const targeted = t.mock.fn(async () => ({ success: false, status: responseStatus }));
  const workspaceService = createWorkspaceProductService({
    registry: runtime.registry,
    loadTargetedProduct: targeted,
    loadSource: mustNotDispatch,
    loadCompatibilityCatalog: async () => ({ Data: [] }),
  });
  assert.deepEqual(await workspaceService.loadCatalog(), []);
  assert.equal((await workspaceService.resolveProduct(sharedName)).status, "failed");
  responseStatus = 404;
  assert.equal((await workspaceService.resolveProduct("Missing.h5")).status, "not-found");
  assert.equal(targeted.mock.callCount(), 2);

  const crafted = { status: "resolved", requestedDatasetName: sharedName, product, workUnit: null };
  const workUnitService = createWorkspaceWorkUnitService({
    registry: runtime.registry,
    productService: { resolveProduct: async () => crafted },
    fetchProduct: mustNotDispatch,
  });
  assert.equal((await workUnitService.resolveWorkUnit(sharedName)).status, "not-found");
  const [analyze] = await fetchAnalyzeProducts([sharedName], {
    resolutions: [crafted],
    get: mustNotDispatch,
  });
  assert.equal(analyze.workspaceLoadState, "failed");
  const [review] = await loadReviewHistories([sharedName], {
    resolutions: [crafted],
    fetchHistory: mustNotDispatch,
    fetchArtifacts: mustNotDispatch,
    fetchProduct: mustNotDispatch,
  });
  assert.equal(review.resolutionFailed, true);
  assert.equal(mustNotDispatch.mock.callCount(), 0);
  assert.deepEqual(
    runtime.requests.map(({ path }) => path),
    [encPath, s102Path, `packages/${sharedName}`]
  );
});

function createHarness(
  t,
  {
    get,
    registry = createDataSourceRegistry({ env }),
    persistence = makePersistence(createStorage()),
  } = {}
) {
  clearProductCollection();
  const map = {
    layers: [],
    add(layer) {
      this.layers.push(layer);
    },
    remove(layer) {
      this.layers = this.layers.filter((entry) => entry !== layer);
    },
  };
  const registered = new Map();
  const adapter = createDataSourceMapAdapter({
    map,
    createLayer: (_map, config) => makeTestLayer(config),
    layerRegistry: {
      getLayer: (id) => registered.get(id),
      registerLayer: (layer) => registered.set(layer.customId, layer),
      unregisterLayer: (layer) => registered.delete(layer.customId),
    },
  });
  const filterService = createAttributeFilterService({
    getStatuses: () => assert.fail("Unexpected Product status lookup"),
    getUsages: () => [],
  });
  const search = createSourceAwareProductSearchIndex();
  const lifecycle = createDataSourceLifecycle();
  const derived = createDataSourceDerivedStateCoordinator({
    lifecycle,
    filterService,
    productSearchIndex: search,
  });
  const productState = createDataSourceProductStateCoordinator({ lifecycle });
  const requests = [];
  const notices = [];
  const controller = createDataSourceController({
    registry,
    persistence,
    loadSource: createDataSourceLoader({
      get(path, _message, { signal }) {
        requests.push({ path, signal });
        return get(path);
      },
    }),
    normalizeSource: normalizeMapSourcePayload,
    loadTargetedStatus: createTargetedProductStatusLoader({
      request: async (path, { signal, method }) => {
        assert.equal(method, "GET");
        requests.push({ path, signal });
        return { success: true, data: await get(path) };
      },
    }),
    normalizeTargetedStatus: normalizeTargetedElectronicStatus,
    mapAdapter: adapter,
    lifecycle,
    noticeError: (...args) => notices.push(args),
  });
  t.after(() => {
    controller.destroy();
    derived.destroy();
    productState.destroy();
    lifecycle.clear();
    clearProductCollection();
  });
  return { registry, controller, map, adapter, filterService, search, requests, notices };
}

function makeTestLayer(config) {
  const layer = {
    customId: config.id,
    appLayerId: config.id,
    appLayerKind: config.layerKind,
    appLayerCapabilities: config.capabilities,
    appSymbolization: config.symbolization,
    title: config.title,
    type: "graphics",
    layerType: "graphics",
    graphics: [],
    addMany(graphics) {
      for (const graphic of graphics) {
        graphic.layer = this;
        this.graphics.push(graphic);
      }
    },
    removeMany(graphics) {
      for (const graphic of graphics) graphic.layer = null;
      this.graphics = this.graphics.filter((graphic) => !graphics.includes(graphic));
    },
    removeAll() {
      this.removeMany(this.graphics);
    },
    destroy() {},
  };
  layer.addMany(
    config.data.features.map(({ attributes, geometry }) =>
      createGraphicProperties({
        attributes: { ...attributes, featureKey: resolveFeatureKey(attributes, config.id) },
        geometry: { ...geometry, type: "polygon" },
        symbolization: config.symbolization,
      })
    )
  );
  layer._index = new Map(layer.graphics.map((graphic) => [graphic.attributes.featureKey, graphic]));
  return layer;
}

function mutateCollection(feature) {
  return mutatePopupHeaderCollection({
    feature,
    expectedDatasetName: feature.attributes.datasetName,
    expectedIdentityKey: feature.attributes.productIdentityKey,
    hasProduct: hasProductCollectionProduct,
    addProduct: addProductCollectionProduct,
    removeProduct: removeProductCollectionProduct,
  });
}

function createElementStub() {
  return {
    isConnected: true,
    children: [],
    append(...children) {
      this.children.push(...children);
    },
    appendChild(child) {
      this.append(child);
    },
    replaceChildren(...children) {
      this.children = children;
    },
  };
}

function readPopupRows(content) {
  return content.children.flatMap((section) =>
    section.children.map((row) => row.children.map((cell) => cell.textContent))
  );
}
