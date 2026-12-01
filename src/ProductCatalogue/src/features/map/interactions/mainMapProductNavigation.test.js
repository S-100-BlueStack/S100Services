import assert from "node:assert/strict";
import test from "node:test";

import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import { createDataSourceMapAdapter } from "../../dataSources/map/dataSourceMapAdapter.js";
import { createDataSourceController } from "../../dataSources/services/dataSourceController.js";
import { createDataSourceDerivedStateCoordinator } from "../../dataSources/services/dataSourceDerivedStateCoordinator.js";
import { createDataSourceLifecycle } from "../../dataSources/services/dataSourceLifecycle.js";
import { createDataSourceProductStateCoordinator } from "../../dataSources/services/dataSourceProductStateCoordinator.js";
import {
  addProductCollectionProduct,
  clearProductCollection,
  getProductCollectionSnapshot,
  removeProductCollectionProduct,
} from "../../productCollection/state/productCollectionStore.js";
import { resolveProductContext } from "../../products/domain/productContext.js";
import { getLayerDefinition, PRODUCT_CORRECTIONS_LAYER_ID } from "../config/layerDefinitions.js";
import { registerLayer, unregisterLayer } from "../core/layerRegistry.js";
import { createAttributeFilterService } from "../filters/attributeFilterService.js";
import { fetchPopupProductRefresh } from "../popups/popupBackendSync.js";
import { createSourceAwareProductSearchIndex } from "../search/sourceAwareProductSearchIndex.js";
import { createCompatibilityDerivedStateAdapter } from "../services/compatibilityDerivedStateAdapter.js";
import { bindMainMapProductNavigation } from "./bindMainMapProductNavigation.js";
import { bindOverlapPicker } from "./overlapPicker.js";

const flush = () => new Promise((resolve) => setImmediate(resolve));

function point(x = 12) {
  return { type: "point", x, y: 56 };
}

function product(key = "P", datasetName = "Shared name", extra = {}) {
  return { key, datasetName, ...extra };
}

function createLayer(definition, features, revision) {
  const layer = {
    type: "graphics",
    layerType: "graphics",
    customId: definition.id,
    appLayerId: definition.id,
    appLayerKind: definition.layerKind,
    appLayerCapabilities: definition.capabilities,
    title: `Fixture layer ${revision}`,
    visible: true,
    addMany(graphics) {
      this.graphics.push(...graphics);
      for (const graphic of graphics) graphic.layer = this;
    },
    removeMany(graphics) {
      this.graphics = this.graphics.filter((graphic) => !graphics.includes(graphic));
    },
    removeAll() {
      this.graphics = [];
    },
    destroy() {},
    graphics: [],
  };
  layer.addMany(features);
  layer._index = new Map(features.map((graphic) => [graphic.attributes.featureKey, graphic]));
  return layer;
}

