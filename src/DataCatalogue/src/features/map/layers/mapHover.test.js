import assert from "node:assert/strict";
import test from "node:test";

import { AOI_FIELD } from "../../aoi/config/aoiFieldConfig.js";
import { workspaceSelectionKey } from "../workspaces/pipelineVisibility.js";
import { JOB_LAYER_FIELD } from "./jobLayerFeatureData.js";
import { createMapHoverController, WORKSPACE_HOVER_HIGHLIGHT } from "./mapHover.js";

const flush = () => new Promise(setImmediate);

async function withMap(run) {
  const layer = { id: "workspaces", visible: true };
  const handlers = new Map();
  const watchers = new Set();
  const frames = [];
  const requests = [];
  const highlighted = [];
  const graphics = new Map();
  const layerView = {
    visible: true,
    visibleAtCurrentScale: true,
    suspended: false,
    highlight(graphic, options) {
      const record = { graphic, options };
      highlighted.push(record);
      return {
        remove() {
          highlighted.splice(highlighted.indexOf(record), 1);
        },
      };
    },
  };
  const view = {
    container: new EventTarget(),
    stationary: true,
    popup: { visible: false, selectedFeature: null },
    whenLayerView: async () => layerView,
    on(type, handler) {
      assert.ok(!handlers.has(type));
      handlers.set(type, handler);
      return { remove: () => handlers.delete(type) };
    },
    hitTest(event, options) {
      // An unresolved request would be an overlapping hit test.
      assert.ok(requests.every(({ pending }) => !pending));
      const hit = Promise.withResolvers();
      const request = {
        event,
        options,
        pending: true,
        finish(results) {
          request.pending = false;
          hit.resolve({
            results: results.map((item) => (item.graphic ? item : { graphic: item })),
          });
        },
        fail() {
          request.pending = false;
          hit.reject(new Error("SDK hit failed"));
        },
      };
      requests.push(request);
      return hit.promise;
    },
  };
  const globals = {
    requestAnimationFrame: (frame) => frames.push(frame),
    window: new EventTarget(),
    document: new EventTarget(),
    fetch: () => assert.fail("Hover must not fetch"),
  };
  globals.document.visibilityState = "visible";
  const prior = Object.fromEntries(Object.keys(globals).map((key) => [key, globalThis[key]]));
  Object.assign(globalThis, globals);
  const controllers = [];
  try {
    await run({
      view,
      layer,
      layerView,
      frames,
      requests,
      highlighted,
      handlers,
      watchers,
      createGraphic(pipelineId, workspaceId) {
        const graphic = { layer, visible: true, attributes: { pipelineId, workspaceId } };
        graphics.set(workspaceSelectionKey(graphic.attributes), graphic);
        return graphic;
      },
      removeGraphic(graphic) {
        graphics.delete(workspaceSelectionKey(graphic.attributes));
      },
      start(options = { workspace: { layer, hasGraphic: (key, g) => graphics.get(key) === g } }) {
        const controller = createMapHoverController({
          view,
          watch(read, notify, { initial } = {}) {
            let previous = read();
            if (initial) notify(previous);
            const tick = () => {
              const next = read();
              if (next.some((value, i) => value !== previous[i])) notify(next);
              previous = next;
            };
            watchers.add(tick);
            return { remove: () => watchers.delete(tick) };
          },
          ...options,
        });
        controllers.push(controller);
        return controller;
      },
      sync() {
        for (const tick of watchers) tick();
      },
      emit(type, value) {
        handlers.get(type)?.(value);
      },
      async frame() {
        assert.ok(frames.length <= 1);
        frames.shift()?.();
        await flush();
      },
    });
  } finally {
    for (const controller of controllers) controller.destroy();
    for (const [key, value] of Object.entries(prior)) {
      if (value === undefined) delete globalThis[key];
      else globalThis[key] = value;
    }
  }
}

