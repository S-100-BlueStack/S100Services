import assert from "node:assert/strict";
import test from "node:test";
import { createEncPackageMapFilter } from "../domain/encPackageMapState.js";
import { createDataSourceLifecycle } from "../services/dataSourceLifecycle.js";
import {
  createDataSourceRegistry,
  getRuntimeSelectableDataSources,
} from "../config/dataSourceRegistry.js";
import {
  normalizeDataSourcePayload,
  normalizeTargetedElectronicStatus,
} from "../services/dataSourceNormalizer.js";
import { createDataSourceLoader } from "../services/dataSourceLoader.js";
import { createTargetedProductStatusLoader } from "../services/targetedProductStatusLoader.js";
import { createAttributeFilterService } from "../../map/filters/attributeFilterService.js";
import { createSourceAwareProductSearchIndex } from "../../map/search/sourceAwareProductSearchIndex.js";
import { createDataSourceDerivedStateCoordinator } from "../services/dataSourceDerivedStateCoordinator.js";
import {
  resolveCorrectionSymbol,
  areCorrectionSymbolsEquivalent,
} from "../../map/symbology/correctionSymbolResolver.js";
import { getPackageCorrectionSymbol } from "../../map/symbology/correctionSymbols.js";
import { reconcileGraphicsLayers } from "../../map/core/reconcileGraphicsLayers.js";
import { applyGraphicAttributes } from "../../map/state/featureState.js";
import { createDataSourceMapAdapter } from "../map/dataSourceMapAdapter.js";
import { reconcileSourceInteractions } from "../map/reconcileSourceInteractions.js";
import { createDataSourceController } from "../services/dataSourceController.js";
import { createLiveEncAoi } from "./fixtures/liveEncAoi.js";

const currentRegistry = createDataSourceRegistry();
const currentSource = currentRegistry.byId.get("s101");
const source = {
  ...currentSource,
  targetedStatus: { type: "electronic-package-status", path: "products" },
  filtering: {
    ...currentSource.filtering,
    definitions: [createEncPackageMapFilter(currentSource.workUnit), "displayScale", "usageBand"],
    defaultExcludedValues: [{ fieldName: "packageMapState", values: ["0"] }],
    useLookupOptions: true,
  },
};
const registry = {
  ...currentRegistry,
  definitions: currentRegistry.definitions.map((item) => (item.id === source.id ? source : item)),
  byId: new Map([...currentRegistry.byId, [source.id, source]]),
};
const symbolization = source.layerDefinitions[0].symbolization;
const normalize = (payload) => normalizeDataSourcePayload(payload, source);
const attributesOf = (aoi) => normalize([aoi]).products[0];
const resolveSymbol = (attributes) =>
  resolveCorrectionSymbol({ attributes, geometry: { type: "polygon" }, symbolization });

function createLayer(payload) {
  const normalized = normalize(payload);
  const graphics = normalized.layers[0].data.features.map(({ attributes, geometry }) => ({
    attributes,
    geometry: { ...geometry, type: "polygon" },
    symbol: resolveSymbol(attributes),
  }));
  // This matches the application-owned Esri Graphic transformer: featureKey is
  // layer-prefixed while productIdentityKey remains the source-aware identity.
  for (const graphic of graphics) {
    graphic.attributes.featureKey = `${source.layerDefinitions[0].id}:${graphic.attributes.productIdentityKey}`;
  }
  // Normalized products and layer attributes are the same application read model.
  const layer = {
    customId: "s101-products",
    appLayerId: "s101-products",
    layerType: "graphics",
    appLayerKind: "electronic-products",
    title: source.label,
    appSymbolization: symbolization,
    appLayerCapabilities: { supportsAttributeFilters: true, supportsProductSearch: true },
    graphics,
    _index: new Map(graphics.map((graphic) => [graphic.attributes.featureKey, graphic])),
  };
  graphics.forEach((graphic) => {
    graphic.layer = layer;
  });
  return layer;
}

test("one selectable Main-map provider makes exactly one live ENC AOI request", async () => {
  const calls = [];
  const load = createDataSourceLoader({
    get: async (...args) => {
      calls.push(args);
      return [];
    },
  });
  for (const provider of getRuntimeSelectableDataSources(registry)) await load(provider);
  assert.deepEqual(
    calls.map(([path]) => path),
    ["packages/map?productSpecification=S-101"]
  );
  await assert.rejects(load(registry.byId.get("s57")), /no loader/);
});

