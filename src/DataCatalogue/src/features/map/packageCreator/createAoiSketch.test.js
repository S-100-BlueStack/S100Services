import assert from "node:assert/strict";
import { setImmediate, setTimeout } from "node:timers/promises";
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
    this.state = "ready";
    this.emit("arcgisUpdate", { state: "complete", aborted: true, graphics: [] });
  }

  async canUndo() {
    return false;
  }
  async canRedo() {
    return false;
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
  return { name, type, clone: () => area(name, type), toJSON: () => ({ name, type }) };
}

function fixture(groupPolicy) {
  const component = new SketchComponent();
  const graphics = new Set();
  const states = [];
  let inactive = [];
  const layer = {
    graphics: { toArray: () => [...graphics], includes: (item) => graphics.has(item) },
    add: (item) => graphics.add(item),
    remove: (item) => graphics.delete(item),
    removeAll: () => graphics.clear(),
  };
  const view = {};
  const sketch = createAoiSketch({
    component,
    groupPolicy,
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
      prepare({ name, type }) {
        if (name === "invalid") throw new Error("Invalid detail shape.");
        return { type, name };
      },
      validateDisplay(result) {
        if (result.points.includes("invalid display")) throw new Error("Display budget exceeded.");
      },
      combine(items) {
        if (items.some(({ name }) => name === "invalid union"))
          throw new Error("Cannot combine detailed areas.");
        if (!items.length) return null;
        return {
          points: items.filter(({ type }) => type === "point").map(({ name }) => name),
        };
      },
    },
    onState: (state) => states.push(state),
    onInactiveGeometry: (areas) => {
      inactive = areas;
    },
  });
  function draw(tool, name, state = "complete") {
    component.arm(tool);
    const type = tool === "point" || tool === "polyline" ? tool : "polygon";
    const graphic = {
      geometry: area(name, type),
      clone() {
        return { ...this, geometry: this.geometry.clone() };
      },
    };
    if (tool !== "point") component.emit("arcgisCreate", { state: "start", tool, graphic });
    layer.add(graphic);
    component.arm(null);
    component.emit("arcgisCreate", { state, tool, graphic });
    return graphic;
  }
  const current = () => states.at(-1);
  const fitted = () => sketch.getAreas().map(({ name }) => name);
  const displayed = () => inactive.map(({ name }) => name);
  return { component, draw, graphics, sketch, current, fitted, displayed, view, layer, states };
}

test("Simplified AOI starts and resets with three tools and inactive visibility enabled", async () => {
  const { sketch, component, current } = fixture();
  assert.equal(component.label, "Edit AOI (Simple)");
  const aoiTools = ["rectangle", "polygon", "circle"];
  assert.deepEqual(component.availableCreateTools, aoiTools);
  sketch.setEditing(true);
  component.arm("rectangle");
  assert.equal(current().mode, "aoi");
  component.arm(null);
  await setTimeout(0);
  assert.equal(sketch.setMode("detailed"), true);
  assert.equal(component.label, "Edit AOI (Detailed)");
  assert.deepEqual(component.availableCreateTools, [
    "point",
    "polyline",
    "polygon",
    "rectangle",
    "circle",
  ]);
  sketch.setInactiveVisible(false);
  assert.equal(current().showInactive, false);
  sketch.clear({ all: true });
  assert.equal(current().mode, "aoi");
  assert.deepEqual(component.availableCreateTools, aoiTools);
  assert.equal(current().showInactive, true);
  assert.equal(current().visibleCount, 0);
  await sketch.destroy();
});

test("native rectangle, polygon and circle draw independently and Fit reads all accepted areas", async () => {
  const { sketch, component, draw, fitted, current, layer, view } = fixture();
  assert.equal(await sketch.ready, component);
  assert.equal(component.view, view);
  assert.equal(component.layer, layer);
  assert.equal(component.toolbarKind, "docked");
  assert.equal(component.layout, "horizontal");
  assert.equal(component.visualScale, "l");
  assert.equal(component.defaultUpdateOptions.tool, "reshape");
  assert.equal(component.hidden, true);
  sketch.setEditing(true);
  assert.equal(component.updateOnGraphicClickDisabled, false);
  assert.deepEqual(component.availableCreateTools, ["rectangle", "polygon", "circle"]);
  component.arm("polygon");
  assert.equal(current().drawing, true);
  for (const tool of component.availableCreateTools) draw(tool, tool);
  assert.deepEqual(fitted(), component.availableCreateTools);
  assert.deepEqual(current().aoi.areas, fitted());
  assert.equal(current().activeCount, 3);
  assert.equal(current().drawing, false);
  await sketch.destroy();
});

test("selection/update commits one area, cancellation and invalid operations restore snapshots", async () => {
  const { sketch, component, draw, graphics, fitted, current } = fixture();
  sketch.setEditing(true);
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
  assert.match(current().message, /previous geometry was kept/);

  assert.equal(graphics.has(draw("circle", "invalid union")), false);
  assert.equal(graphics.has(draw("circle", "cancelled", "cancel")), false);
  assert.deepEqual(fitted(), ["moved", "second"]);
  assert.deepEqual([...graphics], [first, second]);
  await sketch.destroy();
});