test("Workspace hover progresses when every completed hit has a newer queued sample", () =>
  withMap(async (map) => {
    const first = map.createGraphic("survey", "first");
    const second = map.createGraphic("survey", "second");
    const third = map.createGraphic("survey", "third");
    map.start();
    map.emit("pointer-move", { x: 0, y: 0 });
    await map.frame();
    map.requests[0].finish([first]);
    await flush();
    assert.equal(map.highlighted[0].graphic, first);

    map.emit("pointer-move", { x: 1, y: 0 });
    await map.frame();
    for (let sample = 1; sample <= 20; sample++) {
      const expected = sample % 2 ? second : third;
      const request = map.requests[sample];
      assert.deepEqual(request.event, { x: sample, y: 0 });
      assert.deepEqual(request.options, { include: [map.layer] });
      map.emit("pointer-move", { x: sample + 1, y: 1 });
      map.emit("pointer-move", { x: sample + 1, y: 0 });
      assert.equal(map.requests.length, sample + 1);
      request.finish([expected]);
      await flush();
      assert.deepEqual(map.highlighted, [
        { graphic: expected, options: { name: WORKSPACE_HOVER_HIGHLIGHT.name } },
      ]);
      await map.frame();
    }

    assert.deepEqual(map.requests[21].event, { x: 21, y: 0 });
    map.requests[21].finish([]);
    await flush();
    assert.deepEqual(map.highlighted, []);
  }));

test("pointer leave clears transient state and invalidates a pending hit test", () =>
  withMap(async (map) => {
    const graphic = map.createGraphic("survey", "late");
    map.start();
    map.emit("pointer-move", { x: 1, y: 1 });
    await map.frame();
    map.requests[0].finish([graphic]);
    await flush();
    map.emit("pointer-move", { x: 2, y: 2 });
    await map.frame();
    map.emit("pointer-leave");
    map.requests[1].finish([graphic]);
    await flush();
    assert.deepEqual(map.highlighted, []);
    assert.equal(map.frames.length, 0);
  }));

test("native selection suppresses the first hit and keeps compound Workspace identity", () =>
  withMap(async (map) => {
    const selected = map.createGraphic("survey", "shared");
    const other = map.createGraphic("charting", "shared");
    // Match the native selection by scope even when represented by a separate instance.
    const nativeSelection = { ...selected };
    map.view.popup = { visible: true, selectedFeature: nativeSelection };
    map.start();
    map.emit("pointer-move", { x: 1, y: 1 });
    await map.frame();
    map.requests[0].finish([selected, other]);
    await flush();
    assert.deepEqual(map.highlighted, []);
    map.emit("pointer-move", { x: 2, y: 2 });
    await map.frame();
    map.requests[1].finish([other, selected]);
    await flush();
    assert.equal(map.highlighted[0].graphic, other);
    const handle = map.highlighted[0];
    map.emit("pointer-move", { x: 3, y: 3 });
    await map.frame();
    map.requests[2].finish([other, selected]);
    await flush();
    assert.equal(map.highlighted[0], handle);
    assert.equal(map.view.popup.selectedFeature, nativeSelection);
  }));

test("popup selection transition clears only the transient handle and retires pending hover", () =>
  withMap(async (map) => {
    const first = map.createGraphic("survey", "first");
    const second = map.createGraphic("survey", "second");
    map.start();
    map.emit("pointer-move", { x: 1, y: 1 });
    await map.frame();
    map.requests[0].finish([first]);
    await flush();
    const native = map.layerView.highlight(second);
    map.emit("pointer-move", { x: 2, y: 2 });
    await map.frame();
    map.view.popup = { visible: true, selectedFeature: second };
    map.sync();
    map.requests[1].finish([first]);
    await flush();
    assert.deepEqual(map.highlighted, [{ graphic: second, options: undefined }]);
    assert.equal(map.view.popup.selectedFeature, second);
    native.remove();
  }));