test("live DTO maps representative geometry, scalar fields and authoritative ordered members", () => {
  const raw = createLiveEncAoi();
  const result = normalize([raw]);
  const attributes = result.products[0];
  assert.equal(attributes.datasetName, raw.Attributes.DatasetName);
  assert.equal(attributes.productKey, raw.Attributes.DatasetName);
  assert.equal(attributes.status, 9);
  assert.equal(attributes.displayScale, 25000);
  assert.equal(attributes.usageBand, 3);
  assert.equal(attributes.errorMessage, "Representative error");
  assert.deepEqual(result.layers[0].data.features[0].geometry, JSON.parse(raw.Geometry));
  assert.deepEqual(attributes.workUnitStatus, {
    packageStatus: 4,
    errorMessage: "Package error",
    workflowStatus: 9,
    members: [
      { key: "s101", datasetName: "101DK0041149E", status: 10, errorMessage: null },
      { key: "s57", datasetName: "DK-WIRE-MAPPING-42", status: 15, errorMessage: "Member error" },
    ],
  });
  assert.equal(attributes.Package, undefined);
  assert.equal(attributes.package, undefined);
  assert.equal(result.products.length, 1);
});

test("camelCase aliases and numeric strings normalize identically", () => {
  function camel(value) {
    if (Array.isArray(value)) return value.map(camel);
    if (!value || typeof value !== "object") return value;
    return Object.fromEntries(
      Object.entries(value).map(([key, item]) => [key[0].toLowerCase() + key.slice(1), camel(item)])
    );
  }
  const raw = createLiveEncAoi();
  const aliases = camel(raw);
  aliases.attributes.status = "9";
  aliases.attributes.package.s101.status = "10";
  aliases.attributes.package.s57.status = "15";
  assert.deepEqual(attributesOf(aliases), attributesOf(raw));
});

test("registry declarations own member order and transport mapping without source-name branching", () => {
  const renamed = {
    ...source,
    id: "renamed-provider",
    label: "Other label",
    workUnit: {
      ...source.workUnit,
      primaryMemberKey: "primary",
      members: [{ key: "secondary" }, { key: "primary" }],
    },
    normalizer: {
      ...source.normalizer,
      packageMembers: {
        primary: { field: "S101", specification: 1 },
        secondary: { field: "S57", specification: 0 },
      },
    },
  };
  const result = normalizeDataSourcePayload([createLiveEncAoi()], renamed);
  assert.deepEqual(
    result.products[0].workUnitStatus.members.map(({ key, status }) => [key, status]),
    [
      ["secondary", 15],
      ["primary", 10],
    ]
  );
});

test("incomplete member status never substitutes a Product color for an unknown package", () => {
  for (const mutate of [
    (raw) => {
      delete raw.Attributes.Package;
    },
    (raw) => {
      delete raw.Attributes.Package.S57;
    },
    (raw) => {
      delete raw.Attributes.Package.S57.DatasetName;
    },
    (raw) => {
      raw.Attributes.Package.S57.Status = 999;
    },
    (raw) => {
      raw.Attributes.Package.S101.Status = null;
    },
  ]) {
    const raw = createLiveEncAoi();
    mutate(raw);
    const hasPackage = Boolean(raw.Attributes.Package);
    const attributes = attributesOf(raw);
    assert.equal(attributes.workUnitStatus?.packageStatus, hasPackage ? 4 : undefined);
    assert.deepEqual(
      resolveSymbol(attributes),
      getPackageCorrectionSymbol(hasPackage ? 4 : undefined)
    );
    const values = source.filtering.definitions[0].readValues({ attributes });
    assert.deepEqual(values, [hasPackage ? "4" : "unknown"]);
  }
});

test("contradictory package identities and malformed geometry fail the complete payload", () => {
  for (const mutate of [
    (raw) => {
      raw.Attributes.Package.SourceDatasetName = "OTHER";
    },
    (raw) => {
      raw.Attributes.Package.S101.DatasetName = "OTHER";
    },
    (raw) => {
      raw.Attributes.Package.S57.DatasetName = raw.Attributes.DatasetName;
    },
    (raw) => {
      raw.Attributes.Package.S57.ProductSpecification = 1;
    },
    (raw) => {
      raw.Attributes.Package.Layer = 2;
    },
  ]) {
    const raw = createLiveEncAoi();
    mutate(raw);
    assert.throws(() => normalize([createLiveEncAoi(), raw]), /contradictory/);
  }
  assert.throws(() => normalize([{ ...createLiveEncAoi(), Geometry: "invalid" }]));
  assert.throws(
    () => normalize([{ ...createLiveEncAoi(), Geometry: {} }]),
    /invalid Esri geometry/
  );
});

