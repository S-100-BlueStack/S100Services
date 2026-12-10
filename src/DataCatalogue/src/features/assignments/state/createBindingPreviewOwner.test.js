import assert from "node:assert/strict";
import { setImmediate } from "node:timers/promises";
import test from "node:test";
import { previewAoiKey } from "../../../shared/api/bindingPreview.js";
import { createAssignmentSession } from "./createAssignmentSession.js";
import { createBindingPreviewOwner } from "./createBindingPreviewOwner.js";

const aoi = (x = 12) => ({
  spatialReference: { wkid: 4326 },
  rings: [
    [
      [x, 55],
      [x, 56],
      [x + 1, 56],
      [x + 1, 55],
      [x, 55],
    ],
  ],
});
const bound = { saved: { active: true, bindingId: "saved" } };
const state = (activeIds = [], overrides = {}) => ({
  feature: { id: "P" },
  record: { relations: bound },
  draft: { activeIds, comments: [] },
  ...overrides,
});

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((ok, fail) => {
    resolve = ok;
    reject = fail;
  });
  return { promise, resolve, reject };
}

function fixture({ holdPaint = false } = {}) {
  const calls = [];
  const statuses = new Map();
  const graphics = new Map();
  const preparations = [];
  const renderer = {
    async set(pipeline, workspaces, { signal }) {
      const prep = { pipeline, signal, ...deferred() };
      preparations.push(prep);
      if (holdPaint) await prep.promise;
      signal.throwIfAborted();
      graphics.set(pipeline, workspaces);
    },
    remove: (pipeline) => graphics.delete(pipeline),
  };
  const owner = createBindingPreviewOwner({
    read(packageId, pipelineId, { signal }) {
      const pending = deferred();
      calls.push({
        packageId,
        pipelineId,
        signal,
        reject: pending.reject,
        resolve(x = 12, names = ["Example"]) {
          pending.resolve({
            aoiKey: previewAoiKey(aoi(x)),
            workspaces: names.map((displayName) => ({ id: "same-id", displayName })),
          });
        },
      });
      return pending.promise;
    },
    onStatus: (pipeline, status) => statuses.set(pipeline, status),
  });
  owner.setRenderer(renderer);
  return { owner, calls, statuses, graphics, renderer, preparations };
}

test("Selection and saved off/on cost zero; new additions use at most two concurrent reads", async () => {
  const { owner, calls, statuses, graphics, preparations } = fixture();
  owner.sync(state(["saved"]));
  owner.observe("P", "ready", aoi());
  owner.sync(state([]));
  owner.sync(state(["saved"]));
  await setImmediate();
  assert.equal(calls.length, 0);

  owner.sync(state(["saved", "p1", "p2", "p3", "obsolete"]));
  await setImmediate();
  assert.deepEqual(
    calls.map(({ pipelineId }) => pipelineId),
    ["p1", "p2"]
  );
  owner.sync(state(["saved", "p1", "p2", "p3"]));
  calls[1].resolve();
  await setImmediate();
  assert.deepEqual(
    calls.map(({ pipelineId }) => pipelineId),
    ["p1", "p2", "p3"]
  );
  calls[0].resolve();
  calls[2].resolve(12, []);
  await setImmediate();
  assert.deepEqual([...graphics.keys()].sort(), ["p1", "p2", "p3"]);
  assert.deepEqual(statuses.get("p3"), { status: "ready", names: [] });
  assert.equal(graphics.get("p1")[0].id, graphics.get("p2")[0].id);
  for (let i = 0; i < 10; i++) {
    owner.sync(
      state(["saved", "p1", "p2", "p3"], {
        feature: { id: "P", title: `Metadata ${i}` },
        draft: { activeIds: ["saved", "p1", "p2", "p3"], comments: [{ text: String(i) }] },
      })
    );
    owner.observe("P", "ready", aoi());
  }
  await setImmediate();
  assert.equal(calls.length, 3);
  assert.equal(preparations.length, 3);
  owner.destroy();
});