test("only visible current instances are eligible, including after same-key replacement", () =>
  withMap(async (map) => {
    const old = map.createGraphic("survey", "first");
    const hidden = map.createGraphic("survey", "hidden");
    hidden.visible = false;
    const invalid = map.createGraphic("", "invalid");
    const wrongLayer = { ...map.layer };
    const hover = map.start();
    map.emit("pointer-move", { x: 1, y: 1 });
    await map.frame();
    // Geometry replacement and Work Scope use the same invalidation boundary.
    hover.clearHover();
    const replacement = map.createGraphic("survey", "first");
    map.requests[0].finish([old]);
    await flush();
    assert.deepEqual(map.highlighted, []);
    map.emit("pointer-move", { x: 1, y: 1 });
    await map.frame();
    map.requests[1].finish([
      old,
      hidden,
      invalid,
      { graphic: replacement, layer: wrongLayer },
      replacement,
    ]);
    await flush();
    assert.equal(map.highlighted[0].graphic, replacement);
    map.layerView.visibleAtCurrentScale = false;
    map.sync();
    assert.deepEqual(map.highlighted, []);
    map.emit("pointer-move", { x: 2, y: 2 });
    await map.frame();
    assert.equal(map.requests.length, 2);
    map.layerView.visibleAtCurrentScale = true;
    map.sync();
    map.layer.visible = false;
    map.sync();
    map.emit("pointer-move", { x: 3, y: 3 });
    await map.frame();
    assert.equal(map.requests.length, 2);
    map.layer.visible = true;
    map.sync();
    map.removeGraphic(replacement);
    map.emit("pointer-move", { x: 4, y: 4 });
    await map.frame();
    map.requests[2].finish([replacement]);
    await flush();
    assert.deepEqual(map.highlighted, []);
  }));

test("layer readiness takes the latest sample and subsequent frames keep processing moves", () =>
  withMap(async (map) => {
    const ready = Promise.withResolvers();
    let readinessCalls = 0;
    map.view.whenLayerView = () => {
      readinessCalls++;
      return ready.promise;
    };
    const one = map.createGraphic("survey", "first");
    const two = map.createGraphic("survey", "second");
    map.start();
    map.emit("pointer-move", { x: 1, y: 1 });
    await map.frame();
    map.emit("pointer-move", { x: 2, y: 2 });
    assert.equal(map.requests.length, 0);
    ready.resolve(map.layerView);
    await flush();
    assert.equal(readinessCalls, 1);
    assert.equal(map.requests[0].event.x, 2);
    map.requests[0].finish([one]);
    await flush();
    for (let x = 3; x < 11; x++) {
      const expected = x % 2 ? one : two;
      map.emit("pointer-move", { x, y: 1 });
      map.emit("pointer-move", { x, y: 2 });
      await map.frame();
      assert.deepEqual(map.requests.at(-1).event, { x, y: 2 });
      map.requests.at(-1).finish([expected]);
      await flush();
      assert.equal(map.highlighted[0].graphic, expected);
    }
    assert.equal(map.requests.length, 9);
  }));

