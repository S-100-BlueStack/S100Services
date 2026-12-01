import assert from "node:assert/strict";
import { setImmediate } from "node:timers/promises";
import test from "node:test";
import { createAoiSketch } from "./createAoiSketch.js";

class SketchComponent extends EventTarget {
  activeTool = null;
  state = "ready";
  cancelCount = 0;
  destroyed = false;

  emit(event, detail) {
    this.dispatchEvent(new CustomEvent(event, { detail }));
  }

  arm(tool) {
    this.activeTool = tool;
    this.state = tool ? "active" : "ready";
    this.emit("arcgisPropertyChange", { name: "activeTool" });
  }

  async cancel() {
    this.cancelCount++;
    this.activeTool = null;
    this.emit("arcgisUpdate", { state: "complete", aborted: true, graphics: [] });
  }

  componentOnReady() {
    return Promise.resolve(this);
  }

  remove() {}

  async destroy() {
    this.destroyed = true;
  }
}

function area(name, type = "polygon") {
  return { name, type, clone: () => area(name, type) };
}

function fixture() {
  const component = new SketchComponent();
  const graphics = new Set();
  const states = [];
  const layer = {
    graphics: { toArray: () => [...graphics], includes: (item) => graphics.has(item) },
    add: (item) => graphics.add(item),
    remove: (item) => graphics.delete(item),
    removeAll: () => graphics.clear(),
  };
  const view = {};
  const sketch = createAoiSketch({
    component,
    host: { append: (node) => assert.equal(node, component) },
    view,
    layer,
    geometry: {
      prepare(item) {
        if (item.name === "invalid") throw new Error("Invalid AOI area.");
        return item.name;
      },
      combine(areas) {
        if (areas.includes("invalid union")) throw new Error("Cannot combine AOI areas.");
        return areas.length ? { areas } : null;
      },
    },
    detailedGeometry: {
      prepare: ({ name, type }) => ({ type, name }),
      combine(items) {
        if (!items.length) return null;
        return {
          aoi: { fallback: true },
          points: items.filter(({ type }) => type === "point").map(({ name }) => name),
        };
      },
    },
    onState: (state) => states.push(state),
  });
  function draw(tool, name, state = "complete") {
    component.arm(tool);
    const type = tool === "point" || tool === "polyline" ? tool : "polygon";
    const graphic = { geometry: area(name, type) };
    if (tool !== "point") component.emit("arcgisCreate", { state: "start", tool, graphic });
    layer.add(graphic);
    component.arm(null);
    component.emit("arcgisCreate", { state, tool, graphic });
    return graphic;
  }
  const current = () => states.at(-1);
  const fitted = () => sketch.getAreas().map(({ name }) => name);
  return { component, draw, graphics, sketch, current, fitted, view, layer, states };
}

test("Detailed geometry starts and resets with five native tools", async () => {
  const { sketch, component, current } = fixture();
  const detailedTools = ["point", "polyline", "polygon", "rectangle", "circle"];
  assert.deepEqual(component.availableCreateTools, detailedTools);
  sketch.setEditing(true);
  component.arm("rectangle");
  assert.equal(current().mode, "detailed");
  component.arm(null);
  assert.equal(sketch.setMode("aoi"), true);
  sketch.clear({ all: true });
  assert.equal(current().mode, "detailed");
  assert.deepEqual(component.availableCreateTools, detailedTools);
  assert.equal(current().inactiveCount, 0);
  await sketch.destroy();
});

test("native rectangle, polygon and circle draw independently and Fit reads all accepted areas", async () => {
  const { sketch, component, draw, fitted, current, layer, view } = fixture();
  assert.equal(await sketch.ready, component);
  assert.equal(component.view, view);
  assert.equal(component.layer, layer);
  assert.equal(component.defaultUpdateOptions.tool, "reshape");
  assert.equal(component.hidden, true);
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  assert.equal(component.updateOnGraphicClickDisabled, false);
  assert.deepEqual(component.availableCreateTools, ["rectangle", "polygon", "circle"]);
  component.arm("polygon");
  assert.equal(current().drawing, true);
  for (const tool of component.availableCreateTools) draw(tool, tool);
  assert.deepEqual(fitted(), component.availableCreateTools);
  assert.deepEqual(current().aoi.areas, fitted());
  assert.equal(current().count, 3);
  assert.equal(current().drawing, false);
  await sketch.destroy();
});

