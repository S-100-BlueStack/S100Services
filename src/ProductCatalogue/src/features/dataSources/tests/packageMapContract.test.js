import assert from "node:assert/strict";
import test from "node:test";
import { createDataSourceRegistry } from "../config/dataSourceRegistry.js";
import {
  normalizeMapSourcePayload,
  normalizeTargetedElectronicStatus,
} from "../services/dataSourceNormalizer.js";
import { createDataSourceLoader } from "../services/dataSourceLoader.js";
import { createTargetedProductStatusLoader } from "../services/targetedProductStatusLoader.js";
import { createPopupProductMetadataColumns } from "../../map/popups/popupProductMetadata.js";
import { lifecycleLabel, packageLifecycleLabel } from "../domain/packageLifecycle.js";
import { createAttributeFilterService } from "../../map/filters/attributeFilterService.js";

const source = createDataSourceRegistry().byId.get("s101");
const geometry = JSON.stringify({
  rings: [
    [
      [10, 55],
      [11, 55],
      [11, 56],
      [10, 56],
      [10, 55],
    ],
  ],
  spatialReference: { wkid: 4326 },
});

function mapPackage(status = "Idle", held = false, secondary = true) {
  return {
    packageId: "11111111-1111-1111-1111-111111111111",
    packageName: "PRIMARY",
    status,
    held,
    catalogueConflict: false,
    products: [
      {
        productId: "22222222-2222-2222-2222-222222222222",
        datasetName: "PRIMARY",
        productSpecification: "S-101",
        status: "Validating",
        publishedEdition: 3,
        publishedUpdate: 2,
        aoi: geometry,
        specificUsage: 4,
        optimumDisplayScale: 90000,
      },
      ...(secondary
        ? [
            {
              productId: "33333333-3333-3333-3333-333333333333",
              datasetName: "MAPPED",
              productSpecification: "S-57",
              status: "Rejected",
              publishedEdition: 7,
              publishedUpdate: 1,
              aoi: null,
            },
          ]
        : []),
    ],
  };
}

test("Main Map reads exactly one package projection and keeps authoritative member metadata", async () => {
  const calls = [];
  const load = createDataSourceLoader({
    get: async (path) => {
      calls.push(path);
      return [mapPackage("Validating")];
    },
  });
  const result = normalizeMapSourcePayload(await load(source), source);
  assert.deepEqual(calls, ["packages/map?productSpecification=S-101"]);
  assert.equal(result.products.length, 1);
  const a = result.products[0];
  assert.equal(a.productKey, "PRIMARY");
  assert.equal(a.packageId, mapPackage().packageId);
  assert.equal(a.displayScale, 90000);
  assert.equal(a.usageBand, 4);
  assert.equal(a.workUnitStatus.packageStatus, 9);
  assert.equal(a.workUnitStatus.lifecycleStatus, "Validating");
  assert.deepEqual(result.layers[0].data.features[0].geometry, JSON.parse(geometry));
  const columns = createPopupProductMetadataColumns(a, { workUnit: source.workUnit });
  assert.deepEqual(
    columns.map(({ item }) => [item.datasetName, item.edition, item.update, item.lifecycleStatus]),
    [
      ["PRIMARY", 3, 2, "Validating"],
      ["MAPPED", 7, 1, "Rejected"],
    ]
  );
});

test("single-product packages render only the actual member", () => {
  const [a] = normalizeMapSourcePayload([mapPackage("Idle", false, false)], source).products;
  assert.equal(createPopupProductMetadataColumns(a, { workUnit: source.workUnit }).length, 1);
});

test("every named lifecycle has an explicit package group; Hold does not replace raw lifecycle", () => {
  for (const [status, group] of Object.entries({
    Idle: 0,
    ChangesDetected: 8,
    Exporting: 9,
    Exported: 9,
    Validating: 9,
    ReadyForDistribution: 2,
    InTransit: 3,
    AcceptedForDistribution: 12,
    Cataloguing: 16,
    Error: 4,
    Rejected: 7,
  })) {
    const [a] = normalizeMapSourcePayload([mapPackage(status)], source).products;
    assert.equal(a.workUnitStatus.packageStatus, group);
    assert.equal(packageLifecycleLabel(a.workUnitStatus), lifecycleLabel(status));
  }
  const [held] = normalizeMapSourcePayload([mapPackage("Validating", true)], source).products;
  assert.equal(held.workUnitStatus.packageStatus, 5);
  assert.equal(packageLifecycleLabel(held.workUnitStatus), "Hold · Validating");
  const [unknown] = normalizeMapSourcePayload([mapPackage("Future")], source).products;
  assert.equal(unknown.workUnitStatus.packageStatus, undefined);
});

test("targeted read uses canonical package detail without replacing geometry", async () => {
  const payload = mapPackage("InTransit");
  const calls = [];
  const load = createTargetedProductStatusLoader({
    request: async (path, options) => {
      calls.push([path, options.method]);
      return { success: true, data: payload };
    },
  });
  const result = normalizeTargetedElectronicStatus(
    await load(source, "PRIMARY"),
    source,
    "PRIMARY"
  );
  assert.deepEqual(calls, [["packages/PRIMARY", "GET"]]);
  assert.equal(result.workUnitStatus.packageStatus, 3);
  assert.equal(result.packageId, payload.packageId);
  assert.equal(Object.hasOwn(result, "geometry"), false);
  assert.throws(() => normalizeTargetedElectronicStatus(payload, source, "OTHER"), /identity/);
});