async function setup(t, { activate = ["s101", "s102"] } = {}) {
  clearProductCollection();
  const frames = [];
  const previousWindow = globalThis.window;
  const previousDocument = globalThis.document;
  const previousRequestFrame = globalThis.requestAnimationFrame;
  globalThis.window = { requestAnimationFrame: (frame) => frames.push(frame) };
  globalThis.requestAnimationFrame = window.requestAnimationFrame;
  globalThis.document = new EventTarget();
  const registry = createDataSourceRegistry({
    env: { VITE_ENABLE_S102: "true" },
    configuredSourceIds: ["s101", "s102"],
  });
  const lifecycle = createDataSourceLifecycle();
  const filterService = createAttributeFilterService();
  const productSearchIndex = createSourceAwareProductSearchIndex();
  const derived = createDataSourceDerivedStateCoordinator({
    lifecycle,
    filterService,
    productSearchIndex,
  });
  const collectionState = createDataSourceProductStateCoordinator({ lifecycle });
  const map = {
    layers: [],
    add(layer) {
      this.layers.push(layer);
    },
    remove(layer) {
      this.layers = this.layers.filter((candidate) => candidate !== layer);
    },
  };
  const mapAdapter = createDataSourceMapAdapter({
    map,
    createLayer: async (_stagingMap, definition) =>
      createLayer(definition, definition.data.graphics, definition.data.revision),
  });
  const payloads = new Map(registry.definitions.map(({ id }) => [id, { products: [product()] }]));
  const controller = createDataSourceController({
    registry,
    persistence: { write() {} },
    loadSource: async (source) => {
      const payload = payloads.get(source.id);
      if (payload instanceof Error) throw payload;
      return payload;
    },
    normalizeSource: ({ products, revision = 0 }, source) => ({
      products: products.map(({ key, datasetName }) => ({ productKey: key, datasetName })),
      layers: source.layerDefinitions.map((definition) => ({
        layerId: definition.id,
        data: {
          revision,
          graphics: products.map(({ key, datasetName, geometry = point(), objectId = 1 }) => {
            const id = JSON.stringify([source.id, key]);
            return {
              geometry,
              visible: true,
              attributes: {
                sourceId: source.id,
                productType: source.productType,
                productKey: key,
                productIdentityKey: id,
                datasetName,
                displayScale: 10000,
                OBJECTID: objectId,
                featureKey: id,
              },
            };
          }),
        },
      })),
    }),
    mapAdapter,
    lifecycle,
  });
  const moves = [];
  const popups = [];
  const warnings = [];
  const requests = [];
  const reads = [];
  const handlers = new Map();
  const view = {
    closing: 0,
    on(name, handler) {
      handlers.set(name, handler);
      return { remove: () => handlers.delete(name) };
    },
    popup: { visible: false, content: null, selectedFeature: null },
    goTo(target, options) {
      const move = Promise.withResolvers();
      const animation = {
        state: "running",
        stops: 0,
        stop() {
          this.stops++;
          this.state = "stopped";
        },
      };
      this.animation = animation;
      moves.push({ ...move, target, options, animation });
      return move.promise;
    },
    openPopup(options) {
      popups.push(options);
      Object.assign(this.popup, {
        visible: true,
        content: options.content ?? null,
        selectedFeature: options.features?.[0] ?? null,
      });
      if (!options.features?.length) return;
      const productContext = resolveProductContext({ graphic: options.features[0] });
      reads.push(
        fetchPopupProductRefresh({
          productContext,
          datasetName: productContext.datasetName,
          fetchProduct: async (name) => {
            requests.push([productContext.sourceId, name]);
            return { success: false };
          },
        })
      );
    },
    closePopup() {
      this.closing++;
      this.popup.visible = false;
    },
  };
  const warn = (title) => warnings.push(title);
  const bind = () =>
    bindMainMapProductNavigation({
      view,
      filterService,
      productSearchIndex,
      registry,
      controller,
      mapAdapter,
      warn,
    });
  const navigation = bind();
  t.after(() => {
    navigation.destroy();
    derived.destroy();
    collectionState.destroy();
    controller.destroy();
    clearProductCollection();
    globalThis.window = previousWindow;
    globalThis.document = previousDocument;
    globalThis.requestAnimationFrame = previousRequestFrame;
  });
  for (const id of activate) {
    assert.equal((await controller.setSourceEnabled(id, true)).success, true);
  }
  const getGraphic = (sourceId, index = 0) =>
    mapAdapter.getSourceLayers(sourceId)[0].graphics[index];
  return {
    registry,
    lifecycle,
    filterService,
    productSearchIndex,
    controller,
    mapAdapter,
    payloads,
    warnings,
    moves,
    view,
    popups,
    requests,
    reads,
    handlers,
    navigation,
    bind,
    getGraphic,
    collect(sourceId, index) {
      return addProductCollectionProduct(
        resolveProductContext({
          graphic: getGraphic(sourceId, index),
        })
      ).item;
    },
    flushFrames() {
      while (frames.length) frames.shift()();
    },
    async complete(index) {
      const move = moves[index];
      move.animation.state = "finished";
      move.resolve();
      await flush();
      while (frames.length) frames.shift()();
      await flush();
    },
  };
}

test("Collection and search use exact provider Graphics and the ordinary popup request boundary", async (t) => {
  const h = await setup(t);
  const cleanup = bindOverlapPicker(h.view, { navigation: h.navigation });
  t.after(cleanup);
  for (const sourceId of ["s101", "s102"]) {
    const graphic = h.getGraphic(sourceId);
    const item = h.collect(sourceId);
    const entry = h.productSearchIndex.getEntries().find((match) => match.sourceId === sourceId);
    assert.equal(entry.productKey, item.id);
    assert.notEqual(entry.id, item.id);
    assert.equal(h.productSearchIndex.resolve(item.id), null);

    h.view.hitTest = async () => ({ results: [{ graphic }] });
    await h.handlers.get("click")({ mapPoint: point() });
    graphic.visible = false; // Outside rendering scale is independent of attribute eligibility.
    const expectedReads = sourceId === "s101" ? 1 : 0;
    const before = h.requests.length;
    const search = h.navigation.begin("search").select(() => h.navigation.resolveSearch(entry.id));
    assert.equal(h.requests.length, before);
    await h.complete(h.moves.length - 1);
    await search;
    assert.equal(h.requests.length - before, expectedReads);
    const locate = h.navigation.locate(item.id);
    assert.equal(h.requests.length - before, expectedReads);
    await h.complete(h.moves.length - 1);
    await locate;
    assert.equal(h.requests.length - before, 2 * expectedReads);
    assert.deepEqual(
      h.popups.slice(-3).map((popup) => popup.features[0]),
      [graphic, graphic, graphic]
    );
    assert.deepEqual(h.popups.at(-1).location, point());
    assert.equal(graphic.visible, false);
  }
  assert.equal(h.reads.length, 6);
  assert.deepEqual(h.requests, Array(3).fill(["s101", "Shared name"]));
  assert.equal(getProductCollectionSnapshot().count, 2);
});