test("selection/update commits one area, cancellation and invalid operations restore snapshots", async () => {
  const { sketch, component, draw, graphics, fitted, current } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  const first = draw("rectangle", "first");
  const second = draw("polygon", "second");

  component.emit("arcgisUpdate", { state: "start", graphics: [first] });
  first.geometry = area("moved");
  assert.equal(current().drawing, true);
  assert.deepEqual(current().aoi.areas, ["first", "second"]);
  first.geometry = area("first");
  component.emit("arcgisUndo", { graphics: [first] });
  first.geometry = area("moved");
  component.emit("arcgisRedo", { graphics: [first] });
  assert.equal(current().drawing, true);
  assert.deepEqual(fitted(), ["first", "second"]);
  component.emit("arcgisUpdate", { state: "complete", graphics: [first], aborted: false });
  assert.deepEqual(fitted(), ["moved", "second"]);

  second.geometry = area("tentative");
  component.emit("arcgisUpdate", { state: "complete", graphics: [second], aborted: true });
  assert.equal(second.geometry.name, "second");
  component.emit("arcgisUpdate", { state: "start", graphics: [second] });
  second.geometry = area("invalid");
  component.emit("arcgisUpdate", { state: "complete", graphics: [second], aborted: false });
  assert.equal(second.geometry.name, "second");
  assert.match(current().message, /previous AOI was kept/);

  assert.equal(graphics.has(draw("circle", "invalid union")), false);
  assert.equal(graphics.has(draw("circle", "cancelled", "cancel")), false);
  assert.deepEqual(fitted(), ["moved", "second"]);
  assert.deepEqual([...graphics], [first, second]);
  await sketch.destroy();
});

test("native deletion and Clear do not turn a late update into a new area", async () => {
  const { sketch, component, draw, graphics, current, fitted } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  const first = draw("rectangle", "first");
  const second = draw("polygon", "second");
  graphics.delete(first);
  component.emit("arcgisDelete", { graphics: [first] });
  component.emit("arcgisUpdate", { state: "complete", graphics: [first], aborted: true });
  assert.deepEqual(fitted(), ["second"]);
  assert.deepEqual([...graphics], [second]);
  sketch.clear();
  assert.equal(current().aoi, null);
  assert.equal(current().count, 0);
  assert.equal(graphics.size, 0);
  await sketch.destroy();
});

test("lock cancels a selected edit, ignores late create/delete, and teardown stops publication", async () => {
  const { sketch, component, draw, graphics, current, states } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  const accepted = draw("rectangle", "accepted");
  component.emit("arcgisUpdate", { state: "start", graphics: [accepted] });
  accepted.geometry = area("during edit");
  sketch.setEditing(false);
  assert.equal(component.inert, true);
  assert.equal(component.updateOnGraphicClickDisabled, true);
  assert.equal(graphics.has(draw("circle", "late draw")), false);
  graphics.delete(accepted);
  component.emit("arcgisDelete", { graphics: [accepted] });
  await setImmediate();
  assert.equal(component.cancelCount, 1);
  assert.equal(graphics.has(accepted), true);
  assert.equal(accepted.geometry.name, "accepted");
  assert.deepEqual(current().aoi.areas, ["accepted"]);
  await sketch.destroy();
  const length = states.length;
  component.emit("arcgisDelete", { graphics: [accepted] });
  assert.equal(states.length, length);
  assert.equal(component.destroyed, true);
});

