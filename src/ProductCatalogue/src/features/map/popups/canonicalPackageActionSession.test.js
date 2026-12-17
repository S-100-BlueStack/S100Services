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
  const session = createCanonicalPackageActionSession({
    sourceId: "s101",
    datasetName: "CELL",
    identityKey: "identity",
    packageId,
    getMembers: () => [{ productId, datasetName: "CELL" }],
    isCurrent: () => current,
    refreshDetail: async (observation) => {
      calls.push(observation);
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