test("native deletion and Clear do not turn a late update into a new area", async () => {
  const { sketch, component, draw, graphics, current, fitted } = fixture();
  sketch.setEditing(true);
  const first = draw("rectangle", "first");
  const second = draw("polygon", "second");
  graphics.delete(first);
  component.emit("arcgisDelete", { graphics: [first] });
  component.emit("arcgisUpdate", { state: "complete", graphics: [first], aborted: true });
  assert.deepEqual(fitted(), ["second"]);
  assert.deepEqual([...graphics], [second]);
  sketch.clear();
  assert.equal(current().aoi, null);
  assert.equal(current().activeCount, 0);
  assert.equal(graphics.size, 0);
  await sketch.destroy();
});

test("lock cancels a selected edit, ignores late create/delete, and teardown stops publication", async () => {
  const { sketch, component, draw, graphics, current, states } = fixture();
  sketch.setEditing(true);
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

test("both drafts are visible by default and only active graphics belong to Sketch", async () => {
  const { sketch, component, draw, current, graphics, layer, fitted, displayed } = fixture();
  sketch.setEditing(true);
  const aoi = draw("rectangle", "manual");
  assert.equal(sketch.setMode("detailed"), true);
  assert.deepEqual(displayed(), ["manual"]);
  assert.deepEqual(fitted(), ["manual"]);
  assert.equal(graphics.size, 0);
  component.arm("polyline");
  assert.equal(sketch.setMode("aoi"), false);
  component.arm(null);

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
  assert.equal(current().aoiCount, 1);
  assert.equal(current().activeCount, 7);
  assert.equal(current().visibleCount, 8);
  assert.equal(fitted().at(-1), "manual");

  assert.equal(sketch.setMode("aoi"), true);
  const [editableAoi] = graphics;
  assert.notEqual(editableAoi, aoi);
  assert.equal(editableAoi.geometry.name, "manual");
  assert.deepEqual(displayed(), [
    "C",
    "B",
    "line",
    "surface",
    "rectangle surface",
    "circle surface",
    "A",
  ]);
  // A stale event carrying the previous visit's editable identity cannot
  // consume the new update of the same accepted AOI.
  component.emit("arcgisUpdate", { state: "start", graphics: [editableAoi] });
  editableAoi.geometry = area("moved");
  component.emit("arcgisUpdate", { state: "complete", graphics: [aoi] });
  assert.equal(current().drawing, true);
  assert.deepEqual(current().aoi.areas, ["manual"]);
  component.emit("arcgisUpdate", { state: "complete", graphics: [editableAoi] });
  layer.add(first);
  component.emit("arcgisCreate", { state: "complete", tool: "polygon", graphic: first });
  assert.deepEqual([...graphics], [editableAoi]);
  assert.deepEqual(current().aoi.areas, ["moved"]);

  sketch.setInactiveVisible(false);
  assert.deepEqual(displayed(), []);
  assert.deepEqual(fitted(), ["moved"]);
  assert.equal(current().visibleCount, 1);
  assert.deepEqual(current().detailedGeometry.points, ["C", "B", "A"]);
  assert.equal(sketch.setMode("detailed"), true);
  assert.deepEqual(displayed(), []);
  assert.equal(fitted().includes("moved"), false);
  assert.deepEqual(current().aoi.areas, ["moved"]);
  sketch.clear();
  assert.equal(current().detailedGeometry, null);
  assert.equal(current().hasDraft, true);
  assert.deepEqual(fitted(), []);
  sketch.setInactiveVisible(true);
  assert.deepEqual(fitted(), ["moved"]);
  assert.deepEqual(displayed(), ["moved"]);
  await sketch.destroy();
});

test("rejected detail edits remain actionable while inactive until a valid edit or Clear", async () => {
  const { sketch, draw, current } = fixture();
  sketch.setEditing(true);
  draw("rectangle", "coverage");
  sketch.setMode("detailed");
  draw("point", "invalid");
  assert.equal(current().detailedGeometry, null);
  assert.equal(current().detailError, "Invalid detail shape.");
  sketch.setMode("aoi");
  sketch.setInactiveVisible(false);
  assert.equal(current().detailError, "Invalid detail shape.");
  assert.deepEqual(current().aoi.areas, ["coverage"]);
  sketch.setMode("detailed");
  draw("point", "valid");
  assert.equal(current().detailError, null);
  draw("point", "invalid");
  assert.deepEqual(current().detailedGeometry.points, ["valid"]);
  assert.equal(current().detailError, "Invalid detail shape.");
  sketch.clear();
  assert.equal(current().detailError, null);
  assert.equal(current().detailedGeometry, null);
  assert.deepEqual(current().aoi.areas, ["coverage"]);
  await sketch.destroy();
});

test("reset cancels the active operation, clears both drafts and blocks stale events", async () => {
  const { sketch, component, draw, current, graphics, layer, states } = fixture();
  sketch.setEditing(true);
  draw("polygon", "manual");
  sketch.setMode("detailed");
  draw("point", "detail");
  component.arm("polyline");
  sketch.clear({ all: true });
  assert.equal(current().mode, "aoi");
  assert.equal(current().hasDraft, false);
  assert.equal(current().drawing, true);
  assert.equal(sketch.setMode("detailed"), false);
  await setImmediate();
  assert.equal(component.cancelCount, 1);
  const lateGraphic = { geometry: area("late") };
  layer.add(lateGraphic);
  component.emit("arcgisCreate", { state: "complete", tool: "polygon", graphic: lateGraphic });
  assert.equal(graphics.size, 0);
  assert.equal(current().drawing, false);
  assert.equal(current().hasDraft, false);
  sketch.setMode("detailed");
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
  component.arm("polygon");
  const obsolete = { geometry: area("old AOI") };
  component.emit("arcgisCreate", { state: "start", tool: "polygon", graphic: obsolete });

  sketch.clear({ all: true });
  assert.equal(sketch.setMode("detailed"), false);
  await setImmediate();
  assert.equal(current().mode, "aoi");
  assert.equal(sketch.setMode("detailed"), true);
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
  assert.deepEqual(fitted(), ["new surface"]);
  assert.equal(current().activeCount, 0);
  await sketch.destroy();
});

test("replayed start, active, cancel and complete events leave a newer Polygon intact", async () => {
  const { sketch, component, current, graphics, layer, fitted } = fixture();
  sketch.setEditing(true);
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
  assert.equal(current().activeCount, 0);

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
  assert.equal(sketch.setMode("detailed"), true);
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

for (const mode of ["aoi", "detailed"]) {
  for (const tool of ["rectangle", "circle"]) {
    test(`${mode} ${tool} accepts a new native layer result after a different start graphic or no start`, async () => {
      const { sketch, component, draw, layer, current, fitted } = fixture();
      sketch.setEditing(true);
      if (mode === "detailed") assert.equal(sketch.setMode(mode), true);
      draw("polygon", "previous");

      for (const start of [true, false]) {
        const name = start ? "replacement" : "completion only";
        component.arm(tool);
        if (start) {
          const preview = { geometry: area("temporary") };
          layer.add(preview);
          component.emit("arcgisCreate", { state: "start", tool, graphic: preview });
        }
        const graphic = { geometry: area(name) };
        // Exercise completion before dearming or after dearming, including
        // attachment during the same SDK turn.
        if (!start) component.arm(null);
        component.emit("arcgisCreate", { state: "complete", tool, graphic });
        layer.add(graphic);
        if (start) component.arm(null);
        assert.equal(current().drawing, true);
        await setTimeout(0);
        assert.equal(current().drawing, false);
        assert.equal(current().message, null);
        assert.equal(fitted().at(-1), name);
      }
      assert.deepEqual(fitted(), ["previous", "replacement", "completion only"]);
      await sketch.destroy();
    });
  }
}

test("unattached completion is rejected persistently and the next valid shape clears feedback", async () => {
  const { sketch, component, draw, current, fitted } = fixture();
  sketch.setEditing(true);
  draw("rectangle", "previous");
  component.arm("circle");
  component.arm(null);
  component.emit("arcgisCreate", {
    state: "complete",
    tool: "circle",
    graphic: { geometry: area("unowned") },
  });
  await setTimeout(0);
  assert.equal(current().drawing, false);
  assert.match(current().message, /Draw again, edit the draft or clear it/);
  assert.deepEqual(fitted(), ["previous"]);
  sketch.setInactiveVisible(false);
  assert.match(current().message, /Draw again, edit the draft or clear it/);
  assert.equal(sketch.setMode("detailed"), true);
  assert.equal(sketch.setMode("aoi"), true);
  assert.match(current().message, /Draw again, edit the draft or clear it/);

  component.arm("circle");
  const graphic = { geometry: area("owned without insertion") };
  component.createGraphic = graphic;
  component.emit("arcgisCreate", { state: "complete", tool: "circle", graphic });
  component.createGraphic = null;
  component.arm(null);
  assert.equal(current().drawing, false);
  assert.equal(current().message, null);
  assert.deepEqual(fitted(), ["previous", "owned without insertion"]);
  await sketch.destroy();
});

test("cancelled and obsolete shape events cannot settle a new shape after reset or tool rearm", async () => {
  const { sketch, component, layer, current, fitted } = fixture();
  const emit = (state, graphic) =>
    component.emit("arcgisCreate", { state, tool: "rectangle", graphic });
  sketch.setEditing(true);
  component.arm("rectangle");
  const obsolete = { geometry: area("obsolete") };
  emit("start", obsolete);
  sketch.clear({ all: true });
  await setImmediate();

  sketch.setMode("detailed");
  component.arm("rectangle");
  const pending = { geometry: area("unknown late result") };
  layer.add(obsolete);
  emit("complete", obsolete);
  layer.add(pending);
  emit("complete", pending);
  await setTimeout(0);
  assert.equal(current().drawing, true);
  assert.deepEqual(fitted(), []);
  assert.equal(layer.graphics.includes(pending), false);
  assert.equal(layer.graphics.includes(obsolete), false);

  const actual = { geometry: area("current") };
  emit("start", actual);
  component.arm(null);
  emit("complete", actual);
  assert.equal(current().drawing, false);
  assert.deepEqual(fitted(), ["current"]);
  await sketch.destroy();
});

test("an unmatched shape waits for reported simplification and later uses the attached result", async () => {
  const { sketch, component, layer, current, fitted } = fixture();
  const graphic = { geometry: area("circle") };
  sketch.setEditing(true);
  component.arm("circle");
  component.geometrySimplificationInProgress = true;
  component.emit("arcgisPropertyChange", { name: "geometrySimplificationInProgress" });
  layer.add(graphic);
  component.emit("arcgisCreate", { state: "complete", tool: "circle", graphic });
  component.arm(null);
  await setTimeout(0);
  assert.equal(current().drawing, true);
  assert.deepEqual(fitted(), []);
  component.geometrySimplificationInProgress = false;
  component.emit("arcgisPropertyChange", { name: "geometrySimplificationInProgress" });
  await setTimeout(0);
  assert.equal(current().drawing, false);
  assert.deepEqual(fitted(), ["circle"]);
  await sketch.destroy();
});

test("an idle sketch with a missing terminal event settles and deferred work cannot publish after disposal", async () => {
  const { sketch, component, states, current, layer } = fixture();
  sketch.setEditing(true);
  component.arm("circle");
  component.emit("arcgisCreate", {
    state: "start",
    tool: "circle",
    graphic: { geometry: area("lost") },
  });
  component.arm(null);
  await setTimeout(0);
  assert.equal(current().drawing, false);
  assert.match(current().message, /Sketch could not finish/);

  component.arm("rectangle");
  const graphic = { geometry: area("deferred") };
  layer.add(graphic);
  component.arm(null);
  component.emit("arcgisCreate", { state: "complete", tool: "rectangle", graphic });
  const count = states.length;
  await sketch.destroy();
  await setTimeout(0);
  assert.equal(states.length, count);
});

test("completed creation, reshape, deletion and Clear undo and redo with fresh graphic identities", async () => {
  const { sketch, component, draw, current, graphics, layer } = fixture();
  sketch.setEditing(true);
  const former = draw("rectangle", "first");
  const second = draw("circle", "second");
  component.emit("arcgisUpdate", { state: "start", graphics: [former] });
  former.geometry = area("reshaped");
  component.emit("arcgisUpdate", { state: "complete", graphics: [former] });
  layer.remove(second);
  component.emit("arcgisDelete", { graphics: [second] });
  sketch.clear();
  assert.equal(current().aoi, null);
  assert.equal(current().hasDraft, true);

  for (const expected of [
    ["reshaped"],
    ["reshaped", "second"],
    ["first", "second"],
    ["first"],
    [],
  ]) {
    assert.equal(await sketch.undo(), true);
    assert.deepEqual(current().aoi?.areas ?? [], expected);
    assert.deepEqual(
      [...graphics].map((graphic) => graphic.geometry.name),
      expected
    );
    assert.equal(current().aoiCount, expected.length);
    assert.equal(graphics.has(former), false);
    assert.equal(graphics.has(second), false);
    component.emit("arcgisUpdate", { state: "complete", graphics: [former] });
    component.emit("arcgisDelete", { graphics: [second] });
    assert.deepEqual(current().aoi?.areas ?? [], expected);
  }
  assert.equal(current().canUndo, false);
  assert.equal(current().canRedo, true);
  assert.equal(current().hasDraft, true);
  assert.equal(await sketch.undo(), false);
  for (const expected of [
    ["first"],
    ["first", "second"],
    ["reshaped", "second"],
    ["reshaped"],
    [],
  ]) {
    assert.equal(await sketch.redo(), true);
    assert.deepEqual(current().aoi?.areas ?? [], expected);
  }
  assert.equal(current().canRedo, false);
  await sketch.destroy();
});

test("detailed history retains duplicate point order and stays independent from Simplified AOI", async () => {
  const { sketch, component, draw, current, graphics, displayed } = fixture();
  sketch.setEditing(true);
  draw("rectangle", "manual");
  await sketch.undo();

  assert.equal(sketch.setMode("detailed"), true);
  assert.equal(current().canRedo, false);
  draw("point", "A");
  draw("point", "B");
  const third = draw("point", "A");
  component.emit("arcgisUpdate", { state: "start", graphics: [third] });
  third.geometry = area("C", "point");
  component.emit("arcgisUpdate", { state: "complete", graphics: [third] });
  assert.equal(await sketch.undo(), true);
  assert.deepEqual(current().detailedGeometry.points, ["A", "B", "A"]);
  assert.deepEqual(
    [...graphics].map((graphic) => graphic.geometry.name),
    ["A", "B", "A"]
  );
  assert.equal(current().counts.point, 3);

  sketch.setMode("aoi");
  assert.deepEqual(displayed(), ["A", "B", "A"]);
  assert.equal(await sketch.redo(), true);
  assert.deepEqual(current().aoi.areas, ["manual"]);
  draw("circle", "new area");
  sketch.setMode("detailed");
  assert.equal(await sketch.redo(), true);
  assert.deepEqual(current().detailedGeometry.points, ["A", "B", "C"]);
  assert.deepEqual(current().aoi.areas, ["manual", "new area"]);
  await sketch.destroy();
});

test("cancelled, rejected and no-op edits preserve redo, and a new accepted edit invalidates it", async () => {
  const { sketch, component, draw, current, graphics } = fixture();
  sketch.setEditing(true);
  draw("polygon", "first");
  draw("rectangle", "second");
  await sketch.undo();
  const [graphic] = graphics;
  const update = (state, aborted = false) =>
    component.emit("arcgisUpdate", {
      state,
      graphics: [graphic],
      aborted,
    });
  update("start");
  assert.equal(component.hideUndoRedoMenu, true);
  assert.equal(await sketch.undo(), false);
  assert.equal(await sketch.redo(), false);
  graphic.geometry = area("transient");
  component.emit("arcgisUndo", { graphics: [graphic] });
  assert.deepEqual(current().aoi.areas, ["first"]);
  update("complete", true);
  assert.equal(component.hideUndoRedoMenu, true);
  update("start");
  update("complete");
  draw("rectangle", "invalid");
  draw("circle", "cancelled", "cancel");
  assert.equal(current().canRedo, true);
  assert.equal(await sketch.undo(), true);
  assert.equal(current().aoi, null);
  await sketch.redo();
  assert.deepEqual(current().aoi.areas, ["first"]);
  draw("circle", "new area");
  assert.equal(current().canRedo, false);
  assert.deepEqual(current().aoi.areas, ["first", "new area"]);
  await sketch.destroy();
});

test("history is bounded, locked during submission, and discarded by Reset in both layers", async () => {
  const { sketch, draw, current, component } = fixture();
  sketch.setEditing(true);
  for (let index = 0; index < 27; index++) draw("polygon", `area ${index}`);
  let undone = 0;
  while (await sketch.undo()) undone++;
  assert.equal(undone, 25);
  assert.equal(current().aoiCount, 2);

  sketch.setMode("detailed");
  draw("point", "detail");
  assert.equal(await sketch.undo(), true);
  sketch.setEditing(false);
  assert.equal(await sketch.undo(), false);
  assert.equal(await sketch.redo(), false);
  sketch.clear();
  sketch.setEditing(true);
  assert.equal(current().canRedo, true);

  component.arm("point");
  assert.equal(component.hideUndoRedoMenu, true);
  assert.equal(await sketch.redo(), false);
  sketch.clear({ all: true });
  await setImmediate();
  assert.equal(current().mode, "aoi");
  assert.equal(current().canUndo, false);
  assert.equal(current().canRedo, false);
  assert.equal(current().hasDraft, false);
  sketch.setMode("detailed");
  assert.equal(await sketch.undo(), false);
  assert.equal(await sketch.redo(), false);
  await sketch.destroy();
});

test("the shared pair uses the native stack for a detailed polyline, then the completed draft stack", async () => {
  const { sketch, component, current } = fixture();
  const nativeCalls = [];
  let releaseUndo;
  let undoAvailable = false;
  let redoAvailable = false;
  component.canUndo = async () => undoAvailable;
  component.canRedo = async () => redoAvailable;
  component.undo = async () => {
    nativeCalls.push("undo");
    await new Promise((resolve) => {
      releaseUndo = resolve;
    });
    undoAvailable = false;
    redoAvailable = true;
    component.emit("arcgisUndo", {});
  };
  component.redo = async () => {
    nativeCalls.push("redo");
    undoAvailable = true;
    redoAvailable = false;
    component.emit("arcgisRedo", {});
  };

  sketch.setEditing(true);
  sketch.setMode("detailed");
  component.arm("polyline");
  const graphic = {
    geometry: area("line", "polyline"),
    clone() {
      return { ...this, geometry: this.geometry.clone() };
    },
  };
  const emit = (state, type) =>
    component.emit("arcgisCreate", {
      state,
      tool: "polyline",
      graphic,
      toolEventInfo: { type },
    });
  assert.equal(current().nativeHistory, false);
  emit("start", "vertex-add");
  await setImmediate();
  assert.equal(current().nativeHistory, true);
  assert.equal(current().canUndo, false);
  undoAvailable = true;
  emit("active", "vertex-add");
  await setImmediate();
  assert.equal(current().canUndo, true);

  const first = sketch.undo();
  assert.equal(current().canUndo, false);
  assert.equal(await sketch.undo(), false);
  assert.deepEqual(nativeCalls, ["undo"]);
  releaseUndo();
  assert.equal(await first, true);
  await setImmediate();
  assert.equal(current().canRedo, true);
  assert.equal(await sketch.redo(), true);
  await setImmediate();
  assert.equal(current().canUndo, true);

  component.arm(null);
  assert.equal(current().canUndo, false);
  assert.equal(await sketch.undo(), false);
  emit("complete");
  assert.equal(current().nativeHistory, false);
  assert.equal(current().counts.polyline, 1);
  assert.equal(await sketch.undo(), true);
  assert.equal(current().counts.polyline, 0);
  assert.equal(await sketch.redo(), true);
  assert.equal(current().counts.polyline, 1);
  assert.deepEqual(nativeCalls, ["undo", "redo"]);
  assert.equal(component.hideUndoRedoMenu, true);
  await sketch.destroy();
});

test("native update reads are invalidated across cancellation, layer switch, edit lock and disposal", async () => {
  const { sketch, component, draw, current, states } = fixture();
  const requests = [];
  component.canUndo = () => new Promise((resolve) => requests.push(resolve));
  component.canRedo = async () => false;
  component.undo = async () => assert.fail("stale update availability invoked Undo");

  sketch.setEditing(true);
  const aoi = draw("rectangle", "original");
  component.arm("reshape");
  component.emit("arcgisUpdate", { state: "start", graphics: [aoi] });
  await Promise.resolve();
  assert.equal(requests.length, 1);
  component.emit("arcgisUpdate", {
    state: "active",
    toolEventInfo: { type: "reshape-stop" },
    graphics: [aoi],
  });
  await Promise.resolve();
  assert.equal(requests.length, 2);
  requests[0](true);
  await setImmediate();
  assert.equal(current().canUndo, false);

  component.emit("arcgisUpdate", { state: "complete", aborted: true, graphics: [aoi] });
  assert.equal(await sketch.undo(), false);
  component.arm(null);
  assert.equal(sketch.setMode("detailed"), true);
  requests[1](true);
  await setImmediate();
  assert.equal(current().canUndo, false);

  const point = draw("point", "detail");
  component.arm("move");
  component.emit("arcgisUpdate", { state: "start", graphics: [point] });
  await Promise.resolve();
  assert.equal(requests.length, 3);
  sketch.setEditing(false);
  assert.equal(await sketch.undo(), false);
  requests[2](true);
  await setImmediate();
  assert.equal(current().canUndo, false);
  assert.equal(current().counts.point, 1);

  sketch.setEditing(true);
  component.arm("move");
  component.emit("arcgisUpdate", { state: "start", graphics: [point] });
  await Promise.resolve();
  assert.equal(requests.length, 4);
  const count = states.length;
  await sketch.destroy();
  requests[3](true);
  await setImmediate();
  assert.equal(states.length, count);
});

test("new native availability survives a delayed command from a cancelled operation", async () => {
  const { sketch, component, draw, current } = fixture();
  let resolveUndo;
  component.canUndo = async () => true;
  component.undo = () =>
    new Promise((resolve) => {
      resolveUndo = resolve;
    });
  sketch.setEditing(true);
  const graphic = draw("rectangle", "draft");
  const update = (state, aborted) =>
    component.emit("arcgisUpdate", { state, aborted, graphics: [graphic] });
  component.arm("reshape");
  update("start");
  await setImmediate();
  const oldCommand = sketch.undo();
  update("complete", true);
  component.arm(null);
  component.arm("reshape");
  update("start");
  await setImmediate();
  assert.equal(current().canUndo, true);
  resolveUndo();
  await oldCommand;
  assert.equal(current().canUndo, true);
  await sketch.destroy();
});

function coordinateGraphic(name, type = "point") {
  return {
    geometry: area(name, type),
    clone() {
      return { ...this, geometry: this.geometry.clone() };
    },
  };
}

test("coordinate batch appends fresh editable graphics as one change and leaves manual history intact", async () => {
  const { sketch, component, draw, graphics, current, fitted } = fixture();
  sketch.setEditing(true);
  assert.equal(sketch.beginCoordinateEntry({}), false);
  draw("rectangle", "manual");
  const manual = current().aoi;
  sketch.setMode("detailed");
  const drawn = draw("point", "drawn point");
  draw("polyline", "drawn line");
  draw("polygon", "drawn surface");
  const before = current().detailedGeometry;
  const owner = {};
  assert.equal(current().canEnterCoordinates, true);
  assert.equal(sketch.beginCoordinateEntry(owner), true);
  assert.equal(current().coordinateEntryOpen, true);
  assert.equal(component.inert, true);
  assert.equal(component.updateOnGraphicClickDisabled, true);
  assert.equal(component.cancelCount, 0);
  const batch = [
    coordinateGraphic("first"),
    coordinateGraphic("repeat"),
    coordinateGraphic("first"),
  ];
  assert.deepEqual(sketch.validateCoordinateBatch(owner, batch), { ok: true });
  assert.equal(current().detailedGeometry, before);
  assert.equal(graphics.size, 3);
  assert.equal(current().canUndo, false);
  assert.equal(await sketch.undo(), false);
  assert.equal(await sketch.redo(), false);
  assert.equal(sketch.setMode("aoi"), false);
  sketch.setInactiveVisible(false);
  assert.equal(current().showInactive, true);
  sketch.clear();
  assert.equal(graphics.size, 3);
  assert.deepEqual(sketch.addCoordinateBatch(owner, batch), { ok: true });
  assert.equal(current().aoi, manual);
  assert.deepEqual(current().counts, { point: 4, polyline: 1, polygon: 1 });
  assert.deepEqual(current().detailedGeometry.points, ["drawn point", "first", "repeat", "first"]);
  assert.equal(graphics.has(drawn), true);
  assert.equal(graphics.has(batch[0]), true);
  assert.equal(graphics.has(batch[2]), true);
  assert.equal(sketch.addCoordinateBatch(owner, [coordinateGraphic("duplicate click")]).ok, false);
  sketch.endCoordinateEntry(owner);
  assert.equal(component.inert, false);
  assert.equal(component.updateOnGraphicClickDisabled, false);
  assert.equal(await sketch.undo(), true);
  assert.equal(current().detailedGeometry, before);
  assert.deepEqual(current().counts, { point: 1, polyline: 1, polygon: 1 });
  assert.equal(graphics.has(drawn), false);
  assert.equal(await sketch.redo(), true);
  assert.deepEqual(current().detailedGeometry.points, ["drawn point", "first", "repeat", "first"]);
  assert.equal(graphics.has(batch[0]), false);
  const edited = [...graphics].find((graphic) => graphic.geometry.name === "repeat");
  component.emit("arcgisUpdate", { state: "start", graphics: [edited] });
  edited.geometry = area("edited repeat", "point");
  component.emit("arcgisUpdate", { state: "complete", graphics: [edited] });
  assert.deepEqual(current().detailedGeometry.points, [
    "drawn point",
    "first",
    "edited repeat",
    "first",
  ]);
  graphics.delete(edited);
  component.emit("arcgisDelete", { graphics: [edited] });
  assert.deepEqual(current().detailedGeometry.points, ["drawn point", "first", "first"]);
  assert.equal(sketch.setMode("aoi"), true);
  assert.equal(await sketch.undo(), true);
  assert.equal(current().aoi, null);
  assert.equal(await sketch.redo(), true);
  assert.equal(current().aoi, manual);
  assert.equal(sketch.setMode("detailed"), true);
  assert.deepEqual(fitted(), [
    "drawn point",
    "drawn line",
    "drawn surface",
    "first",
    "first",
    "manual",
  ]);
  sketch.clear();
  assert.equal(current().activeCount, 0);
  assert.equal(await sketch.undo(), true);
  assert.equal(current().activeCount, 5);
  sketch.clear({ all: true });
  assert.equal(current().hasDraft, false);
  assert.equal(current().mode, "aoi");
  await sketch.destroy();
});

test("coordinate rejection is atomic and does not invalidate redo or accepted errors", async () => {
  const { sketch, draw, graphics, current, layer } = fixture();
  sketch.setEditing(true);
  draw("rectangle", "manual");
  sketch.setMode("detailed");
  draw("point", "one");
  draw("point", "two");
  assert.equal(await sketch.undo(), true);
  assert.equal(current().canRedo, true);
  const owner = {};
  const existing = [...graphics];
  const before = current().detailedGeometry;
  assert.equal(sketch.beginCoordinateEntry(owner), true);
  const cases = [
    [[coordinateGraphic("valid"), coordinateGraphic("invalid")], /Invalid detail/],
    [[coordinateGraphic("invalid union", "polygon")], /Cannot combine/],
    [[coordinateGraphic("invalid display")], /Display budget exceeded/],
    [[existing[0]], /fresh draft graphics/],
  ];
  for (const [batch, reason] of cases) {
    for (const action of ["validateCoordinateBatch", "addCoordinateBatch"]) {
      const result = sketch[action](owner, batch);
      assert.equal(result.ok, false);
      assert.match(result.message, reason);
      assert.deepEqual([...graphics], existing);
      assert.equal(current().detailedGeometry, before);
      assert.equal(current().detailError, null);
    }
  }
  const add = layer.add;
  layer.add = (graphic) => {
    if (graphic.geometry.name === "layer failure") throw new Error("Layer insertion failed.");
    return add(graphic);
  };
  assert.match(
    sketch.addCoordinateBatch(owner, [
      coordinateGraphic("valid"),
      coordinateGraphic("layer failure"),
    ]).message,
    /Layer insertion failed/
  );
  assert.deepEqual([...graphics], existing);
  layer.add = add;
  sketch.endCoordinateEntry(owner);
  assert.equal(current().canRedo, true);
  const next = {};
  assert.equal(sketch.beginCoordinateEntry(next), true);
  assert.equal(
    sketch.addCoordinateBatch(next, [
      coordinateGraphic("new line", "polyline"),
      coordinateGraphic("new area", "polygon"),
    ]).ok,
    true
  );
  sketch.endCoordinateEntry(next);
  assert.equal(current().canRedo, false);
  assert.equal(current().activeCount, 3);
  assert.equal(await sketch.undo(), true);
  assert.equal(current().activeCount, 1);
  await sketch.destroy();
});

test("coordinate owner cannot commandeer Sketch or survive reset, submission lock or disposal", async () => {
  const { sketch, component, draw, graphics, current, layer } = fixture();
  sketch.setEditing(true);
  sketch.setMode("detailed");
  const retained = draw("point", "retained");
  component.arm("polygon");
  assert.equal(sketch.beginCoordinateEntry({}), false);
  component.arm(null);
  const owner = {};
  assert.equal(sketch.beginCoordinateEntry(owner), true);
  component.arm("polyline");
  assert.equal(sketch.addCoordinateBatch(owner, [coordinateGraphic("blocked")]).ok, false);
  component.arm(null);
  const obsolete = coordinateGraphic("obsolete");
  layer.add(obsolete);
  component.emit("arcgisCreate", { state: "complete", tool: "point", graphic: obsolete });
  assert.equal(graphics.has(obsolete), false);
  assert.equal(graphics.has(retained), true);
  sketch.clear({ all: true });
  sketch.setMode("detailed");
  const newer = {};
  assert.equal(sketch.beginCoordinateEntry(newer), true);
  sketch.endCoordinateEntry(owner);
  assert.equal(current().coordinateEntryOpen, true);
  assert.equal(sketch.addCoordinateBatch(owner, [coordinateGraphic("obsolete")]).ok, false);
  sketch.setEditing(false);
  assert.equal(
    sketch.addCoordinateBatch(newer, [coordinateGraphic("submission blocked")]).ok,
    false
  );
  assert.equal(sketch.beginCoordinateEntry({}), false);
  sketch.setEditing(true);
  const final = {};
  assert.equal(sketch.beginCoordinateEntry(final), true);
  await sketch.destroy();
  assert.equal(sketch.addCoordinateBatch(final, [coordinateGraphic("disposed")]).ok, false);
  assert.equal(graphics.size, 0);
});

test("A seeded Editor group preserves untouched structures through edits, mode switches and Undo", async () => {
  const shape = (positions, type = "polygon") => ({
    type,
    positions,
    clone: () => shape(structuredClone(positions), type),
    toJSON: () => ({ positions, type }),
  });
  const aoi = [
    [
      [0, 0],
      [0, 5],
      [5, 5],
      [0, 0],
    ],
  ];
  const surface = [
    ...aoi,
    [
      [1, 1],
      [2, 1],
      [2, 2],
      [1, 1],
    ],
  ];
  const multiPath = [
    [
      [0, 0],
      [0, 5],
    ],
    [
      [1, 1],
      [2, 1],
    ],
  ];
  const adapter = {
    prepare: ({ positions }) => positions,
    combine: (prepared) => prepared.flatMap((item) => item),
  };
  const { sketch, component, graphics, current } = fixture({
    tools: { aoi: ["rectangle", "polygon", "circle"], curves: ["polyline"], surfaces: ["polygon"] },
    adapters: { aoi: adapter, curves: adapter, surfaces: adapter },
    labels: { aoi: "AOI", curves: "Curves", surfaces: "Surfaces" },
    replaceOnCreate: ["aoi"],
  });
  assert.equal(component.visualScale, "s");
  function seed(key, positions, type) {
    const original = shape(positions, type);
    const graphic = {
      geometry: original.clone(),
      clone() {
        return { ...this, geometry: this.geometry.clone() };
      },
    };
    sketch.seedGroup(key, [[graphic, { original, prepared: positions }]], positions);
  }
  seed("aoi", aoi);
  seed("curves", multiPath, "polyline");
  seed("surfaces", surface);
  sketch.setEditing(true);
  sketch.setMode("surfaces");
  const [graphic] = graphics;
  const additional = [
    [3, 3],
    [3, 4],
    [4, 4],
    [3, 3],
  ];
  component.emit("arcgisUpdate", { state: "start", graphics: [graphic] });
  graphic.geometry = shape([...surface, additional]);
  component.emit("arcgisUpdate", { state: "complete", graphics: [graphic] });
  assert.deepEqual(current().result, [...surface, additional]);
  sketch.setMode("curves");
  assert.deepEqual(current().result, multiPath);
  sketch.setMode("surfaces");
  assert.deepEqual(current().result, [...surface, additional]);
  assert.equal(await sketch.undo(), true);
  assert.deepEqual(current().result, surface);
  sketch.setMode("aoi");
  const [coverage] = graphics;
  component.emit("arcgisDelete", { graphics: [coverage] });
  assert.deepEqual(current().result, aoi);
  assert.match(current().message, /required/);
  await sketch.destroy();
});

test("the Editor's one Detailed Sketch accepts mixed drawing, reshape, deletion and coordinate shapes", async () => {
  const mixed = {
    prepare: ({ type, name }) => ({ type, name }),
    combine: (entries) => entries,
  };
  const { sketch, component, draw, layer, current, graphics } = fixture({
    tools: { aoi: [], detailed: [] },
    adapters: { aoi: mixed, detailed: mixed },
    labels: { aoi: "AOI", detailed: "Detailed" },
    replaceOnCreate: ["aoi"],
  });
  assert.equal(sketch.getMode(), "aoi");
  assert.equal(sketch.setMode("aoi"), false);
  assert.equal(sketch.setMode("detailed"), true);
  sketch.seedGroup("detailed", [], []);
  sketch.setEditorTools(["point", "polyline", "polygon", "rectangle", "circle"]);
  sketch.setEditing(true);
  for (const [tool, label] of [
    ["point", "point"],
    ["polyline", "curve"],
    ["rectangle", "surface"],
  ])
    draw(tool, label);
  assert.deepEqual(
    current().result.map(({ name }) => name),
    ["point", "curve", "surface"]
  );
  const curve = [...graphics].find((graphic) => graphic.geometry.name === "curve");
  component.emit("arcgisUpdate", { state: "start", graphics: [curve] });
  curve.geometry = area("reshaped curve", "polyline");
  component.emit("arcgisUpdate", { state: "complete", graphics: [curve] });
  const point = [...graphics].find((graphic) => graphic.geometry.name === "point");
  layer.remove(point);
  component.emit("arcgisDelete", { graphics: [point] });
  const owner = {};
  assert.equal(sketch.beginCoordinateEntry(owner), true);
  const added = coordinateGraphic("coordinate polygon", "polygon");
  assert.equal(sketch.addCoordinateBatch(owner, [added]).ok, true);
  sketch.endCoordinateEntry(owner);
  assert.deepEqual(
    current().result.map(({ name }) => name),
    ["reshaped curve", "surface", "coordinate polygon"]
  );
  assert.equal(await sketch.undo(), true);
  assert.equal(await sketch.undo(), true);
  assert.deepEqual(
    current().result.map(({ name }) => name),
    ["point", "reshaped curve", "surface"]
  );
  assert.equal(await sketch.redo(), true);
  assert.deepEqual(
    current().result.map(({ name }) => name),
    ["reshaped curve", "surface"]
  );

  sketch.setEditorTools(["point", "polyline"]);
  assert.deepEqual(component.availableCreateTools, ["point", "polyline"]);
  draw("polygon", "protected polygon");
  assert.equal(
    current().result.some(({ name }) => name === "protected polygon"),
    false
  );
  await sketch.destroy();
});
