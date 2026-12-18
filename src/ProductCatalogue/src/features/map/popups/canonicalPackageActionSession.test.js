import assert from "node:assert/strict";
import test from "node:test";
import { createCanonicalPackageActionSession } from "./canonicalPackageActionSession.js";

const packageId = "11111111-1111-1111-1111-111111111111";
const productId = "22222222-2222-2222-2222-222222222222";
const candidateId = "33333333-3333-3333-3333-333333333333";
function harness(t, actions = ["Export", "Hold"], status = 202) {
  const detail = {
    packageId,
    packageName: "CELL",
    held: false,
    status: "Idle",
    availableActions: actions,
    products: [
      { productId, datasetName: "CELL", productSpecification: "S-101", currentCandidate: null },
    ],
  };
  const calls = [];
  let current = true;
  let reader;
  const session = createCanonicalPackageActionSession({
    sourceId: "s101",
    datasetName: "CELL",
    identityKey: "identity",
    packageId,
    getMembers: () => [{ productId, datasetName: "CELL" }],
    isCurrent: () => current,
    refreshDetail: async (observation) => {
      calls.push(observation);
      if (reader) return [{ status: "fulfilled", value: await reader(observation) }];
      return [{ status: "fulfilled", value: { success: true, packageDetail: detail } }];
    },
    request: async (path, options) => {
      if (options.method === "GET") return { success: true, status: 200, data: [] };
      calls.push([path, options.method, options.body]);
      return { success: true, status, data: { jobId: candidateId } };
    },
    notify: {},
  });
  t.after(() => session.destroy());
  return {
    session,
    detail,
    calls,
    setReader: (next) => {
      reader = next;
    },
    close: () => {
      current = false;
    },
  };
}
test("canonical package actions use backend eligibility and bodyless package routes", async (t) => {
  const h = harness(t);
  assert.equal(h.session.projection(), null);
  await h.session.refresh();
  assert.equal(h.session.projection().actionEligibility.export, true);
  assert.equal(await h.session.invoke("validate"), false);
  assert.equal(await h.session.invoke("export"), true);
  assert.deepEqual(h.calls.filter(Array.isArray), [["packages/CELL/export", "POST", undefined]]);
  assert.equal(h.calls.at(-1).force, true);
});
test("Acknowledge does not authorize manual delivery decisions", async (t) => {
  const h = harness(t, ["Acknowledge"]);
  h.detail.products[0].currentCandidate = {
    candidateId,
    packageId,
    productId,
    deliveries: [
      {
        deliveryId: "44444444-4444-4444-4444-444444444444",
        candidateId,
        state: "Delivered",
        decision: null,
      },
    ],
  };
  await h.session.refresh();
  assert.equal(h.session.projection().actionEligibility.accept, false);
  h.detail.products[0].currentCandidate.deliveries[0].decision = "Rejected";
  await h.session.refresh();
  assert.equal(h.session.projection().actionEligibility.accept, true);
  h.close();
  assert.equal(await h.session.invoke("accept"), false);
});

for (const [action, operation, method, route, status] of [
  ["Hold", "pause", "PUT", "hold", 204],
  ["Release", "resume", "DELETE", "hold", 204],
  ["Discard", "discard", "PUT", "discard", 204],
  ["Validate", "validate", "POST", "validate", 202],
  ["Publish", "send", "POST", "publish", 202],
  ["CatalogueDataset", "catalogueDataset", "POST", "catalogue", 202],
  ["Acknowledge", "accept", "PUT", "acknowledge", 204],
]) {
  test(`${action} dispatches exactly one bodyless package command`, async (t) => {
    const h = harness(t, [action], status);
    if (action === "Release") h.detail.held = true;
    if (action === "Acknowledge")
      h.detail.products[0].currentCandidate = {
        candidateId,
        packageId,
        productId,
        deliveries: [
          {
            deliveryId: "44444444-4444-4444-4444-444444444444",
            candidateId,
            state: "Delivered",
            decision: "Rejected",
          },
        ],
      };
    await h.session.refresh();
    const first = h.session.invoke(operation);
    assert.equal(await h.session.invoke(operation), false);
    assert.equal(await first, true);
    assert.deepEqual(h.calls.filter(Array.isArray), [
      [`packages/CELL/${route}`, method, undefined],
    ]);
  });
}

test("changed backend eligibility or identity prevents dispatch", async (t) => {
  const h = harness(t);
  await h.session.refresh();
  h.detail.availableActions = [];
  assert.equal(await h.session.invoke("export"), false);
  assert.deepEqual(h.calls.filter(Array.isArray), []);
  h.detail.products[0].productId = candidateId;
  assert.equal(await h.session.refresh(), false);
  assert.equal(h.session.projection(), null);
});

for (const source of ["manual", "auto"]) {
  test(`${source} map refresh restores only newly verified package actions`, async (t) => {
    const { createDataSourceRefreshCoordinator } =
      await import("../../dataSources/services/dataSourceRefreshCoordinator.js");
    const { createSourceStatusRefreshCoordinator } =
      await import("../../dataSources/services/sourceStatusRefreshCoordinator.js");
    const h = harness(t);
    const reads = [];
    let release;
    const gate = new Promise((resolve) => {
      release = resolve;
    });
    const controller = {
      getState: () => ({ enabled: true, requestedEnabled: true, loading: false }),
      refreshActive() {
        h.session.sourcePublished();
        h.session.sourcePublished();
        return { success: true };
      },
      refreshProductStatus() {
        reads.push(source);
        return { success: true, packageDetail: h.detail };
      },
    };
    const global = createDataSourceRefreshCoordinator({
      dataSourceController: controller,
      compatibilityRefreshService: { refresh: () => gate },
    });
    const coordinator = createSourceStatusRefreshCoordinator({
      dataSourceController: controller,
      isGlobalRefreshInProgress: global.isRefreshInProgress,
      getRefreshCompletion: global.getRefreshCompletion,
    });
    t.after(() => coordinator.destroy());
    await h.session.refresh();
    assert.equal(h.session.projection().actionEligibility.export, true);
    h.setReader(coordinator.request);
    const running = global.refresh({ source });
    await new Promise((resolve) => setImmediate(resolve));
    assert.equal(h.session.projection(), null);
    assert.deepEqual(reads, []);
    h.detail.availableActions = ["Validate"];
    release({ success: true });
    await running;
    await new Promise((resolve) => setImmediate(resolve));
    assert.deepEqual(reads, [source]);
    assert.equal(h.session.projection().actionEligibility.validate, true);
    assert.equal(h.session.projection().actionEligibility.export, false);
    assert.equal(h.calls.some(Array.isArray), false);
  });
}

test("closing the popup retires a deferred map refresh without another request", async (t) => {
  const h = harness(t);
  await h.session.refresh();
  let finish;
  const completion = new Promise((resolve) => {
    finish = resolve;
  });
  h.setReader(() => ({ success: false, reason: "refresh-in-progress", completion }));
  assert.equal(await h.session.invoke("export"), false);
  assert.equal(h.calls.some(Array.isArray), false);
  const count = h.calls.length;
  h.close();
  finish();
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(h.calls.length, count);
  assert.equal(h.session.projection(), null);
});
