import assert from "node:assert/strict";
import { test } from "node:test";
import { readAttributeFilterSnapshot } from "../../map/filters/attributeFilterPersistence.js";
import { createDataSourceRegistry } from "../config/dataSourceRegistry.js";
import { createDataSourceDerivedStateCoordinator } from "../services/dataSourceDerivedStateCoordinator.js";
import { createAttributeFilterService } from "../../map/filters/attributeFilterService.js";
import { createSourceAwareProductSearchIndex } from "../../map/search/sourceAwareProductSearchIndex.js";

function createLayer(attributes) {
  const graphic = { attributes };
  const layer = {
    appLayerCapabilities: { supportsAttributeFilters: true, supportsProductSearch: true },
    graphics: { toArray: () => [graphic] },
  };
  graphic.layer = layer;
  return { graphic, layer };
}

test("packages filter by map state and ordinary products remain scalar", () => {
  const registry = createDataSourceRegistry({ isDevelopment: true });
  const pkg = registry.byId.get("s101");
  const simple = registry.byId.get("paper-charts");
  assert.equal(pkg.filtering.definitions[0].fieldName, "packageLifecycleMapState");
  assert.equal(typeof pkg.filtering.definitions[0].readValues, "function");
  assert.deepEqual(simple.filtering.definitions, ["status", "displayScale", "usageBand"]);

  const filterService = createAttributeFilterService({
    getStatuses: () => [],
    getUsages: () => [],
  });
  const searchIndex = createSourceAwareProductSearchIndex();
  const listeners = new Map();
  const coordinator = createDataSourceDerivedStateCoordinator({
    lifecycle: {
      subscribe(event, handler) {
        listeners.set(event, handler);
        return () => listeners.delete(event);
      },
    },
    filterService,
    productSearchIndex: searchIndex,
  });
  const original = createLayer({
    datasetName: "P1",
    productKey: "P1",
    status: 11,
    workUnitStatus: {
      packageStatus: 4,
      workflowStatus: 11,
      members: [
        { key: "s101", status: 15 },
        { key: "s57", status: 11 },
      ],
    },
  });
  listeners.get("activated")({
    source: pkg,
    sourceId: pkg.id,
    generation: 1,
    layers: [original.layer],
  });
  const values = () =>
    Object.fromEntries(
      filterService
        .getValuesForField(pkg.id, "packageLifecycleMapState")
        .map(({ value, count }) => [value, count])
    );
  assert.equal(values()["4"], 1);
  assert.equal(filterService.getValuesForField(pkg.id, "status").length, 0);
  assert.equal(searchIndex.getEntries().length, 1);

  filterService.setFilter(pkg.id, "packageLifecycleMapState", ["4"], 11);
  assert.equal(filterService.matchesGraphic(original.graphic, original.layer), true);
  filterService.setFilter(pkg.id, "packageLifecycleMapState", ["2"], 11);
  assert.equal(filterService.matchesGraphic(original.graphic, original.layer), false);

  const changedMembers = createLayer({
    ...original.graphic.attributes,
    status: 15,
    workUnitStatus: {
      packageStatus: 4,
      workflowStatus: 15,
      members: [
        { key: "s101", status: 2 },
        { key: "s57", status: 2 },
      ],
    },
  });
  listeners.get("refreshed")({
    source: pkg,
    sourceId: pkg.id,
    generation: 2,
    layers: [changedMembers.layer],
  });
  assert.equal(values()["4"], 1);
  assert.equal(filterService.matchesGraphic(changedMembers.graphic, changedMembers.layer), false);
  filterService.setFilter(pkg.id, "packageLifecycleMapState", ["4"], 11);
  assert.equal(filterService.matchesGraphic(changedMembers.graphic, changedMembers.layer), true);

  const unknown = createLayer({ datasetName: "P1", productKey: "P1", status: 15 });
  listeners.get("refreshed")({
    source: pkg,
    sourceId: pkg.id,
    generation: 3,
    layers: [unknown.layer],
  });
  assert.equal(filterService.matchesGraphic(unknown.graphic, unknown.layer), false);
  assert.equal(values().unknown, 1);

  const ordinary = createLayer({
    datasetName: "S1",
    productKey: "S1",
    status: 11,
    workUnitStatus: { packageStatus: 4, members: [{ status: 15 }] },
  });
  listeners.get("activated")({
    source: simple,
    sourceId: simple.id,
    generation: 1,
    layers: [ordinary.layer],
  });
  assert.deepEqual(
    filterService.getValuesForField(simple.id, "status").map(({ value, count }) => [value, count]),
    [["11", 1]]
  );
  assert.equal(filterService.getValuesForField(simple.id, "packageLifecycleMapState").length, 0);
  coordinator.destroy();
});