test("newer invalid Collection intents still retire an older move", async (t) => {
  for (const scenario of ["missing", "inactive", "filtered", "ambiguous", "invalid geometry"]) {
    await t.test(scenario, async (t) => {
      const h = await setup(t);
      const enc = h.collect("s101");
      const bathymetry = h.collect("s102");
      let olderId = enc.id;
      let newerId = bathymetry.id;
      if (scenario === "missing") newerId = "removed row";
      if (scenario === "inactive") {
        await h.controller.setSourceEnabled("s102", false);
        addProductCollectionProduct(bathymetry);
      }
      if (scenario === "filtered") {
        assert.equal(
          h.filterService.setRangeFilter("s101", "displayScale", 20000, 30000, 1000, 100000),
          true
        );
        olderId = bathymetry.id;
        newerId = enc.id;
      }
      if (scenario === "ambiguous") {
        h.productSearchIndex.replaceProvider({
          providerId: "duplicate-provider",
          sourceId: "s102",
          layers: [h.getGraphic("s102").layer],
        });
      }
      if (scenario === "invalid geometry") h.getGraphic("s102").geometry = point(NaN);
      const older = h.navigation.locate(olderId);
      assert.equal(h.moves.length, 1);
      const newer = h.navigation.locate(newerId);
      assert.equal(h.moves.length, 1);
      await newer;
      assert.equal(h.moves[0].animation.stops, 1);
      await h.complete(0);
      await older;
      assert.equal(h.popups.length, 0);
      assert.equal(h.requests.length, 0);
      assert.deepEqual(h.warnings, [
        scenario === "filtered"
          ? "Product hidden by filters"
          : scenario === "invalid geometry"
            ? "Product location unavailable"
            : "Product no longer available",
      ]);
    });
  }
});

test("same-source keys remain distinct across rename and detached or contradictory Graphics fail closed", async (t) => {
  const h = await setup(t, { activate: [] });
  h.payloads.set("s101", { products: [product("first"), product("second")] });
  await h.controller.setSourceEnabled("s101", true);
  const second = h.collect("s101", 1);
  h.payloads.set("s101", { products: [product("first"), product("second", "Renamed")] });
  await h.controller.setSourceEnabled("s101", true);
  assert.equal(getProductCollectionSnapshot().items[0].datasetName, "Renamed");
  const pending = h.navigation.locate(second.id);
  await h.complete(0);
  await pending;
  assert.equal(h.popups[0].features[0], h.getGraphic("s101", 1));

  const graphic = h.getGraphic("s101", 1);
  graphic.attributes.productIdentityKey = JSON.stringify(["s101", "first"]);
  await h.navigation.locate(second.id);
  graphic.attributes.productIdentityKey = second.id;
  graphic.layer.removeMany([graphic]); // Retain a stale layer-index reference.
  await h.navigation.locate(second.id);
  assert.equal(h.moves.length, 1);
  assert.equal(h.warnings.length, 2);
});

