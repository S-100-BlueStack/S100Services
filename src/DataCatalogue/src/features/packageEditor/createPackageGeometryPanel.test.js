import assert from "node:assert/strict";
import test from "node:test";
import { createPackageGeometryPanel } from "./createPackageGeometryPanel.js";
import { COORDINATE_ENTRY_MARKUP } from "../packageCreator/createCoordinateEntry.js";

test("Editor coordinates keep the shared stylesheet hook and distinct accessible references", () => {
  const previous = globalThis.document;
  const control = {
    setAttribute() {},
    addEventListener() {},
  };
  const panel = {
    ...control,
    querySelector() {
      return { ...control };
    },
  };
  globalThis.document = { createElement: () => panel };
  try {
    createPackageGeometryPanel({});
    const ids = [...panel.innerHTML.matchAll(/\bid="([^"]+)"/g)].map((match) => match[1]);
    const refs = [
      ...panel.innerHTML.matchAll(/\baria-(?:controls|describedby)="([^"]+)"/g),
    ].flatMap((match) => match[1].split(" "));
    assert.ok(panel.innerHTML.includes('class="dc-creator-coordinate-entry"'));
    assert.deepEqual(ids, [
      "dc-editor-coordinate-entry",
      "dc-editor-coordinate-help",
      "dc-editor-coordinate-error",
    ]);
    assert.deepEqual(refs, ids);
    assert.ok(COORDINATE_ENTRY_MARKUP.includes('id="dc-creator-coordinate-entry"'));
    assert.ok(COORDINATE_ENTRY_MARKUP.includes('aria-controls="dc-creator-coordinate-entry"'));
  } finally {
    if (previous === undefined) delete globalThis.document;
    else globalThis.document = previous;
  }
});