test("mode switching isolates drafts, rejects stale completions and preserves point insertion order", async () => {
  const { sketch, component, draw, current, graphics, layer } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  const aoi = draw("rectangle", "manual");
  assert.equal(sketch.setMode("detailed"), true);
  assert.deepEqual(component.availableCreateTools, [
    "point",
    "polyline",
    "polygon",
    "rectangle",
    "circle",
  ]);
  assert.equal(current().hasDraft, true);
  assert.equal(graphics.size, 0);

  component.arm("polyline");
  assert.equal(sketch.setMode("aoi"), false);
  component.arm(null);
  assert.equal(current().drawing, false);
  assert.equal(sketch.setMode("aoi"), true);
  assert.equal(sketch.setMode("detailed"), true);

  const first = draw("point", "B");
  const second = draw("point", "A");
  draw("point", "B");
  draw("polyline", "line");
  draw("polygon", "surface");
  draw("rectangle", "rectangle surface");
  draw("circle", "circle surface");
  component.emit("arcgisUpdate", { state: "start", graphics: [first] });
  assert.equal(sketch.setMode("aoi"), false);
  first.geometry = area("C", "point");
  component.emit("arcgisUpdate", { state: "complete", graphics: [first] });
  assert.deepEqual(current().detailedGeometry.points, ["C", "A", "B"]);
  component.emit("arcgisDelete", { graphics: [second] });
  assert.equal(graphics.has(second), false);
  draw("point", "A");
  assert.deepEqual(current().detailedGeometry.points, ["C", "B", "A"]);
  assert.deepEqual(current().counts, { point: 3, polyline: 1, polygon: 3 });
  assert.equal(current().inactiveCount, 1);
  assert.equal(current().count, 7);

  assert.equal(sketch.setMode("aoi"), true);
  layer.add(first);
  component.emit("arcgisCreate", { state: "complete", tool: "polygon", graphic: first });
  component.emit("arcgisUpdate", { state: "complete", graphics: [first] });
  assert.deepEqual([...graphics], [aoi]);
  assert.deepEqual(current().aoi.areas, ["manual"]);
  assert.equal(sketch.setMode("detailed"), true);
  assert.deepEqual(current().detailedGeometry.points, ["C", "B", "A"]);
  sketch.clear();
  assert.equal(current().detailedGeometry, null);
  assert.equal(current().hasDraft, true);
  assert.equal(sketch.setMode("aoi"), true);
  assert.deepEqual([...graphics], [aoi]);
  await sketch.destroy();
});

test("reset cancels the active operation, clears both drafts and blocks stale events", async () => {
  const { sketch, component, draw, current, graphics, layer, states } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  draw("polygon", "manual");
  sketch.setMode("detailed");
  draw("point", "detail");
  component.arm("polyline");
  sketch.clear({ all: true });
  assert.equal(current().mode, "detailed");
  assert.equal(current().hasDraft, false);
  assert.equal(current().drawing, true);
  assert.equal(sketch.setMode("aoi"), false);
  await setImmediate();
  assert.equal(component.cancelCount, 1);
  const lateGraphic = { geometry: area("late") };
  layer.add(lateGraphic);
  component.emit("arcgisCreate", { state: "complete", tool: "polygon", graphic: lateGraphic });
  assert.equal(graphics.size, 0);
  assert.equal(current().drawing, false);
  assert.equal(sketch.setMode("aoi"), true);
  assert.equal(current().hasDraft, false);
  component.arm("point");
  sketch.setEditing(false);
  await sketch.destroy();
  const count = states.length;
  await setImmediate();
  assert.equal(states.length, count);
});

test("a pre-reset polygon cannot complete a newly armed Polygon in the other draft", async () => {
  const { sketch, component, current, graphics, layer, fitted } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  component.arm("polygon");
  const obsolete = { geometry: area("old AOI") };
  component.emit("arcgisCreate", { state: "start", tool: "polygon", graphic: obsolete });

  sketch.clear({ all: true });
  assert.equal(sketch.setMode("aoi"), false);
  await setImmediate();
  assert.equal(current().mode, "detailed");
  component.arm("polygon");

  // Sketch normally inserts a completed graphic into the editable layer.
  layer.add(obsolete);
  component.emit("arcgisCreate", { state: "complete", tool: "polygon", graphic: obsolete });
  assert.equal(current().detailedGeometry, null);
  assert.equal(graphics.has(obsolete), false);
  assert.equal(current().drawing, true);
  assert.equal(sketch.setMode("aoi"), false);

  const surface = { geometry: area("new surface") };
  component.emit("arcgisCreate", { state: "start", tool: "polygon", graphic: surface });
  component.arm(null);
  assert.equal(current().drawing, true);
  assert.equal(sketch.setMode("aoi"), false);
  component.emit("arcgisCreate", { state: "complete", tool: "polygon", graphic: surface });
  assert.equal(current().drawing, false);
  assert.equal(current().counts.polygon, 1);
  assert.deepEqual(fitted(), ["new surface"]);
  assert.equal(sketch.setMode("aoi"), true);
  assert.deepEqual(fitted(), []);
  await sketch.destroy();
});