const defaults = ["8", "9", "2", "3", "12", "16", "4", "7", "5", "unknown"];
const field = (values, fieldName = "packageStatus") => ({ fieldName, mode: "values", values });

function setup() {
  const source = createDataSourceRegistry().byId.get("s101");
  const service = createAttributeFilterService({ getUsages: () => [] });
  const activate = (generation = 1, layers = []) =>
    service.replaceProvider({
      providerId: source.id,
      generation,
      layers,
      filterDefinitions: source.filtering.definitions,
      defaultExcludedValues: source.filtering.defaultExcludedValues,
      useLookupOptions: true,
    });
  const selected = () => service.getSelectedValues(source.id, "packageLifecycleMapState");
  return { service, activate, selected };
}

test("the complete ENC domain survives empty activation, clear, reset and replacement", () => {
  const { service, activate, selected } = setup();
  activate();
  const options = service.getValuesForField("s101", "packageLifecycleMapState");
  const values = options.map((entry) => entry.value);
  assert.deepEqual(values, ["0", ...defaults]);
  assert.ok(options.every((entry) => entry.count === 0));
  assert.deepEqual(selected(), new Set(defaults));
  service.clearAll();
  assert.equal(selected(), null);
  service.resetToDefaults();
  assert.deepEqual(selected(), new Set(defaults));
  const { layer, graphic } = createLayer({ workUnitStatus: { packageStatus: 0 } });
  activate(2, [layer]);
  assert.equal(service.matchesGraphic(graphic), false);
  graphic.attributes.workUnitStatus.packageStatus = undefined;
  assert.equal(service.matchesGraphic(graphic), true);
});

for (const pending of [true, false]) {
  test(`ENC migration after aliasing with ${pending ? "pending" : "active"} filters`, () => {
    for (const [fields, expected] of [
      [[], null],
      [[field([])], []],
      [[field(["0"])], ["0"]],
      [[field(["0", "4"])], ["0", "4", "7"]],
      [[field(["4"])], ["4", "7"]],
      [[field(["unknown"])], ["unknown"]],
      [[field(["2", "3", "4", "5"])], defaults],
      [[field(["5", "4", "3", "2", "unknown"])], defaults],
      [[field([2, 3, 4, 5, 8])], defaults],
      [[field(["2", "3", "4", "5", "8", "unknown"])], defaults],
      [[field(["2", "3", "4", "8"])], ["2", "12", "16", "3", "4", "7", "8"]],
      [[field(["9"], "status")], null],
      [[field(["0"]), field([], "packageLifecycleMapState")], []],
      [[field(["in-production"], "packageMapState")], ["9"]],
      [[field(["0"], "packageMapState"), field(["2"])], ["0"]],
      [[field(["0"], "packageLifecycleMapState"), field(["2"])], ["0"]],
    ]) {
      const { service, activate, selected } = setup();
      const other = { providerId: "other", fields: [field(["0"])] };
      const saved = { version: 2, sources: [{ providerId: "aoi", fields }, other] };
      const { snapshot } = readAttributeFilterSnapshot({
        storage: { getItem: () => JSON.stringify(saved) },
      });
      if (!pending) activate();
      assert.equal(service.applyFilterSnapshot(snapshot), true);
      if (pending) activate();
      const canonical = service.getFilterSnapshot();
      assert.deepEqual(canonical.sources[1], other);
      assert.deepEqual(selected(), expected === null ? null : new Set(expected));
      assert.equal(service.applyFilterSnapshot(canonical), true);
      assert.deepEqual(service.getFilterSnapshot(), canonical);
      service.suspendProvider("s101");
      activate(3);
      assert.deepEqual(service.getFilterSnapshot(), canonical);
      service.removeProvider("s101");
      activate(5);
      assert.deepEqual(selected(), new Set(defaults));
    }
  });
}

test("ENC migration preserves range and usage selections across failed activation", () => {
  const { service, activate, selected } = setup();
  const range = { fieldName: "displayScale", mode: "range", min: 100, max: 200 };
  const fields = [range, field(["3"], "usageBand"), field(["0"])];
  service.applyFilterSnapshot({ version: 2, sources: [{ providerId: "s101", fields }] });
  service.suspendProvider("s101");
  activate(2, [createLayer({ usageBand: 3, displayScale: 150 }).layer]);
  assert.deepEqual(selected(), new Set(["0"]));
  assert.deepEqual(service.getSelectedValues("s101", "usageBand"), new Set(["3"]));
  assert.deepEqual(service.getRangeFilter("s101", "displayScale"), {
    mode: "range",
    min: 100,
    max: 200,
  });
});