test("real filter publication precedes index replacement and retires a pending locate", async (t) => {
  const h = await setup(t);
  const item = h.collect("s101");
  const old = h.getGraphic("s101");
  const order = [];
  h.filterService.subscribe(() => order.push("filter"));
  h.productSearchIndex.subscribe(() => order.push("index"));
  const pending = h.navigation.locate(item.id);
  h.payloads.set("s101", {
    revision: 1,
    products: [product("P", "Renamed", { geometry: point(13) })],
  });
  assert.equal((await h.controller.setSourceEnabled("s101", true)).success, true);
  assert.deepEqual(order, ["filter", "index"]);
  assert.notEqual(h.getGraphic("s101"), old);
  assert.equal(getProductCollectionSnapshot().items[0].datasetName, "Renamed");
  await h.complete(0);
  await pending;
  assert.equal(h.popups.length, 0);
  assert.equal(h.moves.length, 1);
  const latest = h.navigation.locate(item.id);
  await h.complete(1);
  await latest;
  assert.equal(h.popups[0].features[0], h.getGraphic("s101"));

  const empty = h.navigation.locate(item.id);
  h.payloads.set("s101", { revision: 1, products: [] });
  await h.controller.setSourceEnabled("s101", true);
  await h.complete(2);
  await empty;
  assert.equal(h.popups.length, 1);
  assert.equal(getProductCollectionSnapshot().count, 0);
});

test("failed refresh retains last-good selection; Collection removal and teardown cannot revive it", async (t) => {
  const h = await setup(t);
  const enc = h.collect("s101");
  const first = h.navigation.locate(enc.id);
  h.collect("s102");
  h.payloads.set("s101", new Error("failed fixture refresh"));
  const result = await h.controller.setSourceEnabled("s101", true, { silent: true });
  assert.equal(result.retainedPreviousRepresentation, true);
  await h.complete(0);
  await first;
  assert.equal(h.popups.length, 1);

  const removed = h.navigation.locate(enc.id);
  removeProductCollectionProduct(enc);
  addProductCollectionProduct(enc);
  await h.complete(1);
  await removed;
  assert.equal(h.popups.length, 1);

  const old = h.navigation.locate(enc.id);
  h.navigation.destroy();
  const next = h.bind();
  t.after(next.destroy);
  const current = next.locate(enc.id);
  await h.complete(3);
  await h.complete(2);
  await Promise.all([old, current]);
  assert.equal(h.popups.length, 2);
});

test("explicit compatibility provider preserves deterministic representatives without a registry fallback", async (t) => {
  const h = await setup(t, { activate: [] });
  const definition = getLayerDefinition(PRODUCT_CORRECTIONS_LAYER_ID);
  const createGraphic = (objectId) => ({
    geometry: point(objectId),
    attributes: { datasetName: "Legacy", productKey: "LEGACY", OBJECTID: objectId },
  });
  const preferred = createGraphic(2);
  const layer = createLayer(definition, [createGraphic(10), preferred], 0);
  registerLayer(layer);
  t.after(() => unregisterLayer(layer));
  const adapter = createCompatibilityDerivedStateAdapter(h);
  adapter.replace([layer]);
  const item = addProductCollectionProduct(resolveProductContext({ graphic: preferred })).item;
  const pending = h.navigation.locate(item.id);
  await h.complete(0);
  await pending;
  assert.equal(h.popups[0].features[0], preferred);
});

test("later search and Collection choices win in either completion order", async (t) => {
  const h = await setup(t);
  const enc = h.collect("s101");
  const bathymetry = h.collect("s102");
  const search = (item) => {
    const entry = h.productSearchIndex
      .getEntries()
      .find(({ sourceId }) => sourceId === item.sourceId);
    return h.navigation.begin("search").select(() => h.navigation.resolveSearch(entry.id));
  };
  for (const [first, second] of [
    [() => h.navigation.locate(enc.id), () => h.navigation.locate(bathymetry.id)],
    [() => search(enc), () => h.navigation.locate(bathymetry.id)],
    [() => h.navigation.locate(enc.id), () => search(bathymetry)],
  ]) {
    for (const newestFirst of [true, false]) {
      const count = h.popups.length;
      const olderMove = h.moves.length;
      const older = first();
      const newer = second();
      const order = [olderMove, olderMove + 1];
      if (newestFirst) order.reverse();
      for (const index of order) await h.complete(index);
      await Promise.all([older, newer]);
      assert.equal(h.popups.length, count + 1);
      assert.equal(h.popups.at(-1).features[0], h.getGraphic("s102"));
    }
  }
});

test("an invalid newer locate retires a pending hit test", async (t) => {
  const h = await setup(t);
  const cleanup = bindOverlapPicker(h.view, { navigation: h.navigation });
  t.after(cleanup);
  const hit = Promise.withResolvers();
  h.view.hitTest = () => hit.promise;
  const click = h.handlers.get("click");
  const lateClick = click({ mapPoint: point() });
  await h.navigation.locate("removed item");
  const results = [{ graphic: h.getGraphic("s101") }, { graphic: h.getGraphic("s102") }];
  hit.resolve({ results });
  await lateClick;
  assert.equal(h.popups.length, 0);
  assert.equal(h.view.closing, 0);
});

