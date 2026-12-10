import { createPackageGeometryReceipts } from "./createPackageGeometryReceipts.js";
import test from "node:test";
import assert from "node:assert/strict";
import {
  createPackageGeometryOverlay,
  packageGeometryMessage,
} from "./createPackageGeometryOverlay.js";

const deferred = () => {
  let resolve;
  let reject;
  const promise = new Promise((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
};

function fixture({
  onReceiptReconciled,
  onAoiEvidence,
  receipts = createPackageGeometryReceipts(),
} = {}) {
  const requests = new Map();
  const published = [];
  const draws = [];
  const focused = [];
  let disposed = false;
  const overlay = createPackageGeometryOverlay({
    source: {
      load(id, { signal, includeAoiEvidence }) {
        const request = deferred();
        requests.set(id, { ...request, signal, includeAoiEvidence });
        return request.promise;
      },
    },
    renderer: {
      stop() {
        draws.push("stop");
      },
      clear() {
        draws.push("clear");
      },
      async prepare(data) {
        if (disposed) throw new Error("disposed");
        return { graphics: data.graphics ?? [], detailCount: data.detailCount ?? 0 };
      },
      replace(data) {
        draws.push(["replace", data.graphics]);
      },
      async focus(data, { shouldApply }) {
        if (shouldApply()) focused.push(data.graphics);
        return true;
      },
      destroy() {
        disposed = true;
      },
    },
    onStatus: (state) => published.push(state),
    onReceiptReconciled,
    onAoiEvidence,
    receipts,
  });
  return { overlay, requests, published, draws, focused, receipts };
}

test("Out-of-order Package selections never publish the superseded geometry", async () => {
  const { overlay, requests, published, draws, focused } = fixture();
  const a = overlay.setPackage("A", { autoFocus: true });
  const b = overlay.setPackage("B", { autoFocus: true });
  assert.equal(requests.get("A").signal.aborted, true);
  requests.get("B").resolve({ aoi: {}, graphics: ["B"] });
  await b;
  requests.get("A").resolve({ aoi: {}, graphics: ["A"] });
  await a;
  assert.deepEqual(draws.filter(Array.isArray), [["replace", ["B"]]]);
  assert.deepEqual(focused, [["B"]]);
  assert.equal(published.at(-1).status, "ready");
});

test("Keep previous graphics during a new Package read, then atomically replace", async () => {
  const { overlay, requests, draws } = fixture();
  let pending = overlay.setPackage("A");
  requests.get("A").resolve({ aoi: {}, graphics: ["A"] });
  await pending;
  const count = draws.length;
  pending = overlay.setPackage("B");
  assert.equal(draws.length, count + 1); // Only stop; no clear while B is loading.
  assert.equal(draws.at(-1), "stop");
  requests.get("B").resolve({ aoi: {}, graphics: ["B"] });
  await pending;
  assert.deepEqual(draws.filter(Array.isArray), [
    ["replace", ["A"]],
    ["replace", ["B"]],
  ]);
});

test("Nullable detailed geometry and a genuinely absent AOI are valid empty states", async () => {
  const { overlay, requests, published, draws } = fixture();
  const pending = overlay.setPackage("A");
  requests.get("A").resolve({ aoi: null, detailedGeometry: null, graphics: [] });
  await pending;
  assert.equal(published.at(-1).status, "empty");
  assert.equal(published.at(-1).hasGeometry, false);
  assert.match(packageGeometryMessage(published.at(-1)), /No Package geometry/);
  assert.deepEqual(draws.filter(Array.isArray), [["replace", []]]);
});

test("Errors and destroyed overlays do not keep stale Packages or publish late updates", async () => {
  const { overlay, requests, published, draws } = fixture();
  const a = overlay.setPackage("A");
  requests.get("A").reject(new Error("Geometry returned 500"));
  await a;
  assert.equal(published.at(-1).status, "error");
  assert.match(packageGeometryMessage(published.at(-1)), /500/);
  assert.equal(draws.at(-1), "clear");
  const b = overlay.setPackage("B");
  const last = published.length;
  overlay.destroy();
  requests.get("B").resolve({ aoi: {}, graphics: ["late"] });
  await b;
  assert.equal(published.length, last);
  assert.equal(draws.filter(Array.isArray).length, 0);
});

test("Repeated Jobs context for the same Package does not issue duplicate reads", async () => {
  const { overlay, requests, draws } = fixture();
  const a = overlay.setPackage("A");
  const b = overlay.setPackage("A");
  requests.get("A").resolve({ aoi: {}, graphics: ["A"] });
  await Promise.all([a, b]);
  assert.equal(draws.filter(Array.isArray).length, 1);
  await overlay.setPackage(null);
  assert.equal(draws.at(-1), "clear");
});

test("A superseded ArcGIS preparation cannot publish or focus after a newer selection", async () => {
  const geometryReads = new Map();
  const preparations = new Map();
  const replaced = [];
  let focusCount = 0;
  const overlay = createPackageGeometryOverlay({
    source: {
      load(id) {
        const pending = deferred();
        geometryReads.set(id, pending);
        return pending.promise;
      },
    },
    renderer: {
      stop() {},
      clear() {},
      prepare(data, { shouldApply }) {
        const pending = deferred();
        preparations.set(data.id, { ...pending, shouldApply });
        return pending.promise;
      },
      replace(data) {
        replaced.push(data.id);
      },
      async focus() {
        focusCount++;
      },
      destroy() {},
    },
  });
  const first = overlay.setPackage("A", { autoFocus: true });
  geometryReads.get("A").resolve({ id: "A" });
  await Promise.resolve();
  assert.equal(preparations.has("A"), true);
  const second = overlay.setPackage("B", { autoFocus: true });
  geometryReads.get("B").resolve({ id: "B" });
  await Promise.resolve();
  preparations.get("B").resolve({ id: "B", graphics: [{}], detailCount: 0 });
  await second;
  assert.equal(preparations.get("A").shouldApply(), false);
  preparations.get("A").resolve({ id: "A", graphics: [{}], detailCount: 0 });
  await first;
  assert.deepEqual(replaced, ["B"]);
  assert.equal(focusCount, 1);
});

test("A same-ID receipt overrides an unfinished ordinary read without a new request or focus", async () => {
  const { overlay, requests, draws, focused } = fixture();
  const prior = overlay.setPackage("A", { autoFocus: true });
  const read = requests.get("A");
  await overlay.setPackage("A", { receipt: { aoi: {}, graphics: ["saved"] } });
  read.resolve({ aoi: {}, graphics: ["lagging"] });
  await prior;
  assert.equal(read.signal.aborted, true);
  assert.equal(requests.get("A"), read);
  assert.deepEqual(draws.filter(Array.isArray), [["replace", ["saved"]]]);
  assert.deepEqual(focused, []);
});

test("an event-backed read retires the receipt and later current geometry is free to change", async () => {
  const settled = [];
  const { overlay, requests, draws, focused } = fixture({
    onReceiptReconciled: (...args) => settled.push(args),
  });
  const receipt = { aoi: {}, graphics: ["saved"] };
  await overlay.setPackage("A", { receipt });
  const recheck = overlay.setPackage("A", { reload: true });
  const matching = { aoi: {}, graphics: ["saved"] };
  requests.get("A").resolve(matching);
  await recheck;
  assert.deepEqual(settled, [["A", receipt, matching]]);
  const later = overlay.setPackage("A", { reload: true });
  requests.get("A").resolve({ aoi: {}, graphics: ["newer"] });
  await later;
  assert.deepEqual(draws.filter(Array.isArray).at(-1), ["replace", ["newer"]]);
  assert.deepEqual(focused, []);
});

test("a transient failure retains receipt graphics as an error without retiring protection", async () => {
  const settled = [];
  const { overlay, requests, draws, receipts } = fixture({
    onReceiptReconciled: (...args) => settled.push(args),
  });
  const receipt = { aoi: {}, graphics: ["saved"] };
  receipts.remember("A", receipt);
  const failed = overlay.setPackage("A");
  requests.get("A").reject(Object.assign(new Error("503 unavailable"), { status: 503 }));
  const state = await failed;
  assert.equal(state.status, "error");
  assert.equal(state.retained, true);
  assert.equal(state.hasGeometry, true);
  assert.match(packageGeometryMessage(state), /previously verified.*503 unavailable/);
  assert.deepEqual(settled, []);
  assert.deepEqual(draws.filter(Array.isArray), [["replace", ["saved"]]]);
});

test("a late failed reconciliation cannot restore an older receipt over a newer publication", async () => {
  const settled = [];
  const { overlay, requests, draws, receipts } = fixture({
    onReceiptReconciled: (...args) => settled.push(args),
  });
  const receipt = { aoi: {}, graphics: ["older"] };
  receipts.remember("A", receipt);
  const pending = overlay.setPackage("A");
  const request = requests.get("A");
  await overlay.setPackage("A", { receipt: { aoi: {}, graphics: ["newer"] } });
  request.reject(new Error("Late failure"));
  await pending;
  assert.equal(request.signal.aborted, true);
  assert.deepEqual(draws.filter(Array.isArray), [["replace", ["newer"]]]);
  assert.deepEqual(settled, []);
});

test("denied or missing geometry never presents an older receipt as available", async () => {
  for (const status of [401, 403, 404]) {
    const { overlay, requests, draws } = fixture();
    const receipt = { aoi: {}, graphics: ["saved"] };
    await overlay.setPackage("A", { receipt });
    const read = overlay.setPackage("A", { reload: true });
    requests.get("A").reject(Object.assign(new Error("Package geometry unavailable"), { status }));
    const state = await read;
    assert.equal(state.status, "error");
    assert.equal(state.retained, false);
    assert.equal(state.hasGeometry, false);
    assert.equal(draws.at(-1), "clear");
  }
});

test("401, 403 and 404 retire geometry through retry, reselection and map recreation", async (t) => {
  for (const status of [401, 403, 404]) {
    await t.test(`HTTP ${status}`, async () => {
      const { overlay, requests, draws, receipts } = fixture();
      const receipt = { aoi: {}, graphics: ["retired"] };
      const unrelated = { aoi: {}, graphics: ["unrelated"] };
      receipts.remember("B", unrelated);
      await overlay.setPackage("A", { receipt });
      const denial = overlay.setPackage("A", { reload: true });
      requests.get("A").reject(Object.assign(new Error("Access denied"), { status }));
      assert.equal((await denial).hasGeometry, false);
      assert.equal(receipts.get("A"), undefined);
      assert.equal(receipts.get("B"), unrelated);

      async function expectTransientError(view, options) {
        const failed = view.overlay.setPackage("A", options);
        view.requests
          .get("A")
          .reject(Object.assign(new Error("Temporarily unavailable"), { status: 503 }));
        const state = await failed;
        assert.equal(state.status, "error");
        assert.equal(state.retained, false);
        assert.equal(state.hasGeometry, false);
        assert.match(state.message, /Temporarily unavailable/);
      }

      await expectTransientError({ overlay, requests }, { reload: true, retainedReceipt: receipt });
      await overlay.setPackage(null);
      await expectTransientError({ overlay, requests }, {});
      assert.deepEqual(draws.filter(Array.isArray), [["replace", ["retired"]]]);
      overlay.destroy();

      const recreated = fixture({ receipts });
      await expectTransientError(recreated, { retainedReceipt: receipt });
      assert.deepEqual(recreated.draws.filter(Array.isArray), []);
      const fresh = recreated.overlay.setPackage("A", { reload: true });
      recreated.requests.get("A").resolve({ aoi: {}, graphics: ["fresh authorized geometry"] });
      assert.equal((await fresh).status, "ready");

      const afterAuthorization = recreated.overlay.setPackage("A", { reload: true });
      recreated.requests
        .get("A")
        .reject(Object.assign(new Error("Temporarily unavailable"), { status: 503 }));
      const current = await afterAuthorization;
      assert.equal(current.status, "error");
      assert.equal(current.retained, true);
      assert.equal(current.hasGeometry, true);
      assert.deepEqual(recreated.draws.filter(Array.isArray), [
        ["replace", ["fresh authorized geometry"]],
      ]);
    });
  }
});

test("Assignment and Main Map share denial for the affected package", async (t) => {
  for (const origin of ["Assignment", "Main Map"]) {
    await t.test(origin, async () => {
      const receipts = createPackageGeometryReceipts();
      const views = { Assignment: fixture({ receipts }), "Main Map": fixture({ receipts }) };
      const denying = views[origin];
      const other = views[origin === "Assignment" ? "Main Map" : "Assignment"];
      const receipt = { aoi: {}, graphics: ["shared"] };
      await denying.overlay.setPackage("A", { receipt });
      await other.overlay.setPackage("A", { receipt });
      const pendingOther = other.overlay.setPackage("A", { reload: true });
      const olderRead = other.requests.get("A");
      const deny = denying.overlay.setPackage("A", { reload: true });
      denying.requests.get("A").reject(Object.assign(new Error("Access denied"), { status: 403 }));
      await deny;

      assert.equal(olderRead.signal.aborted, true);
      olderRead.resolve({ aoi: {}, graphics: ["old in-flight data"] });
      await pendingOther;
      assert.equal(receipts.get("A"), undefined);
      assert.equal(other.overlay.getState().status, "error");
      assert.equal(other.overlay.getState().hasGeometry, false);
      assert.deepEqual(other.draws.filter(Array.isArray), [["replace", ["shared"]]]);

      const retry = other.overlay.setPackage("A", { reload: true });
      other.requests
        .get("A")
        .reject(Object.assign(new Error("Temporarily unavailable"), { status: 503 }));
      assert.equal((await retry).retained, false);
      assert.equal(other.draws.at(-1), "clear");
    });
  }
});

test("a superseded denial cannot retire a newer authorized receipt in either map", async () => {
  const receipts = createPackageGeometryReceipts();
  const assignment = fixture({ receipts });
  const main = fixture({ receipts });
  const original = { aoi: {}, graphics: ["older"] };
  const authorized = { aoi: {}, graphics: ["authorized"] };
  await assignment.overlay.setPackage("A", { receipt: original });
  const pending = assignment.overlay.setPackage("A", { reload: true });
  const oldRead = assignment.requests.get("A");
  await main.overlay.setPackage("A", { receipt: authorized });
  oldRead.reject(Object.assign(new Error("Late denial"), { status: 403 }));
  assert.equal((await pending).status, "ready");
  assert.equal(receipts.get("A"), authorized);
  assert.equal(main.overlay.getState().hasGeometry, true);
  assert.deepEqual(assignment.draws.filter(Array.isArray).at(-1), ["replace", ["authorized"]]);
});

test("a locally superseded denial cannot clear newer geometry", async () => {
  const { overlay, requests, draws, receipts } = fixture();
  const pending = overlay.setPackage("A");
  const oldRead = requests.get("A");
  const receipt = { aoi: {}, graphics: ["new authorized receipt"] };
  await overlay.setPackage("A", { receipt });
  oldRead.reject(Object.assign(new Error("Late denial"), { status: 404 }));
  await pending;
  assert.equal(oldRead.signal.aborted, true);
  assert.equal(receipts.get("A"), receipt);
  assert.deepEqual(draws.filter(Array.isArray), [["replace", receipt.graphics]]);
});

test("Only current authorized raw AOI evidence is published for Assignment previews", async () => {
  const events = [];
  const { overlay, requests } = fixture({ onAoiEvidence: (...args) => events.push(args) });
  const aoi = { rings: [[[0, 0, 8]]], hasZ: true };
  const old = overlay.setPackage("A");
  assert.equal(requests.get("A").includeAoiEvidence, true);
  await overlay.setPackage("A", { receipt: { aoi, graphics: ["new"] } });
  requests.get("A").resolve({ rawAoi: {}, aoi: {}, graphics: ["old"] });
  await old;
  assert.deepEqual(events, [
    ["A", "pending"],
    ["A", "ready", aoi],
  ]);

  const read = overlay.setPackage("A", { reload: true });
  const ordinaryRaw = { rings: [[[0, 0, 9]]], hasZ: true };
  requests.get("A").resolve({ rawAoi: ordinaryRaw, aoi: {}, graphics: ["current"] });
  await read;
  const rejected = overlay.setPackage("A", { reload: true });
  requests.get("A").reject(Object.assign(new Error("Denied"), { status: 403 }));
  await rejected;
  assert.deepEqual(events.slice(2), [
    ["A", "pending"],
    ["A", "ready", ordinaryRaw],
    ["A", "pending"],
    ["A", "unavailable"],
  ]);
  overlay.destroy();
});
