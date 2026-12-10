import assert from "node:assert/strict";
import test from "node:test";
import { setImmediate } from "node:timers/promises";
import { createBindingPreviewOwner } from "../../assignments/state/createBindingPreviewOwner.js";
import { previewAoiKey } from "../../../shared/api/bindingPreview.js";
import { createProspectiveWorkspaceOverlay } from "./createProspectiveWorkspaceOverlay.js";

test("Each Workstream publishes atomically, retaining other graphics even for equal IDs or polygons", async () => {
  const graphics = [];
  const layer = {
    addMany(items) {
      graphics.push(...items);
    },
    removeMany(items) {
      for (const item of items) graphics.splice(graphics.indexOf(item), 1);
    },
    destroy() {},
  };
  const overlay = createProspectiveWorkspaceOverlay({
    layer,
    async prepare(pipeline, { id }) {
      if (id === "invalid") throw new Error("Cannot project");
      return { pipeline, id };
    },
  });
  const { signal } = new AbortController();
  const same = { id: "same" };
  await overlay.set("First", [same], { signal });
  await assert.rejects(overlay.set("Second", [same, { id: "invalid" }], { signal }), /project/);
  assert.deepEqual(graphics, [{ pipeline: "First", id: "same" }]);
  await overlay.set("Second", [same], { signal });
  overlay.remove("First");
  assert.deepEqual(graphics, [{ pipeline: "Second", id: "same" }]);
  overlay.destroy();
  assert.deepEqual(graphics, []);
});

test("Partial addMany failure rolls back only the affected Workstream", async () => {
  const graphics = new Set();
  const layer = {
    addMany(items) {
      graphics.add(items[0]);
      if (items.length > 1) throw new Error("Layer publication failed");
    },
    removeMany(items) {
      for (const item of items) graphics.delete(item);
    },
    destroy() {},
  };
  const overlay = createProspectiveWorkspaceOverlay({ layer, prepare: async (_, item) => item });
  const { signal } = new AbortController();
  const saved = { id: "Independent" };
  await overlay.set("A", [saved], { signal });
  await assert.rejects(overlay.set("B", [{ id: "1" }, { id: "2" }], { signal }), /publication/);
  assert.deepEqual([...graphics], [saved]);
});

test("Cancellation and destruction prevent late preparation from changing the layer", async () => {
  let resume;
  const prep = new Promise((resolve) => {
    resume = resolve;
  });
  let calls = 0;
  let labelUpdates = 0;
  const layer = {
    addMany() {
      calls++;
    },
    destroy() {},
  };
  const labels = {
    replace() {
      labelUpdates++;
    },
    destroy() {},
  };
  const overlay = createProspectiveWorkspaceOverlay({ layer, labels, prepare: () => prep });
  const controller = new AbortController();
  const pending = overlay.set("First", [{ id: "First" }], { signal: controller.signal });
  const second = overlay.set("Second", [{ id: "Second" }], {
    signal: new AbortController().signal,
  });
  controller.abort();
  overlay.destroy();
  resume();
  await assert.rejects(pending, { name: "AbortError" });
  await assert.rejects(second, /unavailable/);
  assert.equal(calls, 0);
  assert.equal(labelUpdates, 0);
});

test("Published labels follow contextual polygons through deselection, rollback, failure and disposal", async () => {
  const graphics = new Set();
  const geometry = {};
  let shown = [];
  let destroyed = false;
  const layer = {
    addMany(items) {
      graphics.add(items[0]);
      if (items.length > 1) throw new Error("Cannot publish polygons");
    },
    removeMany(items) {
      for (const item of items) graphics.delete(item);
    },
    destroy() {},
  };
  const labels = {
    replace(entries) {
      shown = entries;
    },
    destroy() {
      destroyed = true;
      shown = [];
    },
  };
  const overlay = createProspectiveWorkspaceOverlay({
    layer,
    labels,
    prepare: async () => ({ geometry }),
  });
  const { signal } = new AbortController();
  const first = { id: "shared", displayName: "Actual First" };
  const second = { id: "shared", displayName: "Actual Second" };
  await overlay.set("First", [first], { signal });
  await overlay.set("Second", [second], { signal });
  assert.equal(graphics.size, 2);
  assert.deepEqual(shown, [
    { id: '["First","shared"]', text: "Actual First", geometry },
    { id: '["Second","shared"]', text: "Actual Second", geometry },
  ]);

  overlay.remove("First");
  assert.deepEqual(
    shown.map(({ text }) => text),
    ["Actual Second"]
  );
  await assert.rejects(overlay.set("First", [first, second], { signal }), /publish polygons/);
  assert.equal(graphics.size, 1);
  assert.deepEqual(
    shown.map(({ text }) => text),
    ["Actual Second"]
  );
  overlay.fail();
  assert.equal(graphics.size, 0);
  assert.deepEqual(shown, []);
  overlay.destroy();
  assert.equal(destroyed, true);
});