test("Rapid recheck, failed selection, recurrence and deactivation retire obsolete outcomes", async () => {
  const { owner, calls, statuses, graphics } = fixture();
  owner.sync(state(["p1", "p2"]));
  owner.observe("P", "ready", aoi());
  await setImmediate();
  owner.sync(state(["p2"]));
  owner.sync(state(["p1", "p2"]));
  assert.equal(calls[0].signal.aborted, true);
  calls[0].reject(new Error("obsolete"));
  await setImmediate();
  assert.equal(calls.length, 3);
  calls[2].resolve(12, ["current"]);
  await setImmediate();
  assert.deepEqual(statuses.get("p1").names, ["current"]);

  owner.sync(state(["p1", "p2"], { loading: true }));
  assert.equal(graphics.size, 0);
  assert.equal(calls[1].signal.aborted, true);
  owner.sync(state(["p1", "p2"], { selectionError: "Selection failed" }));
  calls[1].resolve(12, ["obsolete"]);
  await setImmediate();
  assert.equal(calls.length, 5);
  owner.sync(state([], { feature: null }));
  owner.sync(state(["p1"]));
  owner.observe("P", "ready", aoi());
  calls[3].reject(new Error("old selection"));
  calls[4].resolve(12, ["old selection"]);
  await setImmediate();
  assert.equal(calls.length, 6);
  assert.equal(graphics.size, 0);
  owner.setActive(false);
  assert.equal(calls[5].signal.aborted, true);
  calls[5].resolve(12, ["inactive"]);
  await setImmediate();
  owner.setActive(true);
  await setImmediate();
  assert.equal(calls.length, 7);
  owner.destroy();
  assert.equal(calls[6].signal.aborted, true);
  calls[6].reject(new Error("disposed"));
  await setImmediate();
  assert.equal(calls.length, 7);
  assert.equal(graphics.size, 0);
});

test("AOI readiness, mismatch, retry, receipt change and denial share one owner", async () => {
  const { owner, calls, statuses, graphics } = fixture();
  owner.sync(state(["p1"]));
  await setImmediate();
  assert.equal(calls.length, 0);
  assert.match(statuses.get("p1").message, /current Package AOI/);
  owner.observe("other", "ready", aoi());
  owner.observe("P", "ready", { ...aoi(), spatialReference: {} });
  await setImmediate();
  assert.equal(calls.length, 0);

  owner.observe("P", "ready", aoi());
  await setImmediate();
  calls[0].resolve(13, []);
  await setImmediate();
  assert.match(statuses.get("p1").message, /differs/);
  assert.equal(graphics.size, 0);
  assert.equal(calls.length, 1);
  owner.retry("p1");
  owner.retry("p1");
  await setImmediate();
  assert.equal(calls.length, 2);

  owner.setGeometryUncertain("P", true);
  assert.equal(calls[1].signal.aborted, true);
  calls[1].resolve();
  owner.observe("P", "ready", aoi(13));
  await setImmediate();
  assert.equal(calls.length, 2);
  owner.setGeometryUncertain("P", false);
  await setImmediate();
  assert.equal(calls.length, 3);
  calls[2].resolve(13);
  await setImmediate();
  assert.equal(graphics.size, 1);
  owner.observe("P", "unavailable");
  assert.equal(graphics.size, 0);
  owner.observe("P", "ready", aoi(14));
  await setImmediate();
  assert.equal(calls.length, 4);
  calls[3].resolve(14, []);
  await setImmediate();
  assert.deepEqual(statuses.get("p1").names, []);
  owner.destroy();
});