function installOverlapPicker(t, h) {
  t.after(bindOverlapPicker(h.view, { navigation: h.navigation }));
  let headerLookups = 0;
  document.querySelector = () => {
    headerLookups++;
    return null;
  };
  document.createElement = () => ({
    children: [],
    style: {},
    appendChild(child) {
      this.children.push(child);
    },
    addEventListener(_name, listener) {
      this.click = listener;
    },
  });
  return {
    get headerLookups() {
      return headerLookups;
    },
    async open() {
      h.view.hitTest = async () => ({
        results: ["s101", "s102"].map((source) => ({ graphic: h.getGraphic(source) })),
      });
      await h.handlers.get("click")({ mapPoint: point() });
      assert.equal(h.view.popup.visible, true);
      assert.equal(h.view.popup.selectedFeature, null);
      return h.view.popup.content;
    },
  };
}

test("a filter change retires the visible picker even when both Products still match", async (t) => {
  const h = await setup(t);
  const picker = installOverlapPicker(t, h);
  const content = await picker.open();
  const headerLookups = picker.headerLookups;
  const filterControl = {};
  document.activeElement = filterControl;
  assert.equal(
    h.filterService.setRangeFilter("s101", "displayScale", 5000, 15000, 1000, 100000),
    true
  );
  for (const id of ["s101", "s102"]) {
    const graphic = h.getGraphic(id);
    assert.equal(h.filterService.matchesGraphic(graphic, graphic.layer), true);
  }
  assert.equal(h.view.popup.visible, false);
  assert.equal(h.view.closing, 1);
  assert.equal(document.activeElement, filterControl);
  content.children[0].click();
  h.flushFrames();
  assert.equal(picker.headerLookups, headerLookups);
  assert.equal(h.popups.length, 1);
  assert.equal(h.requests.length, 0);
});

test("committed source refresh retires the visible picker before old choices can act", async (t) => {
  const h = await setup(t);
  const picker = installOverlapPicker(t, h);
  const content = await picker.open();
  const oldGraphic = h.getGraphic("s101");
  h.payloads.set("s101", { revision: 1, products: [product()] });
  assert.equal((await h.controller.setSourceEnabled("s101", true)).success, true);
  assert.notEqual(h.getGraphic("s101"), oldGraphic);
  assert.equal(h.view.popup.visible, false);
  content.children[0].click();
  assert.equal(h.popups.length, 1);
  assert.equal(h.view.closing, 1);
});

test("an unsuccessful newer locate retires the visible picker without moving newer focus", async (t) => {
  const h = await setup(t);
  const picker = installOverlapPicker(t, h);
  const content = await picker.open();
  const collectionButton = {};
  document.activeElement = collectionButton;
  await h.navigation.locate("removed item");
  assert.equal(h.view.popup.visible, false);
  assert.equal(h.view.closing, 1);
  assert.equal(h.moves.length, 0);
  assert.equal(document.activeElement, collectionButton);
  content.children[0].click();
  assert.equal(h.popups.length, 1);
  assert.equal(h.requests.length, 0);
  assert.deepEqual(h.warnings, ["Product no longer available"]);
});

test("a successful locate supersedes a picker and publishes an ordinary popup once", async (t) => {
  const h = await setup(t);
  const picker = installOverlapPicker(t, h);
  const content = await picker.open();
  const item = h.collect("s101");
  const pending = h.navigation.locate(item.id);
  assert.equal(h.view.popup.visible, false);
  await h.complete(0);
  await pending;
  content.children[0].click();
  assert.equal(h.view.popup.visible, true);
  assert.equal(h.view.popup.selectedFeature, h.getGraphic("s101"));
  assert.equal(h.view.closing, 1);
  assert.equal(h.popups.length, 2);
});

test("retiring a choice leaves an independently established Product popup and its header intact", async (t) => {
  const h = await setup(t);
  const picker = installOverlapPicker(t, h);
  const old = await picker.open();
  const headerLookups = picker.headerLookups;
  const graphic = h.getGraphic("s102");
  h.view.openPopup({ features: [graphic], location: point() });
  // A widget can expose a newly selected feature before its content has updated.
  h.view.popup.content = old;
  h.flushFrames();
  assert.equal(picker.headerLookups, headerLookups);
  old.children[0].click();
  await h.navigation.locate("removed item");
  assert.equal(h.view.popup.selectedFeature, graphic);
  assert.equal(h.view.popup.visible, true);
  assert.equal(h.view.closing, 0);
  assert.equal(picker.headerLookups, headerLookups);
});

