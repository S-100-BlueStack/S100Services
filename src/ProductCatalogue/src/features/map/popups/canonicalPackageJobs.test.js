import assert from "node:assert/strict";
import test from "node:test";
import { createCanonicalPackageActionSession } from "./canonicalPackageActionSession.js";
import { canonicalSchedulerRecord } from "../../products/domain/schedulerJob.js";

const id = (n) => `00000000-0000-0000-0000-${String(n).padStart(12, "0")}`;
const packageId = id(1);
const name = "PRIMARY";
const listPath = "jobs?active=true&packageName=PRIMARY";
const job = (n, fields = {}) => ({
  jobId: id(n),
  operationId: id(n + 1000),
  jobType: "ExportDataset",
  state: "Pending",
  packageName: name,
  packageId,
  datasetName: name,
  candidateId: null,
  productSpecification: null,
  createdAtUtc: "2026-12-17T10:00:00Z",
  availableAtUtc: "2026-12-17T10:00:00Z",
  finishedAtUtc: null,
  attempt: 0,
  maxAttempts: 3,
  cancellationRequested: false,
  lastFailure: null,
  longPending: false,
  leaseExpired: false,
  deliveries: [],
  ...fields,
});
const settle = () => new Promise((resolve) => setImmediate(resolve));
const ok = (data) => ({ success: true, status: 200, data });

function setup(t, action = "Export") {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const doc = new EventTarget();
  doc.hidden = false;
  const previous = globalThis.document;
  globalThis.document = doc;
  const detail = {
    packageId,
    packageName: name,
    held: false,
    status: "Idle",
    availableActions: [action],
    products: [
      {
        productId: id(2),
        datasetName: name,
        productSpecification: "S-101",
        currentCandidate: null,
      },
      {
        productId: id(3),
        datasetName: "SECONDARY",
        productSpecification: "S-57",
        currentCandidate: null,
      },
    ],
  };
  const h = {
    detail,
    doc,
    reads: [],
    commands: [],
    detailReads: [],
    active: [],
    exact: new Map(),
    receipt: id(10),
    current: true,
    onDetail: null,
    onCommand: null,
    onRead: null,
    setCandidate(index, n) {
      const member = detail.products[index];
      member.currentCandidate = {
        candidateId: id(n),
        productId: member.productId,
        packageId,
        status: "Exported",
        deliveries: [],
      };
    },
  };
  const session = createCanonicalPackageActionSession({
    sourceId: "source",
    datasetName: name,
    identityKey: "identity",
    packageId,
    getMembers: () => detail.products,
    isCurrent: () => h.current,
    onChange: () => {},
    refreshDetail: async (observation) => {
      h.detailReads.push(observation);
      const data = (await h.onDetail?.()) ?? structuredClone(detail);
      return [{ status: "fulfilled", value: { success: true, packageDetail: data } }];
    },
    request: async (path, options) => {
      if (options.method !== "GET") {
        h.commands.push(path);
        h.onCommand?.();
        return { success: true, status: 202, data: { jobId: h.receipt } };
      }
      h.reads.push({ path, signal: options.signal });
      const response = await h.onRead?.(path);
      if (response) return response;
      if (path === listPath) return ok(h.active);
      const row = h.exact.get(path.split("/").at(-1));
      return row ? ok(row) : { success: false, status: 404 };
    },
    notify: {},
  });
  h.session = session;
  h.open = async () => {
    assert.equal(await session.refresh(), true);
    await settle();
  };
  h.tick = async (ms = 15_000) => {
    t.mock.timers.tick(ms);
    await settle();
  };
  t.after(() => {
    session.destroy();
    globalThis.document = previous;
  });
  return h;
}

test("canonical wire records distinguish package and candidate identities without legacy fields", () => {
  for (const jobType of ["ExportDataset", "PublishDataset", "CatalogueDataset"]) {
    const row = canonicalSchedulerRecord(job(10, { jobType }));
    assert.equal(row.candidateId, null);
    assert.equal(row.datasetName, name);
  }
  const member = job(11, {
    jobType: "ValidateDataset",
    candidateId: id(20),
    productSpecification: "S-101",
  });
  assert.equal(canonicalSchedulerRecord(member).candidateId, id(20));
  assert.equal(canonicalSchedulerRecord({ ...member, candidateId: null }), null);
  assert.equal(canonicalSchedulerRecord({ ...member, revisionId: id(21) }), null);
  assert.equal(canonicalSchedulerRecord({ ...member, state: "Superseded" }), null);
  assert.equal(canonicalSchedulerRecord({ ...job(10), datasetName: null }), null);
});