test("live symbol depends on Package.Status, never candidate or workflow status", () => {
  const first = attributesOf(createLiveEncAoi({ s101Status: 11, s57Status: 11 }));
  const mixed = attributesOf(createLiveEncAoi({ s101Status: 10, s57Status: 15 }));
  assert.deepEqual(resolveSymbol(first), getPackageCorrectionSymbol(4));
  assert.deepEqual(resolveSymbol(mixed), getPackageCorrectionSymbol(4));
  const workflowChanged = attributesOf(createLiveEncAoi({ workflowStatus: 5 }));
  assert.ok(areCorrectionSymbolsEquivalent(resolveSymbol(first), resolveSymbol(workflowChanged)));
  const held = attributesOf(createLiveEncAoi({ packageStatus: 5 }));
  assert.deepEqual(resolveSymbol(held), getPackageCorrectionSymbol(5));
  assert.equal(areCorrectionSymbolsEquivalent(resolveSymbol(first), resolveSymbol(held)), false);
});

test("live DTO feeds map-state filtering, independent facet counts and Product search", () => {
  const payload = [
    createLiveEncAoi({ packageStatus: 4 }),
    createLiveEncAoi({
      datasetName: "SECOND",
      s57DatasetName: "MAPPED-SECOND",
      packageStatus: 2,
      workflowStatus: 11,
      s101Status: 11,
      s57Status: 11,
      usageBand: 4,
      displayScale: 50000,
    }),
  ];
  const layer = createLayer(payload);
  const service = createAttributeFilterService({
    getStatuses: () => [9, 10, 11, 15].map((Id) => ({ Id, Name: String(Id) })),
    getUsages: () => [],
  });
  const search = createSourceAwareProductSearchIndex();
  const handlers = new Map();
  const coordinator = createDataSourceDerivedStateCoordinator({
    lifecycle: {
      subscribe(event, handler) {
        handlers.set(event, handler);
        return () => handlers.delete(event);
      },
    },
    filterService: service,
    productSearchIndex: search,
  });
  handlers.get("activated")({ source, sourceId: source.id, generation: 1, layers: [layer] });
  const counts = () =>
    Object.fromEntries(
      service
        .getValuesForField(source.id, "packageMapState")
        .map(({ value, count }) => [value, count])
    );
  assert.equal(counts()["4"], 1);
  assert.equal(counts()["2"], 1);
  assert.equal(service.getValuesForField(source.id, "status").length, 0);
  assert.equal(search.getEntries().length, 2);
  const total = service.getValuesForField(source.id, "packageMapState").length;
  service.setFilter(source.id, "packageMapState", ["4"], total);
  assert.equal(service.getLayerMetadata(source.id).visibleCount, 1);
  assert.equal(service.matchesGraphic(layer.graphics[0], layer), true);
  assert.equal(service.matchesGraphic(layer.graphics[1], layer), false);
  service.setFilter(source.id, "usageBand", ["4"], 2);
  assert.equal(counts()["4"], 0);
  assert.equal(counts()["2"], 1);
  assert.equal(service.getLayerMetadata(source.id).visibleCount, 0);
  service.setFilter(source.id, "packageMapState", ["2"], total);
  assert.equal(service.getLayerMetadata(source.id).visibleCount, 1);
  service.setRangeFilter(source.id, "displayScale", 25000, 25000, 25000, 50000);
  assert.equal(counts()["2"], 0);
  assert.equal(service.getLayerMetadata(source.id).visibleCount, 0);
  service.clearAll(source.id);
  const updated = createLayer([createLiveEncAoi({ packageStatus: 5, s57Status: 11 })]);
  handlers.get("refreshed")({ source, sourceId: source.id, generation: 2, layers: [updated] });
  assert.equal(search.getEntries().length, 1);
  assert.equal(service.getLayerMetadata(source.id).totalCount, 1);
  assert.equal(counts()["5"], 1);
  assert.equal(counts()["4"], 0);
  coordinator.destroy();
});