test("a valid overlap choice transitions to a Product popup without closing it", async (t) => {
  const h = await setup(t);
  const picker = installOverlapPicker(t, h);
  h.view.openPopup({ features: [h.getGraphic("s101")], location: point() });
  const content = await picker.open();
  content.children[0].click();
  h.navigation.cancelPending();
  assert.equal(h.view.popup.visible, true);
  assert.ok(h.view.popup.selectedFeature);
  assert.equal(h.view.closing, 0);
  assert.equal(h.popups.length, 3);
});

test("late picker settlement leaves newer popup content alone", async (t) => {
  for (const replacement of ["picker", "Product"]) {
    await t.test(replacement, async (t) => {
      const h = await setup(t);
      const picker = installOverlapPicker(t, h);
      const open = h.view.openPopup.bind(h.view);
      const firstOpen = Promise.withResolvers();
      h.view.openPopup = (options) => {
        open(options);
        if (h.popups.length === 1) return firstOpen.promise;
      };
      const old = await picker.open();
      if (replacement === "picker") {
        assert.notEqual(await picker.open(), old);
      } else {
        const pending = h.navigation.locate(h.collect("s101").id);
        await h.complete(0);
        await pending;
        assert.equal(h.view.popup.selectedFeature, h.getGraphic("s101"));
      }
      const { content, selectedFeature } = h.view.popup;
      assert.equal(h.view.closing, 1);
      firstOpen.resolve();
      await flush();
      old.children[0].click();
      assert.equal(h.view.popup.visible, true);
      assert.equal(h.view.popup.content, content);
      assert.equal(h.view.popup.selectedFeature, selectedFeature);
      assert.equal(h.view.closing, 1);
      assert.equal(h.popups.length, 2);
    });
  }
});

test("a picker that becomes visible after retirement is closed on open settlement", async (t) => {
  const h = await setup(t);
  installOverlapPicker(t, h);
  const open = h.view.openPopup.bind(h.view);
  const opening = Promise.withResolvers();
  let presentPicker;
  h.view.openPopup = (options) => {
    presentPicker = () => open(options);
    return opening.promise;
  };
  h.view.hitTest = async () => ({
    results: ["s101", "s102"].map((source) => ({ graphic: h.getGraphic(source) })),
  });
  await h.handlers.get("click")({ mapPoint: point() });
  await h.navigation.locate("removed item");
  assert.equal(h.view.popup.visible, false);
  presentPicker();
  opening.resolve();
  await flush();
  assert.equal(h.view.popup.visible, false);
  assert.equal(h.view.closing, 1);
});

test("filter, clear, and Escape retirement cannot stop an unrelated animation or open a stale popup", async (t) => {
  const h = await setup(t);
  const item = h.collect("s101");
  const pending = h.navigation.locate(item.id);
  let unrelatedStops = 0;
  h.view.animation = { state: "running", stop: () => unrelatedStops++ };
  assert.equal(h.navigation.cancel(), true);
  await h.complete(0);
  await pending;
  assert.equal(unrelatedStops, 0);

  const filtered = h.navigation.locate(item.id);
  h.filterService.setRangeFilter("s101", "displayScale", 20000, 30000, 1000, 100000);
  await h.complete(1);
  await filtered;
  assert.equal(h.moves[1].animation.stops, 1);
  h.filterService.clearFilter("s101", "displayScale");

  const cleared = h.navigation.locate(item.id);
  clearProductCollection();
  await h.complete(2);
  await cleared;
  assert.equal(h.popups.length, 0);
  assert.equal(h.requests.length, 0);
});

test("rapid source disable and re-enable cannot revive a previously collected selection", async (t) => {
  const h = await setup(t);
  const oldGraphic = h.getGraphic("s101");
  const oldItem = h.collect("s101");
  const pending = h.navigation.locate(oldItem.id);
  const disabled = h.controller.setSourceEnabled("s101", false);
  const enabled = h.controller.setSourceEnabled("s101", true);
  await Promise.all([disabled, enabled]);
  const newItem = h.collect("s101");
  assert.equal(newItem.id, oldItem.id);
  assert.notEqual(h.getGraphic("s101"), oldGraphic);
  await h.complete(0);
  await pending;
  assert.equal(h.popups.length, 0);
  assert.equal(h.requests.length, 0);
  assert.equal(h.moves[0].animation.stops, 1);
});