test("navigation, overlays, blur, visibility and Main Map leave invalidate hover", () =>
  withMap(async (map) => {
    const graphic = map.createGraphic("survey", "first");
    const hover = map.start();
    const overlayEntry = new Event("pointerover");
    overlayEntry.composedPath = () => [{ matches: (selector) => selector.includes(".esri-popup") }];
    const invalidate = [
      () => {
        map.view.stationary = false;
        map.sync();
        map.view.stationary = true;
        map.sync();
      },
      () => {
        map.view.extent = { xmin: 1 };
        map.sync();
      },
      () => map.emit("drag"),
      () => map.emit("mouse-wheel"),
      () => map.view.container.dispatchEvent(overlayEntry),
      () => window.dispatchEvent(new Event("blur")),
      () => {
        document.visibilityState = "hidden";
        document.dispatchEvent(new Event("visibilitychange"));
        document.visibilityState = "visible";
      },
      () => hover.clearHover(),
      () => {
        hover.setWorkspaceActive(false);
        map.emit("pointer-move", { x: 2, y: 2 });
        hover.setWorkspaceActive(true);
      },
    ];
    for (const invalidateHover of invalidate) {
      const total = map.requests.length;
      map.emit("pointer-move", { x: 1, y: 1 });
      await map.frame();
      assert.equal(map.requests.length, total + 1);
      invalidateHover();
      map.emit("pointer-move", { x: 3, y: 3 });
      assert.equal(map.requests.length, total + 1);
      map.requests.at(-1).finish([graphic]);
      await flush();
      await map.frame();
      assert.deepEqual(map.highlighted, []);
      assert.equal(map.requests.length, total + 2);
      assert.deepEqual(map.requests.at(-1).event, { x: 3, y: 3 });
      map.requests.at(-1).finish([]);
      await flush();
    }
  }));

test("teardown retires readiness and queued work; restart recovers from SDK failures", () =>
  withMap(async (map) => {
    const pending = Promise.withResolvers();
    map.view.whenLayerView = () => pending.promise;
    const graphic = map.createGraphic("survey", "first");
    const old = map.start();
    map.emit("pointer-move", { x: 1, y: 1 });
    old.clearHover();
    map.emit("pointer-move", { x: 2, y: 2 });
    await map.frame();
    old.destroy();
    pending.resolve(map.layerView);
    await flush();
    assert.equal(map.handlers.size, 0);
    assert.equal(map.watchers.size, 0);
    assert.equal(map.requests.length, 0);
    map.view.whenLayerView = () => Promise.reject(new Error("Layer View failed"));
    map.start();
    map.emit("pointer-move", { x: 1, y: 1 });
    await map.frame();
    assert.equal(map.requests.length, 0);
    map.view.whenLayerView = () => Promise.resolve(map.layerView);
    map.emit("pointer-move", { x: 2, y: 2 });
    await map.frame();
    map.requests[0].fail();
    await flush();
    map.emit("pointer-move", { x: 3, y: 3 });
    await map.frame();
    map.requests[1].finish([graphic]);
    await flush();
    assert.equal(map.highlighted[0].graphic, graphic);
    map.emit("pointer-move", { x: 4, y: 4 });
    await map.frame();
    map.requests[2].finish([]);
    await flush();
    assert.deepEqual(map.highlighted, []);
  }));

test("legacy Job priority, queued samples and immediate-click transition are preserved", () =>
  withMap(async (map) => {
    const aoiLayer = { id: "aoi" };
    const jobLayer = { id: "job" };
    const aoi = { layer: aoiLayer, attributes: { [AOI_FIELD.OBJECT_ID]: 1 } };
    const job = { layer: jobLayer, attributes: { [JOB_LAYER_FIELD.JOB_ID]: 1 } };
    const hover = map.start({ aoiLayer, jobLayers: { polygonLayer: jobLayer } });
    await flush();
    map.emit("pointer-move", { x: 1, y: 1 });
    await map.frame();
    map.emit("pointer-move", { x: 2, y: 2 });
    map.requests[0].finish([aoi, job]);
    await flush();
    assert.deepEqual(map.highlighted, [{ graphic: job, options: undefined }]);
    map.emit("immediate-click");
    await map.frame();
    assert.equal(map.requests.length, 1);
    assert.equal(map.highlighted[0].graphic, job);
    hover.clearHover();
    assert.deepEqual(map.highlighted, []);
  }));

test("Workspace hover uses the accepted ProductCatalogue highlight appearance", () => {
  assert.deepEqual(WORKSPACE_HOVER_HIGHLIGHT, {
    name: "hover-highlight",
    color: "yellow",
    haloOpacity: 0.9,
    fillOpacity: 0.1,
    shadowColor: "black",
    shadowOpacity: 0.4,
    shadowDifference: 0.2,
  });
});
