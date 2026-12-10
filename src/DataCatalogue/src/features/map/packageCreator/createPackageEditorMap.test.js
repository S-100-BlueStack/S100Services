import assert from "node:assert/strict";
import { registerHooks } from "node:module";
import test from "node:test";

const mapUrl = new URL("./createPackageEditorMap.js", import.meta.url).href;
const fixtureKey = Symbol.for("data-catalogue.editor-map-fixture");
const fixtureAccess = 'globalThis[Symbol.for("data-catalogue.editor-map-fixture")]';
const modules = {
  "../core/createBaseMapView.js": `export const createBaseMapView = () => ${fixtureAccess}.base;`,
  "../packages/createPackageGraphics.js": `export const createPackageGraphics = () => ${fixtureAccess}.display;`,
  "./loadAoiGeometry.js": "export const linearizeCreatorGeometry = geometry => geometry;",
  "@arcgis/core/geometry/operators/projectOperator.js": "export const isLoaded = () => true;",
  "@arcgis/core/geometry/operators/simplifyOperator.js":
    "export const simplifyIsSimple = () => true;",
  "@arcgis/core/geometry/SpatialReference.js": "export default { WGS84: { wkid: 4326 } };",
  "@arcgis/core/geometry/support/webMercatorUtils.js":
    "export const geographicToWebMercator = geometry => geometry; export const webMercatorToGeographic = geographicToWebMercator;",
  "@arcgis/map-components/components/arcgis-sketch": "export {};",
};
for (const [file, type] of [
  ["Point", "point"],
  ["Multipoint", "multipoint"],
  ["Polyline", "polyline"],
  ["Polygon", "polygon"],
]) {
  modules[`@arcgis/core/geometry/${file}.js`] = `
    export default class {
      constructor(value) { this.json = structuredClone(value); this.type = "${type}";
        this.spatialReference = { ...value.spatialReference, equals(other) { return this.wkid === other.wkid; } };
      }
      static fromJSON(value) { return new this(value); }
      toJSON() { return this.json; }
      clone() { return new this.constructor(this.json); }
    }`;
}
modules["@arcgis/core/Graphic.js"] = `export default class {
  constructor(values) { Object.assign(this, values); }
  clone() { return new this.constructor({ ...this, geometry: this.geometry.clone() }); }
};`;
modules["@arcgis/core/layers/GraphicsLayer.js"] = `
  export default class {
    constructor() {
      const items = new Set();
      this.graphics = { toArray: () => [...items], includes: (g) => items.has(g) };
      this.add = (g) => items.add(g);
      this.addMany = (list) => list.forEach(this.add);
      this.remove = (g) => items.delete(g);
      this.removeAll = () => items.clear();
    }
  }`;
const hooks = registerHooks({
  resolve(specifier, context, next) {
    if (context.parentURL === mapUrl && Object.hasOwn(modules, specifier)) {
      return {
        shortCircuit: true,
        url: `data:text/javascript,${encodeURIComponent(modules[specifier])}`,
      };
    }
    return next(specifier, context);
  },
});
const { createPackageEditorMap } = await import(mapUrl);
test.after(() => hooks.deregister());

const flush = () => new Promise((resolve) => setImmediate(resolve));
const deferred = () => {
  let resolve;
  const promise = new Promise((done) => {
    resolve = done;
  });
  return { promise, resolve };
};
const sr = { spatialReference: { wkid: 4326 } };
const aoi = {
  rings: [
    [
      [0, 0],
      [0, 8],
      [8, 8],
      [8, 0],
      [0, 0],
    ],
  ],
  ...sr,
};
const point = { x: 2, y: 1, ...sr };
const curve = {
  paths: [
    [
      [1, 1],
      [2, 2],
    ],
    [
      [3, 3],
      [4, 4],
    ],
  ],
  ...sr,
};
const surface = {
  rings: [
    aoi.rings[0],
    [
      [1, 1],
      [2, 1],
      [2, 2],
      [1, 2],
      [1, 1],
    ],
  ],
  ...sr,
};
const points = "detailedGeometry.points";
const curves = "detailedGeometry.curves";