test("replayed start, active, cancel and complete events leave a newer Polygon intact", async () => {
  const { sketch, component, current, graphics, layer, fitted } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  const obsolete = { geometry: area("cancelled area") };
  const create = (state, graphic) =>
    component.emit("arcgisCreate", { state, tool: "polygon", graphic });

  component.arm("polygon");
  create("start", obsolete);
  component.arm(null);
  create("cancel", obsolete);
  assert.equal(current().drawing, false);

  component.arm("polygon");
  create("start", obsolete);
  create("active", obsolete);
  const replacement = { geometry: area("replacement") };
  create("start", replacement);
  create("cancel", null);
  create("cancel", obsolete);
  layer.add(obsolete);
  create("complete", obsolete);
  assert.equal(graphics.has(obsolete), false);
  assert.equal(current().count, 0);

  component.arm(null);
  assert.equal(current().drawing, true);
  assert.equal(sketch.setMode("detailed"), false);
  create("complete", replacement);
  assert.equal(current().drawing, false);
  assert.deepEqual(fitted(), ["replacement"]);

  component.arm("polygon");
  create("start", { geometry: area("new cancellation") });
  component.arm(null);
  create("cancel", null);
  assert.equal(current().drawing, false);
  assert.deepEqual(fitted(), ["replacement"]);
  assert.equal(sketch.setMode("detailed"), true);
  await sketch.destroy();
});

test("one-click Point retains ownership through dearming and ignores known graphic replays", async () => {
  const { sketch, component, current, fitted, layer } = fixture();
  sketch.setEditing(true);
  const point = (name) => ({ geometry: area(name, "point") });
  const complete = (graphic) =>
    component.emit("arcgisCreate", { state: "complete", tool: "point", graphic });

  component.arm("point");
  component.arm(null);
  assert.equal(current().drawing, true);
  assert.equal(sketch.setMode("aoi"), false);
  const first = point("first");
  complete(first);
  assert.equal(current().drawing, false);
  assert.deepEqual(current().detailedGeometry.points, ["first"]);

  sketch.clear();
  component.arm("point");
  layer.add(first);
  complete(first);
  assert.deepEqual(fitted(), []);
  assert.equal(current().drawing, true);
  component.arm(null);
  complete(point("second"));
  assert.deepEqual(current().detailedGeometry.points, ["second"]);
  assert.equal(current().drawing, false);

  component.arm("point");
  component.arm(null);
  component.emit("arcgisCreate", { state: "cancel", tool: "point", graphic: null });
  assert.equal(current().drawing, false);
  assert.equal(sketch.setMode("aoi"), true);
  await sketch.destroy();
});

test("events for a different graphic cannot end the current update", async () => {
  const { sketch, component, draw, current, fitted, layer } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.setMode("aoi"), true);
  const older = draw("rectangle", "older");
  const currentGraphic = draw("rectangle", "current");
  const update = (state, graphic, aborted = false) =>
    component.emit("arcgisUpdate", { state, graphics: [graphic], aborted });
  update("start", older);
  update("complete", older, true);
  update("start", currentGraphic);
  currentGraphic.geometry = area("edited");
  update("active", older);
  update("complete", older);
  layer.remove(older);
  component.emit("arcgisDelete", { graphics: [older] });
  assert.equal(current().drawing, true);
  assert.deepEqual(fitted(), ["older", "current"]);
  update("complete", currentGraphic);
  assert.equal(current().drawing, false);
  assert.deepEqual(fitted(), ["older", "edited"]);
  await sketch.destroy();
});