for (const [action, operation, jobType] of [
  ["Export", "export", "ExportDataset"],
  ["Validate", "validate", "ValidateDataset"],
  ["Publish", "send", "PublishDataset"],
  ["CatalogueDataset", "catalogueDataset", "CatalogueDataset"],
]) {
  test(`${action} observes a short exact-ID job and refreshes authority after terminal evidence`, async (t) => {
    const h = setup(t, action);
    h.setCandidate(0, 20);
    const fields =
      action === "Validate" ? { candidateId: id(20), productSpecification: "S-101" } : {};
    h.exact.set(h.receipt, job(10, { jobType, state: "Succeeded", ...fields }));
    h.onCommand = () => {
      h.detail.availableActions = ["Hold"];
    };
    await h.open();
    assert.equal(await h.session.invoke(operation), true);
    await settle();
    assert.equal(h.commands.length, 1);
    assert.equal(h.reads.filter(({ path }) => path === `jobs/${h.receipt}`).length, 1);
    assert.equal(h.session.jobIssue(), "");
    assert.equal(h.session.projection().actionEligibility.pause, true);
    const count = h.detailReads.length;
    await h.tick();
    assert.equal(h.detailReads.length, count);
    assert.equal(h.reads.filter(({ path }) => path === `jobs/${h.receipt}`).length, 1);
  });
}

test("snapshot completion discovers both new candidates and later automatic catalogue", async (t) => {
  const h = setup(t);
  const parent = job(10);
  h.onCommand = () => {
    h.exact.set(h.receipt, parent);
    h.active = [parent];
    h.detail.availableActions = [];
  };
  await h.open();
  await h.session.invoke("export");
  await settle();
  h.setCandidate(0, 20);
  h.setCandidate(1, 21);
  const first = job(11, { candidateId: id(20), productSpecification: "S-101" });
  const second = job(12, {
    candidateId: id(21),
    datasetName: "SECONDARY",
    productSpecification: "S-57",
    longPending: true,
    capabilityObservation: "NotRecentlyObserved",
  });
  h.active = [first, second];
  h.exact.set(parent.jobId, { ...parent, state: "Succeeded" });
  await h.tick();
  assert.equal(h.session.jobIssue(), "S-57 Export waiting 5+ min");
  const count = h.detailReads.length;
  await h.tick();
  assert.equal(h.detailReads.length, count);
  h.exact.set(first.jobId, { ...first, state: "Succeeded" });
  h.exact.set(second.jobId, { ...second, state: "Succeeded" });
  h.active = [job(13, { jobType: "CatalogueDataset", state: "Running", leaseExpired: true })];
  await h.tick();
  assert.equal(h.session.jobIssue(), "Catalogue update: execution lease expired");
  assert.ok(h.detailReads.length > count);
});

test("wrong package, candidate and admitted job type do not publish their warning", async (t) => {
  const h = setup(t);
  h.setCandidate(0, 20);
  h.active = [job(11, { packageId: id(99), longPending: true })];
  await h.open();
  assert.equal(h.session.jobIssue(), "Job status unavailable");
  h.active = [job(12, { candidateId: id(99), productSpecification: "S-101", longPending: true })];
  await h.tick(30_000);
  assert.equal(h.session.jobIssue(), "Job status unavailable");
  h.active = [];
  h.exact.set(h.receipt, job(10, { jobType: "PublishDataset", state: "Failed" }));
  await h.session.invoke("export");
  await settle();
  assert.equal(h.session.jobIssue(), "Job status unavailable");
});