test("live refresh preserves representative Graphic identity and no-op symbol reference", () => {
  const layer = createLayer([createLiveEncAoi()]);
  const graphic = layer.graphics[0];
  const symbol = graphic.symbol;
  const unchanged = reconcileGraphicsLayers({
    currentLayers: [layer],
    candidateLayers: [createLayer([createLiveEncAoi()])],
  });
  assert.equal(unchanged.updatedGraphicsCount, 0);
  assert.equal(graphic.symbol, symbol);
  const workflowOnly = reconcileGraphicsLayers({
    currentLayers: [layer],
    candidateLayers: [createLayer([createLiveEncAoi({ workflowStatus: 5 })])],
  });
  assert.equal(workflowOnly.updatedGraphicsCount, 1);
  assert.equal(graphic.symbol, symbol);
  const changedMember = reconcileGraphicsLayers({
    currentLayers: [layer],
    candidateLayers: [createLayer([createLiveEncAoi({ s57Status: 11 })])],
  });
  assert.equal(changedMember.success, true);
  assert.equal(layer.graphics[0], graphic);
  assert.equal(layer.graphics.length, 1);
  assert.equal(graphic.attributes.workUnitStatus.members[1].status, 11);
  assert.deepEqual(graphic.symbol, symbol);
  const changedPackage = reconcileGraphicsLayers({
    currentLayers: [layer],
    candidateLayers: [createLayer([createLiveEncAoi({ packageStatus: 5, s57Status: 11 })])],
  });
  assert.equal(changedPackage.success, true);
  assert.equal(layer.graphics[0], graphic);
  assert.deepEqual(graphic.symbol, getPackageCorrectionSymbol(5));
});

test("superseded source generation cannot publish older live package member state", async () => {
  const deferred = [];
  let committed;
  const controller = createDataSourceController({
    registry,
    persistence: {
      read: () => ({ enabledSourceIds: ["s101"], status: "valid" }),
      write: () => true,
    },
    loadSource: () => new Promise((resolve) => deferred.push(resolve)),
    normalizeSource: normalizeDataSourcePayload,
    mapAdapter: {
      prepareSource: async ({ source, normalized, generation }) => ({
        sourceId: source.id,
        normalized,
        generation,
        layers: [],
        committed: false,
      }),
      commitSource(candidate, { isCurrent }) {
        if (!isCurrent()) return { committed: false };
        committed = candidate.normalized.products[0];
        candidate.committed = true;
        return { committed: true, layers: [], hoverReady: Promise.resolve() };
      },
      discardCandidate() {},
      removeSource() {},
      getSourceLayers: () => [],
    },
  });
  const first = controller.initialize();
  deferred[0]([createLiveEncAoi()]);
  await first;
  const older = controller.refreshActive();
  const newer = controller.refreshActive();
  deferred[2]([createLiveEncAoi({ s57Status: 11 })]);
  await newer;
  deferred[1]([createLiveEncAoi({ s57Status: 7 })]);
  await older;
  assert.equal(committed.workUnitStatus.members[1].status, 11);
  assert.deepEqual(controller.getActiveSourceIds(), ["s101"]);
  controller.destroy();
});

test("targeted ENC status agrees with the full AOI projection without geometry", () => {
  const aoi = createLiveEncAoi({ s101Status: 1, s57Status: 15 });
  aoi.Attributes.Package.HasActivePackage = false;
  const normalized = attributesOf(aoi);
  const patch = normalizeTargetedElectronicStatus(
    aoi.Attributes,
    source,
    aoi.Attributes.DatasetName
  );
  assert.equal(patch.status, normalized.status);
  assert.deepEqual(patch.workUnitStatus, normalized.workUnitStatus);
  assert.deepEqual(patch.workUnitMetadata, normalized.workUnitMetadata);
  assert.equal(patch.hasActivePackage, false);
  assert.equal(patch.errorMessage, normalized.errorMessage ?? null);
  assert.equal(Object.hasOwn(patch, "geometry"), false);
});

