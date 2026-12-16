import assert from "node:assert/strict";
import test from "node:test";
import { createPackageActionSession, isPackageDemoEnabled } from "./packageActionSession.js";
import { createPopupWorkflowActions } from "./popupWorkflowActions.js";

const packageId = "71ccb411-30f7-4b58-bb85-4af5f6c9872e";
const deliveryId = "f2fa2ec0-3fe9-4dae-b2d4-bc9c44d518bd";
const base = "products/PRIMARY";
const holdPath = `${base}/hold?productSpecification=S-101`;
const discardPath = `${base}/discard?productSpecification=S-101`;
const validatePath = "datasets/PRIMARY/validations?productSpecification=S-101";

function fixture({ packageFields, actions, availableActions = ["Pause", "Discard"] }) {
  return {
    Data: {
      Package: {
        PackageId: packageId,
        SourceDatasetName: "PRIMARY",
        S101: { DatasetName: "PRIMARY" },
        S57: { DatasetName: "SECONDARY" },
        Status: 2,
        ...packageFields,
      },
      ActionSnapshot: "observed-package",
      AvailableActions: availableActions,
      PackageControl: {
        PackageId: packageId,
        Paused: false,
        ControlVersion: 0,
        RejectedDeliveryIds: [],
        ...actions,
      },
    },
  };
}

function harness({
  snapshot = fixture({}),
  onDiscardSucceeded,
  onAcknowledgeSucceeded,
  respond,
  demoEnabled,
  memberNames = { s101: "PRIMARY", s57: "SECONDARY" },
} = {}) {
  const calls = [];
  const notices = [];
  const session = createPackageActionSession({
    sourceName: "PRIMARY",
    identityKey: "identity",
    memberNames,
    demoEnabled,
    onDiscardSucceeded,
    onAcknowledgeSucceeded,

    request: async (path, options) => {
      if (
        path.includes("/publications") ||
        path.includes("/validations") ||
        path.startsWith("catalogue/")
      )
        assert.equal(options.headers["X-Action-Snapshot"], "observed-package");
      const body = options.body && JSON.parse(options.body);
      calls.push({ path, method: options.method, body });
      if (respond) {
        const response = await respond(path, options);
        if (response) return response;
      }
      if (path === `${base}/status`) return { success: true, data: snapshot };
      if (path === holdPath) {
        const paused = options.method === "PUT";
        Object.assign(snapshot.Data.PackageControl, {
          Paused: paused,
          ControlVersion: snapshot.Data.PackageControl.ControlVersion + 1,
        });
        snapshot.Data.AvailableActions = [paused ? "Resume" : "Pause", "Discard"];
        return { success: true, status: 204 };
      }
      if (path === discardPath) return { success: true, status: 204 };
      throw new Error(`Unexpected request ${path}`);
    },
    notify: Object.fromEntries(
      ["success", "error", "info", "warning"].map((kind) => [
        kind,
        (...args) => notices.push([kind, ...args]),
      ])
    ),
  });
  return { session, calls, notices };
}

test("development demo configuration cannot grant send permission", async () => {
  assert.equal(isPackageDemoEnabled({ DEV: true, VITE_PACKAGE_DEMO_ENABLED: "true" }), true);
  assert.equal(isPackageDemoEnabled({ DEV: false, VITE_PACKAGE_DEMO_ENABLED: "true" }), false);
  const h = harness({ demoEnabled: true });
  await h.session.start();
  assert.equal(await h.session.invoke("send"), false);
  assert.equal(h.session.projection().actionEligibility.pause, true);
  assert.equal(h.session.projection().actionEligibility.discard, true);
  assert.equal(h.calls.length, 1);
  h.session.destroy();
});

test("Hold and release use the same name-based resource without request bodies", async () => {
  const h = harness();
  await h.session.start();
  assert.equal(h.calls[0].path, `${base}/status`);
  assert.equal(await h.session.invoke("pause"), true);
  assert.equal(h.session.projection().paused, true);
  assert.equal(await h.session.invoke("resume"), true);
  assert.equal(h.session.projection().paused, false);
  assert.deepEqual(
    h.calls.filter(({ method }) => method !== "GET"),
    [
      {
        path: holdPath,
        method: "PUT",
        body: undefined,
      },
      {
        path: holdPath,
        method: "DELETE",
        body: undefined,
      },
    ]
  );
  h.session.destroy();
});

test("contradictory status owners cannot authorize an action", async () => {
  for (const snapshot of [
    fixture({ packageFields: { SourceDatasetName: "OTHER" } }),
    fixture({ packageFields: { S57: { DatasetName: "OTHER" } } }),
    fixture({ actions: { PackageId: deliveryId } }),
  ]) {
    const h = harness({ snapshot });
    await h.session.start();
    assert.equal(h.session.projection(), null);
    assert.equal(await h.session.invoke("pause"), false);
    assert.equal(h.calls.length, 1);
    h.session.destroy();
  }
});