test("terminal evidence waits for old detail and forces a later read", async (t) => {
  const h = setup(t);
  h.active = [job(10)];
  await h.open();
  const deferred = Promise.withResolvers();
  let first = true;
  h.onDetail = () => {
    if (!first) return undefined;
    first = false;
    return deferred.promise;
  };
  const old = h.session.refresh();
  h.active = [];
  h.exact.set(id(10), job(10, { state: "Failed", lastFailure: "ResultRejected" }));
  const count = h.detailReads.length;
  await h.tick();
  assert.equal(h.detailReads.length, count);
  h.detail.availableActions = ["Hold"];
  deferred.resolve({ ...h.detail, availableActions: ["Export"] });
  await old;
  await settle();
  assert.equal(h.detailReads.length, count + 1);
  assert.equal(h.detailReads.at(-1).force, true);
  assert.equal(h.session.projection().actionEligibility.pause, true);
  assert.equal(h.session.jobIssue(), "Export failed: result rejected by API");
});

test("hidden tabs pause reads and closing aborts an in-flight job read", async (t) => {
  const h = setup(t);
  await h.open();
  assert.equal(h.reads.length, 1);
  h.doc.hidden = true;
  await h.tick(60_000);
  assert.equal(h.reads.length, 1);
  const deferred = Promise.withResolvers();
  h.onRead = () => deferred.promise;
  h.doc.hidden = false;
  h.doc.dispatchEvent(new Event("visibilitychange"));
  await settle();
  assert.equal(h.reads.length, 2);
  h.current = false;
  h.session.destroy();
  assert.equal(h.reads.at(-1).signal.aborted, true);
  const count = h.detailReads.length;
  deferred.resolve(ok([job(10, { longPending: true })]));
  await settle();
  await h.tick(60_000);
  assert.equal(h.detailReads.length, count);
  assert.equal(h.reads.length, 2);
  assert.equal(h.session.jobIssue(), "");
});

test("failed terminal reconciliation retries without losing the exact job", async (t) => {
  const h = setup(t);
  h.active = [job(10)];
  await h.open();
  h.active = [];
  h.exact.set(id(10), job(10, { state: "Cancelled" }));
  h.onDetail = () => {
    throw new Error("detail unavailable");
  };
  await h.tick();
  assert.equal(h.session.jobIssue(), "Job status unavailable");
  assert.equal(h.session.projection(), null);
  h.onDetail = null;
  await h.tick(30_000);
  assert.equal(h.session.jobIssue(), "Export cancelled");
  assert.ok(h.session.projection());
  assert.equal(h.reads.filter(({ path }) => path === `jobs/${id(10)}`).length, 2);
});

test("active result accepts the current backend bound of 250 and rejects duplicate rows", async (t) => {
  const h = setup(t);
  h.active = Array.from({ length: 250 }, (_, index) => job(index + 10));
  await h.open();
  assert.equal(h.session.jobIssue(), "");
  h.active[249] = h.active[0];
  await h.tick();
  assert.equal(h.session.jobIssue(), "Job status unavailable");
});

test("admission Pending shares the command detail refresh and unchanged polls are lightweight", async (t) => {
  const h = setup(t);
  const pending = job(10);
  h.onCommand = () => {
    h.exact.set(h.receipt, pending);
    h.active = [pending];
    h.detail.availableActions = [];
  };
  await h.open();
  await h.session.invoke("export");
  await settle();
  assert.equal(h.detailReads.length, 3);
  assert.equal(h.reads.filter(({ path }) => path === `jobs/${h.receipt}`).length, 1);
  const count = h.reads.length;
  await h.tick();
  assert.equal(h.reads.length, count + 1);
  assert.equal(h.reads.at(-1).path, listPath);
  assert.equal(h.detailReads.length, 3);
});

test("in-flight discovery is serialized with exact admission and never publishes stale results", async (t) => {
  const h = setup(t);
  const deferred = Promise.withResolvers();
  await h.open();
  h.onRead = (path) => (path === listPath ? deferred.promise : undefined);
  await h.tick();
  const count = h.reads.length;
  h.exact.set(h.receipt, job(10, { state: "Succeeded" }));
  await h.session.invoke("export");
  await h.tick(60_000);
  assert.equal(h.reads.length, count);
  h.onRead = null;
  deferred.resolve(ok([job(11, { longPending: true })]));
  await settle();
  assert.equal(h.session.jobIssue(), "");
  assert.equal(h.reads.filter(({ path }) => path === `jobs/${h.receipt}`).length, 1);
});