test("targeted ENC status fails closed on contradictory or incomplete identities", () => {
  const aoi = createLiveEncAoi();
  aoi.Attributes.Package.HasActivePackage = true;
  const correct = aoi.Attributes.DatasetName;
  assert.throws(
    () => normalizeTargetedElectronicStatus(aoi.Attributes, source, "OTHER"),
    /identity/
  );
  delete aoi.Attributes.Package.HasActivePackage;
  assert.throws(
    () => normalizeTargetedElectronicStatus(aoi.Attributes, source, correct),
    /incomplete/
  );
  aoi.Attributes.Package.HasActivePackage = true;
  aoi.Attributes.Package.S57.DatasetName = correct;
  assert.throws(
    () => normalizeTargetedElectronicStatus(aoi.Attributes, source, correct),
    /contradictory/
  );
});

test("targeted status updates existing ENC Graphic symbol and retains S-57 independently", () => {
  const original = createLiveEncAoi({ s101Status: 15, s57Status: 1 });
  const updated = createLiveEncAoi({ packageStatus: 0, s101Status: 1, s57Status: 1 });
  original.Attributes.Package.HasActivePackage = false;
  updated.Attributes.Package.HasActivePackage = false;
  const layer = createLayer([original]);
  const graphic = layer.graphics[0];
  const previousSymbol = graphic.symbol;
  const patch = normalizeTargetedElectronicStatus(
    updated.Attributes,
    source,
    updated.Attributes.DatasetName
  );
  applyGraphicAttributes(graphic, patch);
  assert.equal(layer.graphics[0], graphic);
  assert.equal(graphic.attributes.workUnitStatus.members[0].status, 1);
  assert.equal(graphic.attributes.workUnitStatus.members[1].status, 1);
  assert.equal(graphic.attributes.hasActivePackage, false);
  assert.equal(graphic.attributes.status, patch.status);
  assert.equal(areCorrectionSymbolsEquivalent(graphic.symbol, getPackageCorrectionSymbol(0)), true);
  assert.notDeepEqual(graphic.symbol, previousSymbol);
});

test("targeted status publishes to a real layer-prefixed ENC Graphic without AOI reload", async () => {
  const initial = createLiveEncAoi({ workflowStatus: 15, s101Status: 15, s57Status: 1 });
  const idle = createLiveEncAoi({
    packageStatus: 0,
    workflowStatus: 1,
    s101Status: 1,
    s57Status: 1,
  });
  initial.Attributes.Package.HasActivePackage = false;
  idle.Attributes.Package.HasActivePackage = false;
  const currentLayers = [];
  const registryLayers = new Map();
  const adapter = createDataSourceMapAdapter({
    map: {
      layers: currentLayers,
      add(layer) {
        currentLayers.push(layer);
      },
      remove(layer) {
        const index = currentLayers.indexOf(layer);
        if (index >= 0) currentLayers.splice(index, 1);
      },
    },
    layerRegistry: {
      registerLayer(layer) {
        registryLayers.set(layer.customId, layer);
      },
      unregisterLayer(layer) {
        registryLayers.delete(layer.customId);
      },
      getLayer(id) {
        return registryLayers.get(id) ?? null;
      },
    },
    createLayer: async () => createLayer([initial]),
  });
  const candidate = await adapter.prepareSource({
    source,
    normalized: normalize([initial]),
    generation: 1,
  });
  const committed = adapter.commitSource(candidate, { isCurrent: () => true });
  assert.equal(committed.committed, true);
  const graphic = committed.layers[0].graphics[0];
  const oldSymbol = graphic.symbol;
  const identity = graphic.attributes.productIdentityKey;
  assert.equal(graphic.attributes.featureKey, `${source.layerDefinitions[0].id}:${identity}`);
  // Exercise the real HTTP JSON envelope (ApiResponse<Attributes>) before
  // the map adapter. The direct AOI fixture alone missed the production failure.
  const load = createTargetedProductStatusLoader({
    request: async () => ({
      success: true,
      status: 200,
      data: { Success: true, Data: idle.Attributes, TotalHits: 1 },
    }),
  });
  const response = await load(source, idle.Attributes.DatasetName);
  const patch = normalizeTargetedElectronicStatus(response, source, idle.Attributes.DatasetName);
  const publication = adapter.publishProductStatus({
    source,
    datasetName: idle.Attributes.DatasetName,
    attributes: patch,
    isCurrent: () => true,
  });
  assert.deepEqual(
    { published: publication.published, changed: publication.changed },
    { published: true, changed: true }
  );
  assert.equal(committed.layers[0].graphics[0], graphic);
  assert.equal(graphic.attributes.workUnitStatus.members[0].status, 1);
  assert.equal(graphic.attributes.workUnitStatus.members[1].status, 1);
  assert.equal(graphic.attributes.productIdentityKey, identity);
  assert.equal(graphic.attributes.featureKey, `${source.layerDefinitions[0].id}:${identity}`);
  assert.notDeepEqual(graphic.symbol, oldSymbol);
  let popupRefreshes = 0;
  const popup = { visible: true, selectedFeature: graphic };
  reconcileSourceInteractions({
    sourceId: source.id,
    layers: committed.layers,
    view: { popup },
    refreshPopup(datasetName) {
      assert.equal(datasetName, idle.Attributes.DatasetName);
      assert.equal(graphic.attributes.workUnitStatus.members[0].status, 1);
      popupRefreshes += 1;
      return true;
    },
  });
  assert.equal(popupRefreshes, 1);
  assert.equal(popup.selectedFeature, graphic);
  const again = adapter.publishProductStatus({
    source,
    datasetName: idle.Attributes.DatasetName,
    attributes: patch,
    isCurrent: () => true,
  });
  assert.equal(again.published, true);
  assert.equal(again.changed, false);
});