test("Discard waits for the server transaction and refreshes the popup before success", async () => {
  const order = [];
  const h = harness({
    respond: (path) => {
      if (path === discardPath) order.push("mutation");
    },
    onDiscardSucceeded: async () => {
      order.push("refresh");
      return false;
    },
  });
  await h.session.start();
  assert.equal(await h.session.invoke("discard"), true);
  assert.deepEqual(order, ["mutation", "refresh"]);
  assert.deepEqual(
    h.notices.map(([level]) => level),
    ["success", "warning"]
  );
  assert.deepEqual(h.calls[1], {
    path: discardPath,
    method: "PUT",
    body: undefined,
  });
  assert.equal(h.session.projection(), null);
  h.session.destroy();
});

test("a stale pre-pause read cannot restore pre-pause eligibility", async () => {
  let reads = 0;
  let finishOldRead;
  const h = harness({
    respond: (path) => {
      if (path.endsWith("/status") && ++reads === 2)
        return new Promise((resolve) => {
          finishOldRead = resolve;
        });
    },
  });
  await h.session.start();
  const old = h.session.refresh();
  assert.equal(await h.session.invoke("pause"), false);
  assert.equal(await h.session.refresh(), true);
  finishOldRead({ success: true, data: fixture({}) });
  assert.equal(await old, false);
  assert.equal(h.session.projection().paused, false);
  h.session.destroy();
});

test("publication pins the package and verifies job type, source and completion", async () => {
  const snapshot = fixture({ availableActions: ["Publish"] });
  const h = harness({
    snapshot,
    respond: (path) => {
      if (path.startsWith("jobs?")) return { success: true, status: 200, data: [] };
      if (path === "datasets/PRIMARY/publications?productSpecification=S-101")
        return {
          success: true,
          status: 202,
          data: {
            jobId: "71ccb411-30f7-4b58-bb85-4af5f6c9872a",
            packageId,
            packageName: "PRIMARY",
          },
        };
      if (path === "jobs/71ccb411-30f7-4b58-bb85-4af5f6c9872a") {
        snapshot.Data.AvailableActions = [];
        return {
          success: true,
          status: 200,
          data: {
            JobId: "71ccb411-30f7-4b58-bb85-4af5f6c9872a",
            OperationId: deliveryId,
            State: "Succeeded",
            JobType: "PublishDataset",
            PackageName: "PRIMARY",
            PackageId: packageId,
          },
        };
      }
    },
  });
  await h.session.start();
  assert.equal(await h.session.invoke("send"), true);
  assert.deepEqual(
    h.calls.find((call) => call.method === "POST"),
    {
      path: "datasets/PRIMARY/publications?productSpecification=S-101",
      method: "POST",
      body: { packageId },
    }
  );
  await new Promise((resolve) => setImmediate(resolve));
  assert.ok(h.calls.some(({ path }) => path === "jobs/71ccb411-30f7-4b58-bb85-4af5f6c9872a"));
  assert.equal(h.session.projection().actionEligibility.send, false);
  h.session.destroy();
});

test("a hold, non-ready package or unknown status blocks publication", async () => {
  for (const snapshot of [
    fixture({ actions: { Paused: true }, availableActions: [] }),
    ...[0, 3, 4, 5, undefined].map((Status) =>
      fixture({ packageFields: { Status }, availableActions: [] })
    ),
  ]) {
    const h = harness({ snapshot });
    await h.session.start();
    assert.equal(await h.session.invoke("send"), false);
    assert.equal(h.calls.length, 1);
    h.session.destroy();
  }
});

test("Accept retires only the exact rejected delivery and package", async () => {
  let retired = 0;
  const h = harness({
    snapshot: fixture({
      packageFields: { Status: 4 },
      availableActions: ["Acknowledge"],
      actions: { RejectedDeliveryIds: [deliveryId] },
    }),
    onAcknowledgeSucceeded: () => {
      retired++;
    },
  });
  await h.session.start();
  assert.equal(h.session.projection().primaryAction, "accept");
  assert.equal(await h.session.invoke("accept"), true);
  assert.deepEqual(h.calls[1], {
    path: discardPath,
    method: "PUT",
    body: { rejectedDeliveryIds: [deliveryId] },
  });
  assert.equal(retired, 1);
  assert.equal(await h.session.invoke("accept"), false);
  h.session.destroy();
});

test("Accept stays unavailable without a bounded list of rejected delivery IDs", async () => {
  for (const RejectedDeliveryIds of [undefined, [], [1], [deliveryId, deliveryId, deliveryId]]) {
    const h = harness({
      snapshot: fixture({
        packageFields: { Status: 4 },
        availableActions: ["Acknowledge"],
        actions: { RejectedDeliveryIds },
      }),
    });
    await h.session.start();
    assert.equal(await h.session.invoke("accept"), false);
    assert.equal(h.calls.length, 1);
    h.session.destroy();
  }
});