test("first discovered job remains tracked when its detail reconciliation fails", async (t) => {
  const h = setup(t);
  await h.open();
  const discovered = job(11, { state: "Running" });
  h.active = [discovered];
  h.onDetail = () => {
    throw new Error("detail unavailable");
  };
  await h.tick();
  assert.equal(h.session.jobIssue(), "Job status unavailable");
  assert.equal(h.session.projection(), null);

  h.active = [];
  h.exact.set(discovered.jobId, { ...discovered, state: "Failed" });
  h.onDetail = null;
  await h.tick(30_000);
  assert.equal(h.reads.filter(({ path }) => path === `jobs/${discovered.jobId}`).length, 1);
  assert.equal(h.session.jobIssue(), "Export failed");
  assert.ok(h.session.projection());
  const count = h.detailReads.length;
  await h.tick();
  assert.equal(h.detailReads.length, count);
});

test("discovery retains immutable identity across failed detail, not a conflicting terminal row", async (t) => {
  const h = setup(t);
  h.setCandidate(1, 21);
  const discovered = job(12, {
    datasetName: "SECONDARY",
    productSpecification: "S-57",
    candidateId: id(21),
    state: "Running",
  });
  await h.open();
  h.active = [discovered];
  h.onDetail = () => {
    throw new Error("detail unavailable");
  };
  await h.tick();
  h.active = [];
  h.onDetail = null;
  h.exact.set(discovered.jobId, { ...discovered, operationId: id(999), state: "Failed" });
  await h.tick(30_000);
  assert.equal(h.session.jobIssue(), "Job status unavailable");
  h.exact.set(discovered.jobId, { ...discovered, state: "Cancelled" });
  await h.tick(60_000);
  assert.equal(h.session.jobIssue(), "S-57 Export cancelled");
});

test("job progress is current, member-specific, independent of warnings and never stale", async (t) => {
  const h = setup(t);
  h.setCandidate(0, 20);
  h.setCandidate(1, 21);
  const primary = job(11, {
    candidateId: id(20),
    productSpecification: "S-101",
  });
  const secondary = job(12, {
    datasetName: "SECONDARY",
    candidateId: id(21),
    productSpecification: "S-57",
    state: "Running",
    leaseExpired: true,
  });
  h.active = [primary, secondary];
  await h.open();
  assert.equal(h.session.jobProgress(), "S-101 Export queued · S-57 Export in progress");
  assert.equal(h.session.jobIssue(), "S-57 Export: execution lease expired");
  const count = h.detailReads.length;
  await h.tick();
  assert.equal(h.detailReads.length, count);
  h.onRead = () => ({ success: false, status: 503 });
  await h.tick();
  assert.equal(h.session.jobProgress(), "");
  assert.equal(h.session.jobIssue(), "Job status unavailable");
  h.onRead = null;
  await h.tick(30_000);
  assert.equal(h.session.jobProgress(), "S-101 Export queued · S-57 Export in progress");
  h.session.destroy();
  assert.equal(h.session.jobProgress(), "");
});

test("unreconciled foreign member never publishes terminal failure", async (t) => {
  const h = setup(t);
  await h.open();
  const foreign = job(11, {
    candidateId: id(99),
    productSpecification: "S-101",
  });
  h.active = [foreign];
  h.onDetail = () => {
    throw new Error("detail unavailable");
  };
  await h.tick();
  h.active = [];
  h.exact.set(foreign.jobId, { ...foreign, state: "Failed" });
  h.onDetail = null;
  await h.tick(30_000);
  assert.equal(h.session.jobIssue(), "Job status unavailable");
  assert.equal(h.session.jobProgress(), "");
  assert.equal(h.reads.filter(({ path }) => path === `jobs/${foreign.jobId}`).length, 1);
});

test("full active discovery can replace a terminal job without exceeding the tracked bound", async (t) => {
  const h = setup(t);
  h.active = Array.from({ length: 250 }, (_, index) => job(index + 10));
  await h.open();
  const retired = h.active.shift();
  h.active.push(job(260, { state: "Running" }));
  h.exact.set(retired.jobId, { ...retired, state: "Succeeded" });
  await h.tick();
  assert.equal(h.session.jobIssue(), "");
  assert.match(h.session.jobProgress(), /Export in progress/);
  const count = h.detailReads.length;
  await h.tick();
  assert.equal(h.detailReads.length, count);
});