function fixture(enabled) {
  const viewReady = deferred();
  const componentReady = deferred();
  const previous = { document: globalThis.document, customElements: globalThis.customElements };
  const rendered = [];
  const fits = [];
  const edits = [];
  const layers = [];
  const errors = [];
  const handlers = new Map();
  const hitTests = [];
  const updates = [];
  const view = {
    when: () => viewReady.promise,
    ui: { move() {} },
    spatialReference: { wkid: 4326 },
    destroy() {},
    on(event, handler) {
      handlers.set(event, handler);
      return {
        remove() {
          handlers.delete(event);
        },
      };
    },
    hitTest(point, options) {
      const result = deferred();
      hitTests.push({ point, options, ...result });
      return result.promise;
    },
  };
  let component;
  let attached = false;
  globalThis[fixtureKey] = {
    base: {
      map: { addMany: (newLayers) => layers.push(...newLayers) },
      view,
      detachBasemap() {},
    },
    display: {
      async prepare(geometry) {
        const graphics = [];
        if (geometry.aoi)
          graphics.push({ attributes: { kind: "package-aoi" }, geometry: geometry.aoi });
        if (geometry.detailedGeometry?.surfaces)
          graphics.push({
            attributes: { kind: "package-surface" },
            geometry: geometry.detailedGeometry.surfaces,
          });
        if (geometry.detailedGeometry?.curves)
          graphics.push({
            attributes: { kind: "package-curve" },
            geometry: geometry.detailedGeometry.curves,
          });
        if (geometry.detailedGeometry?.points?.length)
          graphics.push({
            attributes: { kind: "package-point" },
            geometry: geometry.detailedGeometry.points,
          });
        return { graphics, aoiGeometry: geometry.aoi };
      },
      replace(frame) {
        rendered.push(frame.graphics.map((graphic) => graphic.attributes.kind));
      },
      async focus(prepared) {
        fits.push(prepared.aoiGeometry);
        return true;
      },
      stop() {},
      destroy() {},
    },
  };
  globalThis.customElements = { whenDefined: () => componentReady.promise };
  globalThis.document = {
    createElement() {
      component = Object.assign(new EventTarget(), {
        activeTool: null,
        state: "ready",
        componentOnReady: async () => {},
        async triggerUpdate(graphic) {
          updates.push(graphic);
        },
        remove() {},
        async destroy() {},
        emit(name, detail) {
          this.dispatchEvent(new CustomEvent(name, { detail }));
        },
        arm(tool) {
          this.activeTool = tool;
          this.state = tool ? "active" : "ready";
          this.emit("arcgisPropertyChange", { name: "activeTool" });
        },
      });
      return component;
    },
  };
  const initial = {
    base: {
      groups: [aoi, [point, point], curve, surface],
      context: {
        fields: [0, 1, 2, 3].map((index) => ({
          allowedModes: index === 3 ? ["clear"] : ["replace", ...(index ? ["clear"] : [])],
        })),
      },
    },
    operations: {},
    scope: "aoi",
    enabled,
    originalOpen: false,
    showInactive: true,
  };
  const editor = createPackageEditorMap({
    container: {},
    sketchHost: {
      append() {
        attached = true;
      },
    },
    onState() {},
    onDraft(changes) {
      edits.push(changes);
    },
    onError(message) {
      if (message) errors.push(message);
    },
  });
  return {
    editor,
    initial,
    viewReady,
    componentReady,
    rendered,
    fits,
    edits,
    layers,
    errors,
    handlers,
    hitTests,
    updates,
    click(x = 10) {
      handlers.get("pointer-down")?.();
      handlers.get("click")?.({ x, y: 20, button: 0 });
      return hitTests.at(-1);
    },
    get component() {
      return component;
    },
    get attached() {
      return attached;
    },
    close() {
      editor.destroy();
      globalThis.document = previous.document;
      globalThis.customElements = previous.customElements;
      delete globalThis[fixtureKey];
    },
  };
}