test("the Editor keeps one chronological Detailed undo stream, with type selection inside coordinate entry", () => {
  const previous = globalThis.document;
  const nodes = new Map();
  function node(selector) {
    if (!nodes.has(selector)) {
      const events = {};
      nodes.set(selector, {
        value: "",
        events,
        attributes: new Map(),
        options: selector.includes("coordinateType")
          ? ["point", "polyline", "polygon"].map((value) => ({ value }))
          : [],
        setAttribute(name, value) {
          this.attributes.set(name, value);
        },
        removeAttribute(name) {
          this.attributes.delete(name);
        },
        addEventListener(name, callback) {
          events[name] = callback;
        },
        focus() {
          focused = selector;
        },
      });
    }
    return nodes.get(selector);
  }
  const main = Object.assign(node("panel"), { querySelector: node });
  globalThis.document = { createElement: () => main };
  const get = (key) => node(`[data-geometry="${key}"]`);
  const coordinate = (key) => node(`[data-creator="${key}"]`);
  const points = "detailedGeometry.points";
  const curves = "detailedGeometry.curves";
  const surfaces = "detailedGeometry.surfaces";
  const modes = [
    { allowedModes: ["replace", "calculate", "restoreOriginal"], comparison: "modified" },
    { allowedModes: ["replace"], comparison: "unchanged" },
    { allowedModes: ["replace", "restoreOriginal"], comparison: "unchanged" },
    {
      allowedModes: ["clear", "restoreOriginal"],
      comparison: "modified",
      original: { present: true },
    },
  ];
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
  let snapshot = {
    geometry: {
      context: { editRevision: "rev", readOnlyReason: null, fields: modes },
      groups: [aoi, [], null, aoi],
    },
    operations: {},
    coherent: true,
  };
  let adapter;
  let coordinateType;
  let active;
  const discarded = [];
  let focused;
  const editor = {
    discardGeometryDraft(field) {
      discarded.push(field);
      return this.setGeometryOperations({ [field]: null });
    },
    setGeometryOperations(changes) {
      const operations = { ...snapshot.operations };
      for (const [field, operation] of Object.entries(changes)) {
        if (operation) operations[field] = operation;
        else delete operations[field];
      }
      snapshot = { ...snapshot, operations };
      view.render(snapshot);
      return true;
    },
  };
  const view = createPackageGeometryPanel({
    createMap(options) {
      adapter = options;
      return {
        sync(next) {
          active = next;
          adapter.onState({
            ready: true,
            coordinateGroups: next.scope === "detailed" ? [1, 2] : [],
            canEnterCoordinates: true,
          });
        },
        beginCoordinateEntry() {
          return true;
        },
        clearCoordinatePreview() {},
        endCoordinateEntry() {},
        addCoordinates(_owner, batch) {
          coordinateType = batch.type;
          adapter.onDraft({ [points]: { mode: "replace", geometries: [{ x: 1, y: 2, ...sr }] } });
          return { ok: true };
        },
        destroy() {},
      };
    },
    getEditor: () => editor,
    onInteraction() {},
  });
  const click = (key) => get(key).events.click();
  const selectScope = (value) => {
    get("scope").value = value;
    get("scope").events.change();
  };
  try {
    view.open();
    view.render(snapshot);
    assert.doesNotMatch(main.innerHTML, /data-geometry="(?:group|target)"/);
    assert.equal(get("actionsSummary").textContent, "AOI actions");
    assert.equal(get("restore0").hidden, false);
    assert.equal(get("clear3").hidden, true);
    click("calculate");
    selectScope("detailed");
    assert.equal(active.scope, "detailed");
    assert.equal(get("actionsSummary").textContent, "More actions");
    assert.match(main.innerHTML, />Clear all surfaces<\/button>/);
    assert.match(main.innerHTML, />Restore original surfaces<\/button>/);
    const visibleActions = () =>
      [...main.innerHTML.matchAll(/data-geometry="((?:clear|restore|reset|discard)\d)"/g)]
        .map(([, key]) => key)
        .filter((key) => !get(key).hidden);
    assert.deepEqual(visibleActions(), ["clear3", "restore3"]);
    get("actions").open = true;
    click("restore3");
    assert.deepEqual(snapshot.operations[surfaces], { mode: "restoreOriginal" });
    assert.equal(get("actions").open, false);
    assert.equal(focused, '[data-geometry="actionsSummary"]');
    assert.deepEqual(visibleActions(), ["clear3", "reset3"]);
    click("reset3");
    assert.equal(snapshot.operations[surfaces], undefined);
    click("undo");
    assert.deepEqual(snapshot.operations[surfaces], { mode: "restoreOriginal" });
    click("undo");
    assert.equal(snapshot.operations[surfaces], undefined);
    coordinate("coordinateOpen").events.click();
    assert.equal(coordinate("coordinateType").disabled, false);
    assert.deepEqual(
      coordinate("coordinateType").options.map(({ disabled }) => disabled),
      [false, false, true]
    );
    coordinate("coordinateText").value = "2, 1";
    coordinate("coordinateAdd").events.click();
    assert.equal(coordinateType, "point");
    adapter.onDraft({
      [curves]: {
        mode: "replace",
        geometry: {
          paths: [
            [
              [0, 0],
              [1, 1],
            ],
          ],
          ...sr,
        },
      },
    });
    click("clear3");
    assert.equal(get("clear3").hidden, true);
    assert.deepEqual(Object.keys(snapshot.operations), ["aoi", points, curves, surfaces]);
    click("undo");
    click("undo");
    assert.deepEqual(Object.keys(snapshot.operations), ["aoi", points]);
    selectScope("aoi");
    click("undo");
    assert.deepEqual(Object.keys(snapshot.operations), [points]);
    selectScope("detailed");
    click("redo");
    click("redo");
    assert.deepEqual(Object.keys(snapshot.operations), [points, curves, surfaces]);
    get("visible").checked = false;
    get("visible").events.change();
    assert.equal(get("legend0").hidden, true);
    assert.equal(get("legend1").hidden, false);
    snapshot = { ...snapshot, review: { kind: "uncertain" } };
    view.render(snapshot);
    assert.deepEqual(visibleActions(), ["discard1", "discard2", "discard3"]);
    snapshot = { ...snapshot, pending: true };
    view.render(snapshot);
    click("discard3");
    assert.deepEqual(discarded, []);
    snapshot = { ...snapshot, pending: false };
    view.render(snapshot);
    click("discard3");
    assert.deepEqual(discarded, [surfaces]);
    assert.deepEqual(Object.keys(snapshot.operations), [points, curves]);
    selectScope("aoi");
    assert.equal(get("actions").hidden, true);
  } finally {
    view.destroy();
    if (previous === undefined) delete globalThis.document;
    else globalThis.document = previous;
  }
});
