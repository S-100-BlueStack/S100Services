import assert from "node:assert/strict";
import test from "node:test";
import { createEditorGeometryDisplay } from "./createEditorGeometryDisplay.js";

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((ok, fail) => {
    resolve = ok;
    reject = fail;
  });
  return { promise, resolve, reject };
}
const flush = () => new Promise((resolve) => setImmediate(resolve));
const aoi = {
  rings: [
    [
      [0, 0],
      [0, 2],
      [2, 2],
      [2, 0],
      [0, 0],
    ],
  ],
};
const frame = (options = {}) => ({
  geometry: { aoi, detailedGeometry: null },
  initialAoi: aoi,
  activeKinds: [],
  original: false,
  ...options,
});

function fixture({ focus, prepare } = {}) {
  const view = deferred();
  const fitted = [];
  const rendered = [];
  const errors = [];
  const controller = createEditorGeometryDisplay({
    ready: view.promise,
    renderer: {
      stop() {},
      async prepare(geometry, request) {
        return prepare?.(geometry, request) ?? geometry;
      },
      async focus(geometry, request) {
        fitted.push(geometry);
        return focus?.(geometry, request) ?? true;
      },
      async focusCoordinates() {},
    },
    publish(prepared, current) {
      rendered.push({ prepared, current });
    },
    onError: (error) => {
      if (error) errors.push(error);
    },
  });
  return { view, controller, fitted, rendered, errors };
}

for (const readiness of ["context first", "MapView first"]) {
  test(`Editor displays and fits a read-only AOI when ${readiness}, without Sketch`, async () => {
    const { view, controller, fitted, rendered } = fixture();
    const snapshot = frame();
    if (readiness === "context first") {
      controller.show(snapshot);
      assert.equal(rendered.length, 0);
      view.resolve();
    } else {
      view.resolve();
      await flush();
      assert.equal(rendered.length, 0);
      controller.show(snapshot);
    }
    await flush();
    assert.deepEqual(rendered, [{ prepared: snapshot.geometry, current: snapshot }]);
    assert.deepEqual(fitted, [snapshot.geometry]);
    const change = frame({ activeKinds: ["package-aoi"] });
    controller.show(change);
    controller.show(change);
    await flush();
    assert.equal(rendered.length, 2);
    assert.equal(fitted.length, 1);
    controller.destroy();
  });
}

test("a superseded first fit cannot consume a later frame's opportunity", async () => {
  const first = deferred();
  let requests = 0;
  const { view, controller, fitted } = fixture({
    focus: () => (++requests === 1 ? first.promise : true),
  });
  view.resolve();
  controller.show(frame());
  await flush();
  const second = frame({ geometry: { aoi: null, detailedGeometry: { points: [{ x: 1, y: 1 }] } } });
  controller.show(second);
  await flush();
  assert.equal(fitted.length, 2);
  assert.deepEqual(
    fitted[1],
    { aoi, detailedGeometry: null },
    "Fit uses stored AOI even when hidden"
  );
  first.resolve(false);
  await flush();
  controller.show(frame({ original: true }));
  await flush();
  assert.equal(fitted.length, 2);
  controller.destroy();
});

test("unsuccessful initial fit can retry the same frame and disposal retires late preparation", async () => {
  let attempts = 0;
  const slow = deferred();
  const { view, controller, fitted, rendered } = fixture({
    focus: () => ++attempts > 1,
    prepare: (geometry) => (geometry.aoi === null ? slow.promise : geometry),
  });
  view.resolve();
  const initial = frame();
  controller.show(initial);
  await flush();
  controller.show(initial);
  await flush();
  assert.equal(fitted.length, 2);
  controller.show(frame({ geometry: { aoi: null, detailedGeometry: null } }));
  controller.destroy();
  slow.resolve({ aoi: null });
  await flush();
  assert.equal(rendered.length, 2);
  assert.equal(fitted.length, 2);
});

test("explicit Fit does not cancel initial geometry publication", async () => {
  const slow = deferred();
  let prepares = 0;
  const { view, controller, fitted, rendered } = fixture({
    prepare: (geometry) => (++prepares === 1 ? slow.promise : geometry),
  });
  const initial = frame();
  view.resolve();
  controller.show(initial);
  await flush();
  await controller.fit(initial.geometry, []);
  slow.resolve(initial.geometry);
  await flush();
  assert.equal(rendered.length, 1);
  assert.equal(fitted.length, 1);
  controller.destroy();
});