test("invalid package and product identities, geometry and legacy DTO fail closed", () => {
  const invalid = [
    [{ Attributes: {}, Geometry: geometry }],
    [mapPackage(), mapPackage()],
    [{ ...mapPackage(), packageId: "" }],
    [{ ...mapPackage(), packageName: "OTHER" }],
    [{ ...mapPackage(), products: [] }],
    [{ ...mapPackage(), products: [mapPackage().products[0], mapPackage().products[0]] }],
    [{ ...mapPackage(), products: [{ ...mapPackage().products[0], aoi: "{}" }] }],
  ];
  for (const payload of invalid) assert.throws(() => normalizeMapSourcePayload(payload, source));
});

test("defaults hide only Idle, count exact package groups and expose usage labels", () => {
  const service = createAttributeFilterService();
  const packages = [mapPackage("Idle"), mapPackage("Validating", true), mapPackage("Future")].map(
    (pkg, index) => ({
      ...pkg,
      packageId: `${index + 4}1111111-1111-1111-1111-111111111111`,
      packageName: `PRIMARY${index}`,
      products: [
        {
          ...pkg.products[0],
          datasetName: `PRIMARY${index}`,
          productId: `${index + 7}2222222-2222-2222-2222-222222222222`,
        },
      ],
    })
  );
  const graphics = normalizeMapSourcePayload(packages, source).products.map((attributes) => ({
    attributes,
  }));
  const layer = { graphics, appLayerCapabilities: { supportsAttributeFilters: true } };
  for (const graphic of graphics) graphic.layer = layer;
  service.replaceProvider({
    providerId: source.id,
    generation: 1,
    layers: [layer],
    filterDefinitions: source.filtering.definitions,
    defaultExcludedValues: source.filtering.defaultExcludedValues,
    useLookupOptions: source.filtering.useLookupOptions,
  });
  assert.equal(service.getLayerMetadata(source.id).visibleCount, 2);
  assert.equal(
    service.getValuesForField(source.id, "usageBand").find((entry) => entry.value === "4").label,
    "Approach"
  );
});

test("Main Map bootstrap does not call either retired lookup endpoint", async (t) => {
  const calls = [];
  const previousWindow = globalThis.window;
  globalThis.window = { setTimeout, clearTimeout };
  t.after(() => {
    globalThis.window = previousWindow;
  });
  t.mock.method(globalThis, "fetch", async (path) => {
    calls.push(path);
    return Response.json({ sendToIcEnc: { mode: "Disabled", available: false } });
  });
  const { loadAppData } = await import("../../data/services/dataLoader.js");
  assert.deepEqual(await loadAppData(), { layers: [] });
  assert.deepEqual(calls, ["/lookup/capabilities"]);
});

test("targeted publication retains geometry and rejects changed persisted membership", async () => {
  const { createDataSourceMapAdapter } = await import("../map/dataSourceMapAdapter.js");
  const normalized = normalizeMapSourcePayload([mapPackage("Idle")], source);
  const feature = normalized.layers[0].data.features[0];
  const graphic = {
    attributes: {
      ...feature.attributes,
      featureKey: `s101-products:${feature.attributes.productIdentityKey}`,
    },
    geometry: { ...feature.geometry, type: "polygon" },
  };
  const layer = {
    customId: "s101-products",
    appLayerId: "s101-products",
    appSymbolization: source.layerDefinitions[0].symbolization,
    graphics: [graphic],
    _index: new Map([[graphic.attributes.featureKey, graphic]]),
  };
  graphic.layer = layer;
  const layers = [];
  const registered = new Map();
  const adapter = createDataSourceMapAdapter({
    map: { layers, add: (value) => layers.push(value), remove: () => {} },
    layerRegistry: {
      registerLayer: (value) => registered.set(value.customId, value),
      unregisterLayer: (value) => registered.delete(value.customId),
      getLayer: (id) => registered.get(id),
    },
    createLayer: async () => layer,
  });
  const candidate = await adapter.prepareSource({ source, normalized, generation: 1 });
  assert.equal(adapter.commitSource(candidate, { isCurrent: () => true }).committed, true);
  const originalGeometry = graphic.geometry;
  const publish = (payload, isCurrent = () => true) =>
    adapter.publishProductStatus({
      source,
      datasetName: "PRIMARY",
      attributes: normalizeTargetedElectronicStatus(payload, source, "PRIMARY"),
      isCurrent,
    });
  assert.equal(publish(mapPackage("Validating")).published, true);
  assert.equal(graphic.attributes.workUnitStatus.packageStatus, 9);
  assert.equal(graphic.geometry, originalGeometry);
  assert.equal(publish(mapPackage("Idle", false, false)).reason, "package-membership-changed");
  assert.equal(publish(mapPackage("Idle"), () => false).published, false);
  assert.equal(graphic.attributes.workUnitStatus.packageStatus, 9);
});