test("Optional label errors do not reject polygon publication, removal or disposal", async (t) => {
  const warning = t.mock.method(console, "warn", () => {});
  const graphics = new Set();
  let destroyed = false;
  const overlay = createProspectiveWorkspaceOverlay({
    layer: {
      addMany(items) {
        for (const item of items) graphics.add(item);
      },
      removeMany(items) {
        for (const item of items) graphics.delete(item);
      },
      destroy() {
        destroyed = true;
      },
    },
    labels: {
      replace() {
        throw new Error("Cannot render labels");
      },
      destroy() {
        throw new Error("Cannot destroy labels");
      },
    },
    prepare: async () => ({ geometry: {} }),
  });
  const { signal } = new AbortController();
  const workspace = { id: "ws", displayName: "Actual Workspace" };
  await overlay.set("First", [workspace], { signal });
  assert.equal(graphics.size, 1);
  overlay.remove("First");
  assert.equal(graphics.size, 0);
  overlay.destroy();
  assert.equal(destroyed, true);
  assert.equal(warning.mock.callCount(), 3);
});

test("The preview owner retires labels on AOI invalidation and saved relation reconciliation", async () => {
  const aoi = {
    rings: [
      [
        [12, 55],
        [12, 56],
        [13, 56],
        [13, 55],
        [12, 55],
      ],
    ],
    spatialReference: { wkid: 4326 },
  };
  const graphics = new Set();
  const requests = [];
  let labelEntries = [];
  const overlay = createProspectiveWorkspaceOverlay({
    layer: {
      addMany(items) {
        for (const graphic of items) graphics.add(graphic);
      },
      removeMany(items) {
        for (const graphic of items) graphics.delete(graphic);
      },
      destroy() {},
    },
    labels: {
      replace(entries) {
        labelEntries = entries;
      },
      destroy() {},
    },
    prepare: async (_, workspace) => ({ geometry: workspace.geometry }),
  });
  const owner = createBindingPreviewOwner({
    async read(packageId, pipelineId) {
      requests.push([packageId, pipelineId]);
      return {
        aoiKey: previewAoiKey(aoi),
        workspaces: [{ id: "ws", displayName: "Actual Workspace", geometry: aoi }],
      };
    },
    onStatus() {},
  });
  const selected = {
    feature: { id: "package" },
    record: { relations: {} },
    draft: { activeIds: ["pipeline"] },
  };
  try {
    owner.setRenderer(overlay);
    owner.sync(selected);
    owner.observe("package", "ready", aoi);
    await setImmediate();
    assert.equal(graphics.size, 1);
    assert.deepEqual(
      labelEntries.map(({ text }) => text),
      ["Actual Workspace"]
    );

    owner.observe("package", "unavailable");
    assert.equal(graphics.size, 0);
    assert.equal(labelEntries.length, 0);
    owner.observe("package", "ready", aoi);
    await setImmediate();
    assert.equal(labelEntries.length, 1);

    owner.sync({ ...selected, saving: true });
    assert.equal(graphics.size, 0);
    assert.equal(labelEntries.length, 0);
    owner.sync({ ...selected, record: { relations: { pipeline: { active: true } } } });
    await setImmediate();
    assert.deepEqual(requests, [
      ["package", "pipeline"],
      ["package", "pipeline"],
    ]);
    assert.equal(labelEntries.length, 0);
  } finally {
    owner.destroy();
    overlay.destroy();
  }
});