test("a conflicting or late rejection write cannot retire another selection", async () => {
  let finish;
  let retired = 0;
  const h = harness({
    snapshot: fixture({
      packageFields: { Status: 4 },
      availableActions: ["Acknowledge"],
      actions: { RejectedDeliveryIds: [deliveryId] },
    }),
    respond: (path) =>
      path === discardPath
        ? new Promise((resolve) => {
            finish = resolve;
          })
        : undefined,
    onAcknowledgeSucceeded: () => {
      retired++;
    },
  });
  await h.session.start();
  const action = h.session.invoke("accept");
  h.session.destroy();
  finish({ success: true, status: 204 });
  assert.equal(await action, false);
  assert.equal(retired, 0);
  assert.equal(h.notices.length, 0);
});

test("ENC member hold and release are ignored even if a stale server advertises them", async () => {
  const h = harness({
    snapshot: fixture({
      packageFields: {
        S101: { DatasetName: "PRIMARY", AvailableActions: ["Hold"] },
        S57: { DatasetName: "SECONDARY", AvailableActions: ["Release"] },
      },
    }),
  });
  await h.session.start();
  assert.equal(h.session.projection().actionEligibility.pause, true);
  assert.equal(await h.session.invoke("s101:Hold"), false);
  assert.equal(await h.session.invoke("s57:Release"), false);
  assert.equal(h.calls.length, 1);
  assert.equal(await h.session.invoke("pause"), true);
  assert.equal(h.calls[1].path, holdPath);
  h.session.destroy();
});

test("package action bar renders one package-wide pause or resume and no member controls", () => {
  for (const paused of [false, true]) {
    const controls = createPopupWorkflowActions({
      subject: "package",
      paused,
      datasetActions: [{ operation: "s101:Hold", action: "Hold", specification: "S-101" }],
    });
    assert.deepEqual(
      controls.map(({ operation }) => operation),
      [paused ? "resume" : "pause", "discard", "send"]
    );
  }
});

test("publication count reflects only the outstanding API-selected member", async () => {
  const h = harness({
    snapshot: fixture({
      availableActions: ["Publish"],
      actions: { PublicationDatasetNames: ["SECONDARY"] },
    }),
  });
  await h.session.start();
  const state = h.session.projection();
  assert.equal(state.actionEligibility.send, true);
  assert.deepEqual(state.eligibleMembers, [{ key: "s57", datasetName: "SECONDARY" }]);
  h.session.destroy();
});

test("cataloguing uses the canonical source with no request body", async () => {
  const h = harness({
    memberNames: { s101: "PRIMARY" },
    snapshot: fixture({
      packageFields: { S57: null },
      availableActions: ["CatalogueDataset"],
      actions: { PublicationDatasetNames: [] },
    }),
    respond: (path) =>
      path === "catalogue/PRIMARY?productSpecification=S-101"
        ? { success: true, status: 202, data: { jobId: deliveryId } }
        : undefined,
  });
  await h.session.start();
  assert.equal(h.session.projection().primaryAction, "catalogueDataset");
  assert.equal(h.session.projection().actionEligibility.send, false);
  assert.equal(await h.session.invoke("catalogueDataset"), true);
  assert.deepEqual(h.calls[1], {
    path: "catalogue/PRIMARY?productSpecification=S-101",
    method: "POST",
    body: undefined,
  });
  h.session.destroy();
});

test("an already catalogued package succeeds without another job", async () => {
  const h = harness({
    memberNames: { s101: "PRIMARY" },
    snapshot: fixture({
      packageFields: { S57: null },
      availableActions: ["CatalogueDataset"],
      actions: { PublicationDatasetNames: [] },
    }),
    respond: (path) =>
      path === "catalogue/PRIMARY?productSpecification=S-101"
        ? { success: true, status: 204 }
        : undefined,
  });
  await h.session.start();
  assert.equal(await h.session.invoke("catalogueDataset"), true);
  assert.equal(h.calls.filter((call) => call.method === "POST").length, 1);
  h.session.destroy();
});

test("validation recovery queues the exact single-member package without publication", async () => {
  const h = harness({
    memberNames: { s101: "PRIMARY" },
    snapshot: fixture({
      packageFields: { S57: null },
      availableActions: ["Validate"],
      actions: { PublicationDatasetNames: [] },
    }),
    respond: (path) =>
      path === validatePath
        ? { success: true, status: 202, data: { jobId: deliveryId } }
        : undefined,
  });
  await h.session.start();
  assert.equal(h.session.projection().primaryAction, "validate");
  assert.equal(h.session.projection().actionEligibility.send, false);
  assert.equal(await h.session.invoke("validate"), true);
  assert.deepEqual(h.calls[1], {
    path: validatePath,
    method: "POST",
    body: undefined,
  });
  h.session.destroy();
});

test("snapshot retry uses the canonical S-101 export command", async () => {
  const path = "datasets/PRIMARY/exports?productSpecification=S-101";
  const h = harness({
    snapshot: fixture({ availableActions: ["Export"], actions: { PublicationDatasetNames: [] } }),
    respond: (url) =>
      url === path ? { success: true, status: 202, data: { jobId: deliveryId } } : undefined,
  });
  await h.session.start();
  assert.equal(h.session.projection().primaryAction, "export");
  assert.equal(await h.session.invoke("export"), true);
  assert.deepEqual(h.calls[1], { path, method: "POST", body: undefined });
  h.session.destroy();
});