test("actual Editor map renders before Sketch and starts in AOI without a scope change", async () => {
  const f = fixture(true);
  try {
    f.editor.sync(f.initial);
    f.viewReady.resolve();
    await flush();
    assert.equal(f.attached, false);
    assert.deepEqual(f.rendered.at(-1), ["package-surface", "package-curve", "package-point"]);
    assert.deepEqual(f.fits, [aoi]);
    f.componentReady.resolve();
    await flush();
    assert.equal(f.attached, true);
    assert.equal(f.component.hidden, false);
    assert.deepEqual(f.component.availableCreateTools, ["rectangle", "polygon", "circle"]);
    assert.equal(f.layers[0].graphics.toArray().length, 1);
    assert.equal(f.layers[0].graphics.toArray()[0].symbol.outline.style, "dash");
    assert.deepEqual(f.fits, [aoi]);
    assert.deepEqual(f.errors, []);
  } finally {
    f.close();
  }
});

test("actual Editor map renders a context arriving after MapView, even when Sketch is unavailable", async () => {
  const f = fixture(false);
  try {
    f.viewReady.resolve();
    await flush();
    assert.deepEqual(f.rendered, []);
    f.editor.sync(f.initial);
    await flush();
    assert.equal(f.attached, false);
    assert.equal(f.layers[1].graphics.toArray().length, 1);
    assert.deepEqual(f.fits, [aoi]);
    assert.equal(f.rendered.at(-1).includes("package-surface"), true);
  } finally {
    f.close();
  }
});

test("the actual unified Editor adapter edits only the selected Point or Curve and leaves protected surfaces visible", async () => {
  const f = fixture(true);
  try {
    f.viewReady.resolve();
    f.componentReady.resolve();
    f.editor.sync({ ...f.initial, scope: "detailed" });
    await flush();
    const component = f.component;
    assert.deepEqual(component.availableCreateTools, ["point", "polyline"]);
    assert.equal(f.rendered.at(-1).includes("package-surface"), true);
    assert.equal(f.layers[1].graphics.toArray()[0].symbol.outline.style, "dash");
    assert.deepEqual(
      f.layers[0].graphics.toArray().map((graphic) => graphic.geometry.type),
      ["point", "point", "polyline"]
    );

    const graphic = f.layers[0].graphics
      .toArray()
      .find((item) => item.geometry.type === "polyline");
    component.emit("arcgisUpdate", { state: "start", graphics: [graphic] });
    const reshape = {
      ...curve,
      paths: [
        curve.paths[0],
        [
          [3, 3],
          [5, 4],
        ],
      ],
    };
    graphic.geometry = graphic.geometry.constructor.fromJSON(reshape);
    component.emit("arcgisUpdate", { state: "complete", graphics: [graphic] });
    assert.deepEqual(f.edits, [{ [curves]: { mode: "replace", geometry: reshape } }]);

    const owner = {};
    assert.equal(f.editor.beginCoordinateEntry(owner), true);
    const batch = { type: "point", rows: [{ line: 1, position: [2, 1] }], notes: [] };
    assert.deepEqual(f.editor.addCoordinates(owner, batch), { ok: true });
    f.editor.endCoordinateEntry(owner);
    assert.deepEqual(f.edits.at(-1), {
      [points]: { mode: "replace", geometries: [point, point, point] },
    });
    assert.equal(
      f.edits.some((change) => Object.hasOwn(change, "detailedGeometry.surfaces")),
      false
    );
  } finally {
    f.close();
  }
});

const graphicHits = (...graphics) => ({
  results: graphics.map((graphic) => ({ type: "graphic", graphic })),
});