test("Map replacement waits for authorized evidence, reuses complete results and ignores late preparation", async () => {
  const { owner, calls, graphics, renderer, preparations, statuses } = fixture({ holdPaint: true });
  owner.sync(state(["p1"]));
  owner.observe("P", "ready", aoi());
  await setImmediate();
  calls[0].resolve();
  await setImmediate();
  assert.equal(preparations.length, 1);
  owner.setRenderer(renderer, { retry: true });
  assert.equal(preparations[0].signal.aborted, true);
  preparations[0].resolve();
  await setImmediate();
  assert.equal(graphics.size, 0);
  owner.observe("P", "ready", aoi());
  assert.equal(preparations.length, 2);
  preparations[1].resolve();
  await setImmediate();
  assert.equal(statuses.get("p1").status, "ready");
  assert.equal(calls.length, 1);
  owner.rendererFailed();
  assert.equal(graphics.size, 0);
  assert.equal(
    statuses.get("p1").message,
    "Expected Workspace matches are unavailable. Retry the Assignment map if needed."
  );
  owner.setRenderer(renderer, { retry: true });
  owner.observe("P", "ready", aoi());
  preparations[2].resolve();
  await setImmediate();
  assert.equal(calls.length, 1);
  assert.equal(graphics.size, 1);
  owner.destroy();
});

test("Timeout frees a slot, Retry stays pair-scoped and discarded Packages wait for Reopen", async () => {
  const { owner, calls, statuses } = fixture();
  const record = { assignmentStatus: "discarded", relations: {} };
  owner.sync(state(["p1", "p2", "p3"], { record }));
  owner.observe("P", "ready", aoi());
  await setImmediate();
  assert.match(statuses.get("p1").message, /after reopening/);
  assert.equal(calls.length, 0);
  owner.sync(state(["p1", "p2", "p3"]));
  await setImmediate();
  calls[0].reject(Object.assign(new Error("Timeout"), { name: "BindingRequestTimeoutError" }));
  calls[1].reject(Object.assign(new Error("Forbidden"), { status: 403 }));
  await setImmediate();
  assert.match(statuses.get("p1").message, /timed out/);
  assert.match(statuses.get("p2").message, /denied/);
  assert.deepEqual(
    calls.map(({ pipelineId }) => pipelineId),
    ["p1", "p2", "p3"]
  );
  owner.retry("p1");
  await setImmediate();
  assert.deepEqual(
    calls.map(({ pipelineId }) => pipelineId),
    ["p1", "p2", "p3", "p1"]
  );
  owner.destroy();
});

test("Actual assignment session saves while preview is pending and rebases uncertain additions", async () => {
  const { owner, calls, statuses, graphics } = fixture();
  const save = deferred();
  const writes = [];
  const saved = { relations: bound };
  const session = createAssignmentSession({
    services: {
      source: "live",
      features: { get: async (id) => ({ id }) },
      assignments: {
        load: async () => saved,
        save(id, draft) {
          writes.push({ id, draft });
          return save.promise;
        },
        reconcile: async () => ({ relations: { one: { active: true, bindingId: "added" } } }),
      },
    },
  });
  session.subscribe(owner.sync);
  await session.select("P");
  owner.observe("P", "ready", aoi());
  session.setAssigned("saved", false);
  session.setAssigned("one", true);
  session.setAssigned("two", true);
  await setImmediate();
  assert.equal(calls.length, 2);
  const pending = session.save();
  await setImmediate();
  assert.equal(writes.length, 1);
  assert.deepEqual(writes[0].draft, { activeIds: ["one", "two"], comments: [] });
  assert.ok(calls.every(({ signal }) => signal.aborted));
  assert.equal(session.snapshot().record.relations.saved.bindingId, "saved");
  assert.equal(graphics.size, 0);
  save.reject(Object.assign(new Error("Outcome unknown"), { requiresReconciliation: true }));
  assert.equal(await pending, false);
  calls[0].resolve();
  calls[1].reject(new Error("late error"));
  await setImmediate();
  assert.equal(calls.length, 2);
  assert.match(statuses.get("two").message, /saved bindings are verified/);
  assert.equal(await session.reconcile(), true);
  await setImmediate();
  assert.equal(session.snapshot().record.relations.one.bindingId, "added");
  assert.equal(statuses.get("one"), null);
  assert.deepEqual(
    calls.map(({ pipelineId }) => pipelineId),
    ["one", "two", "two"]
  );
  owner.destroy();
  session.destroy();
});