test("targeted status rejects incomplete candidates even when Package.Status is known", () => {
  for (const mutate of [
    (raw) => {
      delete raw.Attributes.Package.S57;
    },
    (raw) => {
      raw.Attributes.Package.S57.Status = 999;
    },
    (raw) => {
      raw.Attributes.Package.S101.Status = null;
    },
  ]) {
    const raw = createLiveEncAoi({ packageStatus: 2 });
    raw.Attributes.Package.HasActivePackage = true;
    mutate(raw);
    const projected = attributesOf(raw);
    assert.equal(projected.workUnitStatus.packageStatus, 2);
    assert.deepEqual(resolveSymbol(projected), getPackageCorrectionSymbol(2));
    assert.throws(
      () => normalizeTargetedElectronicStatus(raw.Attributes, source, raw.Attributes.DatasetName),
      /incomplete/
    );
  }
});

test("only current identity-matched production refines aggregate Idle", () => {
  const values = (attributes) => source.filtering.definitions[0].readValues({ attributes });
  for (const [s101Status, s57Status] of [
    [9, 1],
    [13, 10],
    [10, 9],
    [9, 999],
  ]) {
    for (const packageStatus of [0, 2, 3, 4, 5, 8, 999]) {
      const raw = createLiveEncAoi({ packageStatus, s101Status, s57Status });
      raw.Attributes.Package.HasActivePackage = false;
      const attributes = attributesOf(raw);
      const expected = packageStatus === 999 ? "unknown" : String(packageStatus);
      const result = [packageStatus === 0 ? "in-production" : expected];
      assert.deepEqual(values(attributes), result);
      attributes.workUnitStatus.members.reverse();
      assert.deepEqual(values(attributes), result);
      assert.deepEqual(resolveSymbol(attributes), getPackageCorrectionSymbol(packageStatus));
    }
  }
  for (const mutate of [
    (a) => delete a.workUnitStatus.members,
    (a) => delete a.workUnitMetadata,
    (a) => delete a.workUnitStatus.members[0].datasetName,
    (a) => (a.workUnitStatus.members[0].datasetName = "OTHER"),
    (a) => (a.workUnitStatus.members[0].key = "unknown"),
    (a) => a.workUnitStatus.members.push(a.workUnitStatus.members[0]),
    (a) => (a.workUnitStatus.members[0].status = 999),
    (a) => (a.workUnitStatus.members[0].status = 13),
  ]) {
    const raw = createLiveEncAoi({ packageStatus: 0, s101Status: 9, s57Status: 14 });
    raw.Attributes.Package.HasActivePackage = true;
    const attributes = attributesOf(raw);
    mutate(attributes);
    assert.deepEqual(values(attributes), ["0"]);
  }
});