test("coincident polygons are selected only from the active Editor scope without changing the purple outline", async () => {
  const f = fixture(true);
  try {
    f.initial.base.context.fields[3].allowedModes.push("replace");
    f.viewReady.resolve();
    f.componentReady.resolve();
    f.editor.sync({ ...f.initial, scope: "detailed" });
    await flush();
    const [active, outline] = f.layers;
    const detailed = active.graphics
      .toArray()
      .find((graphic) => graphic.geometry.type === "polygon");
    const inactiveAoi = outline.graphics.toArray()[0];
    assert.equal(inactiveAoi.symbol.outline.style, "dash");
    assert.equal(f.component.updateOnGraphicClickDisabled, true);
    const hit = f.click();
    assert.deepEqual(hit.options, { include: [active] });
    assert.deepEqual(hit.point, { x: 10, y: 20 });
    hit.resolve(graphicHits(inactiveAoi, detailed));
    await flush();
    assert.deepEqual(f.updates, [detailed]);
    assert.equal(outline.graphics.includes(inactiveAoi), true);

    f.editor.sync(f.initial);
    await flush();
    const activeAoi = active.graphics.toArray()[0];
    assert.equal(activeAoi.symbol.outline.style, "dash");
    f.click().resolve(graphicHits(detailed, activeAoi));
    await flush();
    assert.deepEqual(f.updates, [detailed, activeAoi]);
    assert.equal(f.rendered.at(-1).includes("package-surface"), true);
  } finally {
    f.close();
  }
});

test("protected, preview and Original graphics are excluded from Editor selection", async () => {
  const f = fixture(true);
  try {
    f.viewReady.resolve();
    f.componentReady.resolve();
    const state = { ...f.initial, scope: "detailed" };
    f.editor.sync(state);
    await flush();
    assert.equal(f.rendered.at(-1).includes("package-surface"), true);
    const protectedSurface = { attributes: { kind: "package-surface" }, geometry: surface };
    const inactiveAoi = f.layers[1].graphics.toArray()[0];
    f.click().resolve(graphicHits(protectedSurface, inactiveAoi));
    await flush();
    assert.deepEqual(f.updates, []);

    const owner = {};
    assert.equal(f.editor.beginCoordinateEntry(owner), true);
    f.editor.previewCoordinates(owner, {
      type: "point",
      rows: [{ line: 1, position: [2, 1] }],
      notes: [],
    });
    assert.ok(f.layers[2].graphics.toArray().length);
    f.click();
    assert.equal(f.hitTests.length, 1);
    f.editor.endCoordinateEntry(owner);
    f.editor.sync({ ...state, originalOpen: true, original: state.base.groups });
    await flush();
    f.click();
    assert.equal(f.hitTests.length, 1);
    assert.deepEqual(f.updates, []);
  } finally {
    f.close();
  }
});

test("superseded hits cannot select after a newer gesture, a scope change, starting a draw, Escape or disposal", async () => {
  const f = fixture(true);
  try {
    f.viewReady.resolve();
    f.componentReady.resolve();
    f.editor.sync(f.initial);
    await flush();
    const active = f.layers[0];
    const originalAoi = active.graphics.toArray()[0];
    const first = f.click();
    const second = f.click(11);
    first.resolve(graphicHits(originalAoi));
    await flush();
    assert.deepEqual(f.updates, []);
    second.resolve(graphicHits(originalAoi));
    await flush();
    assert.deepEqual(f.updates, [originalAoi]);

    const beforeScope = f.click();
    f.editor.sync({ ...f.initial, scope: "detailed" });
    beforeScope.resolve(graphicHits(originalAoi));
    const point = active.graphics.toArray()[0];
    const beforeDraw = f.click();
    f.component.arm("point");
    beforeDraw.resolve(graphicHits(point));
    f.click();
    assert.equal(f.hitTests.length, 4);
    await flush();
    assert.deepEqual(f.updates, [originalAoi]);

    f.component.arm(null);
    f.editor.sync(f.initial);
    await flush();
    const beforeEscape = f.click();
    f.editor.cancelActive();
    beforeEscape.resolve(graphicHits(active.graphics.toArray()[0]));
    await flush();
    assert.deepEqual(f.updates, [originalAoi]);

    const beforeDispose = f.click();
    f.editor.destroy();
    beforeDispose.resolve(graphicHits(active.graphics.toArray()[0]));
    await flush();
    assert.equal(f.handlers.size, 0);
    assert.deepEqual(f.updates, [originalAoi]);
  } finally {
    f.close();
  }
});
