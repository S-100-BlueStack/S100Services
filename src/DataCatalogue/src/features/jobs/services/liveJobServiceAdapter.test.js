import test from "node:test";
import assert from "node:assert/strict";
import { createLiveJobServiceAdapter } from "./liveJobServiceAdapter.js";
import { createScopedJobStatusAdapter } from "../mock/scopedJobStatusAdapter.js";
import { scopedJobId } from "../domain/scopedJobId.js";
import { createJobService } from "./jobService.js";
import { createJobStore } from "../state/jobStore.js";
import { createJobLayerFeatureData } from "../../map/layers/jobLayerFeatureData.js";

const scope = (pipelineId = "p", workspaceId = "w") => ({
  pipelineId,
  workspaceId,
  pipelineName: pipelineId,
  name: workspaceId,
});
const OPEN_STATUS = {
  status: "todo",
  revision: "A".repeat(64),
  updatedAtUtc: null,
  updatedBy: null,
  qc: { status: "notReady", updatedAtUtc: null, updatedBy: null, rejection: null },
};
const DONE_STATUS = {
  status: "done",
  revision: "B".repeat(64),
  updatedAtUtc: "2026-12-09T10:00:00Z",
  updatedBy: "PROD\\B123456",
  qc: { status: "pending", updatedAtUtc: null, updatedBy: null, rejection: null },
};
const member = (packageId, shortId, jobStatus = OPEN_STATUS) => ({ packageId, shortId, jobStatus });
const memberPage = (items) => ({ items, page: 0, pageSize: 200, total: items.length });
function fixture() {
  return {
    async workspacePackages() {
      return memberPage([member("pkg", "NM1000")]);
    },
    async packageMetadataBatch(packageIds) {
      return {
        items: packageIds.map((id) => ({
          id,
          packageId: id,
          name: "NM1000",
          title: "Notice",
          severity: "0",
          geometryRef: { featureClass: "AOI", globalId: "global" },
        })),
        missingPackageIds: [],
      };
    },
    async package(id) {
      return {
        id,
        packageId: id,
        name: "NM1000",
        title: "Notice",
        severity: "0",
        geometryRef: { featureClass: "AOI", globalId: "global" },
      };
    },
  };
}
function deferred() {
  let resolve;
  const promise = new Promise((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

test("mock statuses are isolated by all three identities and reset without backend writes", () => {
  const statuses = createScopedJobStatusAdapter();
  const context = { packageId: "pkg", pipelineId: "p", workspaceId: "w" };
  statuses.set(context, "done");
  assert.equal(statuses.get(context), "done");
  assert.equal(statuses.get({ ...context, pipelineId: "other" }), "todo");
  assert.equal(statuses.get({ ...context, workspaceId: "other" }), "todo");
  assert.equal(statuses.get({ ...context, packageId: "other" }), "todo");
  assert.notEqual(
    scopedJobId({ ...context, packageId: 'a","b' }),
    scopedJobId({ ...context, pipelineId: 'a","b' })
  );
  assert.throws(() => statuses.set(context, "owned"));
  statuses.reset();
  assert.equal(statuses.get(context), "todo");
});

test("Workspace-backed Jobs retain context, expose exact Severity and never fabricate AOIs or follow-ups", async () => {
  const adapter = createLiveJobServiceAdapter({ catalogue: fixture() });
  await assert.rejects(adapter.loadJobs(), /Workspace catalogue has not loaded/);
  adapter.setScope(scope());
  const { jobs } = await adapter.loadJobs();
  assert.equal(jobs[0].packageId, "pkg");
  assert.equal(jobs[0].shortId, "NM1000");
  assert.equal(jobs[0].packageTitle, "Notice");
  assert.equal(jobs[0].pipelineId, "p");
  assert.equal(jobs[0].workspaceId, "w");
  assert.equal(jobs[0].severity, "0");
  assert.equal(jobs[0].priority, null);
  assert.equal(jobs[0].geometry, null);
  assert.deepEqual(createJobLayerFeatureData(jobs), { pointFeatures: [], polygonFeatures: [] });
  assert.deepEqual(jobs[0].jobStatus, OPEN_STATUS);
  assert.equal(jobs[0].status, "todo");
});

test("all member pages are hydrated once and sorted by exact Severity", async () => {
  const catalogue = fixture();
  const requests = [];
  catalogue.workspacePackages = async (_pipeline, _workspace, { page }) => ({
    items: [member(page === 0 ? "high-number" : "low-number")],
    page,
    pageSize: 1,
    total: 2,
  });
  catalogue.packageMetadataBatch = async (packageIds) => {
    requests.push(packageIds);
    return {
      items: packageIds.map((id) => ({
        id,
        severity: id === "high-number" ? "9007199254740993" : "9007199254740992",
      })),
      missingPackageIds: [],
    };
  };
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setScope(scope());
  assert.deepEqual(
    (await adapter.loadJobs()).jobs.map((job) => job.packageId),
    ["low-number", "high-number"]
  );
  assert.deepEqual(requests, [["high-number", "low-number"]]);
});

test("hydration failures return errors rather than an apparently complete partial Workspace", async () => {
  const catalogue = fixture();
  catalogue.package = async () => {
    throw new Error("Denied");
  };
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setScope(scope());
  const result = await createJobService({ adapter }).loadJobs();
  assert.equal(result.ok, false);
  assert.equal(result.data, null);
  assert.match(result.error.message, /Denied/);
});

test("superseded Workspace load cannot overwrite newer Jobs even if transport ignores cancellation", async () => {
  const slow = deferred();
  const catalogue = fixture();
  catalogue.workspacePackages = async (_pipeline, workspaceId) =>
    workspaceId === "slow" ? slow.promise : memberPage([member(workspaceId)]);
  const adapter = createLiveJobServiceAdapter({ catalogue });
  const store = createJobStore({ service: createJobService({ adapter }) });
  adapter.setScope(scope("p", "slow"));
  const old = store.loadJobs({ clear: true });
  adapter.setScope(scope("p", "new"));
  await store.loadJobs({ clear: true });
  slow.resolve(memberPage([member("old")]));
  assert.equal((await old).stale, true);
  assert.equal(store.getSnapshot().jobs[0].packageId, "new");
  assert.equal(store.getSnapshot().error, null);
});

test("store teardown prevents a pending read from publishing", async () => {
  const slow = deferred();
  const store = createJobStore({ service: { loadJobs: () => slow.promise } });
  let count = 0;
  store.subscribe(() => count++);
  const pending = store.loadJobs();
  const before = count;
  store.destroy();
  slow.resolve({ ok: true, data: { jobs: [] } });
  assert.equal((await pending).stale, true);
  assert.equal(count, before);
});

test("an in-flight refresh cannot restore status from before a successful mutation", async () => {
  const slow = deferred();
  let calls = 0;
  const job = { id: "scoped", status: "todo" };
  const store = createJobStore({
    service: {
      async loadJobs() {
        return ++calls === 1 ? { ok: true, data: { jobs: [job] } } : slow.promise;
      },
      async updateJobStatus() {
        return { ok: true, data: { job: { ...job, status: "done" } } };
      },
    },
  });
  await store.loadJobs();
  const loading = store.loadJobs();
  await store.updateJobStatus("scoped", "done");
  slow.resolve({ ok: true, data: { jobs: [job] } });
  assert.equal((await loading).stale, true);
  assert.equal(store.getSnapshot().jobs[0].status, "done");
  assert.equal(store.getSnapshot().isLoading, false);
});

test("concurrent mutations on different Jobs both publish without invalidating each other", async () => {
  const jobs = [
    { id: "first", status: "todo" },
    { id: "second", status: "todo" },
  ];
  const store = createJobStore({
    service: {
      async loadJobs() {
        return { ok: true, data: { jobs } };
      },
      async updateJobStatus(id, status) {
        return { ok: true, data: { job: { id, status } } };
      },
    },
  });
  await store.loadJobs();
  await Promise.all([
    store.updateJobStatus("first", "done"),
    store.updateJobStatus("second", "done"),
  ]);
  assert.deepEqual(
    store.getSnapshot().jobs.map((job) => job.status),
    ["done", "done"]
  );
});

test("All available Pipelines load every Workspace, reuse Package details and keep contextual Job status", async () => {
  const catalogue = fixture();
  const statuses = new Map();
  catalogue.updateJobStatus = async ({ pipelineId, workspaceId }, status, revision) => {
    assert.equal(status, "done");
    assert.equal(revision, OPEN_STATUS.revision);
    statuses.set(`${pipelineId}/${workspaceId}`, DONE_STATUS);
    return { ...DONE_STATUS, changed: true };
  };
  const packageReads = [];
  catalogue.workspacePackages = async (pipelineId, workspaceId) =>
    memberPage([
      member(
        "shared",
        `${pipelineId}-${workspaceId}`,
        statuses.get(`${pipelineId}/${workspaceId}`)
      ),
    ]);
  catalogue.package = async (id) => {
    packageReads.push(id);
    return { id, severity: "2", title: "Shared" };
  };
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setWorkspaces([scope("enc", "east"), scope("paper", "east"), scope("enc", "west")]);
  const first = await adapter.loadJobs();
  assert.equal(first.jobs.length, 3);
  assert.deepEqual(packageReads, ["shared"]);
  const encEast = first.jobs.find((job) => job.pipelineId === "enc" && job.workspaceId === "east");
  await adapter.updateJobStatus(encEast, "done");
  adapter.setWorkspaces([scope("enc", "east"), scope("paper", "east")]);
  const second = await adapter.loadJobs();
  assert.equal(second.jobs.length, 2);
  assert.equal(second.jobs.find((job) => job.pipelineId === "enc").status, "done");
  assert.equal(second.jobs.find((job) => job.pipelineId === "paper").status, "todo");
});

test("A broken Workspace read never returns a seemingly complete all-Pipeline Jobs list", async () => {
  const catalogue = fixture();
  catalogue.workspacePackages = async (_pipeline, workspaceId) => {
    if (workspaceId === "broken") throw new Error("Workspace API unavailable");
    return memberPage([member("shared")]);
  };
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setWorkspaces([scope("enc", "ok"), scope("enc", "broken")]);
  const result = await createJobService({ adapter }).loadJobs();
  assert.equal(result.ok, false);
  assert.match(result.error.message, /Workspace API unavailable/);
});

function overviewFor(workspace, packages) {
  return new Map([
    [
      JSON.stringify([workspace.pipelineId, workspace.workspaceId]),
      {
        workspace,
        esriJSON: null,
        packages,
      },
    ],
  ]);
}

test("initial overview membership avoids legacy reads and manual refresh observes current API membership", async () => {
  const catalogue = fixture();
  let reads = 0;
  catalogue.workspacePackages = async () => {
    reads++;
    return memberPage([member("fresh", "New")]);
  };
  const adapter = createLiveJobServiceAdapter({ catalogue });
  const workspace = scope();
  adapter.setWorkspaces([workspace], {
    overview: overviewFor(workspace, memberPage([member("pkg", "Old")])),
  });
  assert.deepEqual(
    (await adapter.loadJobs()).jobs.map((job) => job.packageId),
    ["pkg"]
  );
  assert.equal(reads, 0);
  assert.deepEqual(
    (await adapter.loadJobs()).jobs.map((job) => job.packageId),
    ["fresh"]
  );
  assert.equal(reads, 1);
});

test("null overview membership retries only the targeted Workspace, not all Workspaces", async () => {
  const catalogue = fixture();
  const reads = [];
  catalogue.workspacePackages = async (pipelineId, workspaceId) => {
    reads.push([pipelineId, workspaceId]);
    return memberPage([member("fallback")]);
  };
  const good = scope("enc", "w1");
  const missing = scope("enc", "w2");
  const overview = new Map([
    ...overviewFor(good, memberPage([member("pkg")])),
    ...overviewFor(missing, null),
  ]);
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setWorkspaces([good, missing], { overview });
  const jobs = (await adapter.loadJobs()).jobs;
  assert.equal(jobs.length, 2);
  assert.deepEqual(reads, [["enc", "w2"]]);
});

test("overview continuation reads page two only when a Workspace has more than 200 members", async () => {
  const catalogue = fixture();
  const reads = [];
  catalogue.workspacePackages = async (_pipeline, _workspace, { page, pageSize }) => {
    reads.push([page, pageSize]);
    return { page, pageSize: 200, total: 201, items: [member("pkg-200")] };
  };
  const workspace = scope();
  const first = {
    page: 0,
    pageSize: 200,
    total: 201,
    items: Array.from({ length: 200 }, (_, index) => member(`pkg-${index}`)),
  };
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setWorkspaces([workspace], { overview: overviewFor(workspace, first) });
  assert.equal((await adapter.loadJobs()).jobs.length, 201);
  assert.deepEqual(reads, [[1, 200]]);
});

test("inconsistent overview metadata fails instead of publishing a seemingly empty Jobs scope", async () => {
  const catalogue = fixture();
  const workspace = scope("enc", "w");
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setWorkspaces([workspace], { overview: new Map() });
  await assert.rejects(adapter.loadJobs(), /does not include/);
  const changed = { ...workspace, geometryRef: { globalId: "new" } };
  adapter.setWorkspaces([workspace], { overview: overviewFor(changed, memberPage([])) });
  await assert.rejects(adapter.loadJobs(), /identity changed/);
});

test("Periodic catalogue reads are canceled for status writes and dirty membership", async (t) => {
  const catalogue = fixture();
  const ws = scope("enc", "east");
  const workspaceReads = [];
  let metadataReads = 0;
  let membershipReads = 0;
  let statusWrites = 0;
  let holdCatalogue;
  let holdStatus;
  let failMetadata = false;
  const snapshot = {
    workspaces: [ws],
    overview: overviewFor(ws, memberPage([member("pkg")])),
  };
  catalogue.package = async (id) => {
    metadataReads++;
    if (failMetadata) throw new Error("Metadata unavailable");
    return { id, title: id, severity: "18446744073709551615" };
  };
  catalogue.workspacePackages = async () => {
    membershipReads++;
    throw new Error("The embedded membership is complete");
  };
  catalogue.updateJobStatus = async () => {
    snapshot.overview.get(JSON.stringify(["enc", "east"])).packages.items[0].jobStatus =
      DONE_STATUS;
    return { ...DONE_STATUS, changed: true };
  };
  const adapter = createLiveJobServiceAdapter({
    catalogue,
    async readWorkspaceCatalogue({ signal }) {
      workspaceReads.push(signal);
      if (holdCatalogue) await holdCatalogue.promise;
      return snapshot;
    },
  });
  const api = createJobService({ adapter });
  const store = createJobStore({
    coordinateLiveRefresh: true,
    service: {
      ...api,
      async updateJobStatus(id, status) {
        statusWrites++;
        if (holdStatus) await holdStatus.promise;
        return api.updateJobStatus(id, status);
      },
    },
  });
  adapter.setWorkspaces(snapshot.workspaces, snapshot);
  await store.loadJobs({ clear: true });
  assert.equal(workspaceReads.length, 0, "Startup consumes the embedded Overview");
  const before = store.getSnapshot();
  const id = before.jobs[0].id;

  holdCatalogue = deferred();
  const preStatusRead = store.loadJobs({ source: "auto", cancelOnLeave: true });
  assert.equal(store.loadJobs({ source: "manual" }), preStatusRead);
  await Promise.resolve();
  holdStatus = deferred();
  const updated = store.updateJobStatus(id, "done", OPEN_STATUS.revision);
  assert.equal(workspaceReads[0].aborted, true);
  assert.equal(store.hasPendingStatusUpdate(), true);
  assert.equal((await store.loadJobs({ source: "auto" })).skipped, true);
  holdStatus.resolve();
  assert.equal((await updated).ok, true);
  holdCatalogue.resolve();
  assert.equal((await preStatusRead).stale, true);
  assert.equal(store.getSnapshot().jobs[0].status, "done");
  assert.equal(store.getSnapshot().lastSuccessfulLoadAt, before.lastSuccessfulLoadAt);

  holdCatalogue = deferred();
  const old = store.loadJobs({ source: "auto", cancelOnLeave: true });
  const oldGate = holdCatalogue;
  await Promise.resolve();
  holdCatalogue = null;
  store.invalidateMembership();
  assert.equal(workspaceReads[1].aborted, true);
  const dirty = store.loadJobs({ source: "assignment-return" });
  assert.equal(store.loadJobs({ source: "panel-open" }), dirty);
  assert.equal((await dirty).ok, true);
  oldGate.resolve();
  assert.equal((await old).stale, true);
  assert.equal(store.hasPendingMembershipRefresh(), false);
  assert.equal(store.getSnapshot().jobs[0].status, "done");

  const lastGood = store.getSnapshot();
  failMetadata = true;
  assert.equal((await store.loadJobs({ source: "auto" })).ok, false);
  assert.equal(store.getSnapshot().lastSuccessfulLoadAt, lastGood.lastSuccessfulLoadAt);
  assert.deepEqual(store.getSnapshot().jobs, lastGood.jobs);
  failMetadata = false;
  assert.equal((await store.loadJobs({ source: "manual" })).ok, true);
  assert.equal(store.getSnapshot().error, null);
  assert.equal(store.getSnapshot().jobs[0].severity, "18446744073709551615");
  assert.deepEqual(
    [workspaceReads.length, membershipReads, metadataReads, statusWrites],
    [5, 0, 4, 1]
  );
  t.diagnostic(
    "Controlled adapter: 5 fresh Overview chains (2 aborted), 0 fallback membership reads, 4 metadata reads including startup, 1 explicit status write"
  );
  store.destroy();
});

test("Geometry membership reconciliation holds a lagging Workspace projection and retries only the affected Package", async () => {
  const catalogue = fixture();
  const calls = [];
  let projected = "old";
  const old = scope("p", "old");
  const next = scope("p", "new");
  catalogue.workspacePackages = async (_pipeline, workspace) =>
    memberPage(workspace === projected ? [member("pkg", "NM1000")] : []);
  catalogue.bindings = async (id) => {
    calls.push(id);
    return [{ pipelineId: "p", workspaces: [next] }];
  };
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setWorkspaces([old, next]);
  assert.equal((await adapter.loadJobs()).jobs[0].workspaceId, "old");
  adapter.invalidateGeometryMembership("pkg");
  await assert.rejects(adapter.loadJobs(), /has not caught up/);
  projected = "new";
  assert.equal((await adapter.loadJobs()).jobs[0].workspaceId, "new");
  await adapter.loadJobs();
  assert.deepEqual(calls, ["pkg", "pkg"]);
});