for (const targeted of [false, true]) {
  test(`${targeted ? "targeted" : "full"} refresh keeps production visible until Idle`, async () => {
    const calls = [];
    const lifecycle = createDataSourceLifecycle();
    const filterService = createAttributeFilterService({ getUsages: () => [] });
    const productSearchIndex = createSourceAwareProductSearchIndex();
    const coordinator = createDataSourceDerivedStateCoordinator({
      lifecycle,
      filterService,
      productSearchIndex,
    });
    let current;
    const mapAdapter = createDataSourceMapAdapter({
      map: {
        layers: [],
        add(layer) {
          this.layers.push(layer);
        },
        remove(layer) {
          this.layers.splice(this.layers.indexOf(layer), 1);
        },
      },
      createLayer: async () => createLayer([current]),
    });
    const controller = createDataSourceController({
      registry,
      lifecycle,
      mapAdapter,
      persistence: {
        read: () => ({ enabledSourceIds: [source.id], status: "valid" }),
        write: () => true,
      },
      loadSource: createDataSourceLoader({
        get: async (path) => {
          calls.push(path);
          return [current];
        },
      }),
      loadTargetedStatus: createTargetedProductStatusLoader({
        request: async (path) => {
          calls.push(path);
          return { success: true, data: { Success: true, Data: current.Attributes } };
        },
      }),
      normalizeSource: normalizeDataSourcePayload,
      normalizeTargetedStatus: normalizeTargetedElectronicStatus,
    });
    let original;
    try {
      for (const [packageStatus, s101Status, s57Status, value] of [
        [8, 8, 1, "8"],
        [0, 9, 1, "in-production"],
        [0, 10, 9, "in-production"],
        [2, 11, 11, "2"],
        [0, 13, 14, "0"],
      ]) {
        current = createLiveEncAoi({ packageStatus, s101Status, s57Status });
        current.Attributes.Package.HasActivePackage = packageStatus === 2;
        const name = current.Attributes.DatasetName;
        if (!original) await controller.initialize();
        else if (targeted) {
          const result = await controller.refreshProductStatus(source.id, name);
          assert.equal(result.changed, true, JSON.stringify(result));
        } else await controller.refreshActive();
        const graphic = mapAdapter.getSourceLayers(source.id)[0].graphics[0];
        original ??= graphic;
        assert.equal(graphic, original);
        assert.equal(graphic.attributes.workUnitStatus.packageStatus, packageStatus);
        assert.deepEqual(graphic.symbol, getPackageCorrectionSymbol(packageStatus));
        assert.equal(filterService.matchesGraphic(graphic), value !== "0");
        const entries = filterService.getValuesForField(source.id, "packageMapState");
        const counted = entries.filter((entry) => entry.count);
        assert.deepEqual(
          counted.map((entry) => entry.value),
          [value]
        );
        assert.equal(
          entries.reduce((sum, e) => sum + e.count, 0),
          1
        );
        assert.equal(productSearchIndex.getEntries().length, 1);
        assert.equal(productSearchIndex.getEntries()[0].graphic, graphic);
      }
      assert.equal(calls.length, 5);
      assert.equal(calls.filter((path) => path.endsWith("/status")).length, targeted ? 4 : 0);
    } finally {
      coordinator.destroy();
      controller.destroy();
    }
  });
}

test("production is one contextual option across Usage band and Display scale", () => {
  const layer = createLayer([
    createLiveEncAoi({ packageStatus: 0, s101Status: 9, s57Status: 10 }),
    createLiveEncAoi({
      datasetName: "OTHER",
      s57DatasetName: "OTHER-MAPPING",
      packageStatus: 0,
      s101Status: 13,
      s57Status: 14,
      usageBand: 4,
      displayScale: 50000,
    }),
  ]);
  const service = createAttributeFilterService({ getUsages: () => [] });
  service.replaceProvider({
    providerId: source.id,
    layers: [layer],
    filterDefinitions: source.filtering.definitions,
    defaultExcludedValues: source.filtering.defaultExcludedValues,
  });
  const count = (field, value) =>
    service.getValuesForField(source.id, field).find((entry) => entry.value === value).count;
  assert.equal(count("packageMapState", "in-production"), 1);
  assert.equal(count("packageMapState", "0"), 1);
  assert.equal(count("usageBand", "4"), 0);
  assert.equal(count("displayScale", "25000"), 1);
  service.setFilter(source.id, "usageBand", ["4"], 2);
  assert.equal(count("packageMapState", "in-production"), 0);
  service.clearAll();
  service.setRangeFilter(source.id, "displayScale", 25000, 25000, 25000, 50000);
  assert.equal(count("packageMapState", "0"), 0);
  assert.equal(count("packageMapState", "in-production"), 1);
  service.setFilter(source.id, "packageMapState", ["0"], 8);
  assert.equal(service.getLayerMetadata(source.id).visibleCount, 0);
});
