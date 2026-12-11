import assert from "node:assert/strict";
import test from "node:test";
import { setImmediate as nextTurn } from "node:timers/promises";
import { createCatalogueClient } from "../../../shared/api/catalogueClient.js";
import { createCatalogueService } from "../../../shared/api/catalogueService.js";
import { loadWorkspaceOverview } from "../../../shared/api/loadWorkspaceOverview.js";
import { createLiveJobServiceAdapter } from "./liveJobServiceAdapter.js";
import { createJobService } from "./jobService.js";
import { createJobStore, JOB_STORE_CHANGE_TYPE } from "../state/jobStore.js";
import { countOpenJobsByWorkspace } from "../domain/packageScopeFilter.js";

const PKG = "package / A";
const ENC = "ENC / edited";
const PAPER = "Paper";
const EAST = "f1b6ab79-f52e-4105-af8d-4ed261b86a46";
const UTC = "2026-12-09T10:00:00.1234567+00:00";
const ACTOR = "PROD\\B123456";
const REVIEWER = "PROD\\B654321";
const eventId = (id) => `70d275eb-bd00-4b88-81d1-${String(id).padStart(12, "0")}`;

function deferred() {
  let resolve;
  const promise = new Promise((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

const key = (pipeline, workspace = EAST) => JSON.stringify([pipeline, workspace]);
const page = (rows, number, size) => ({
  items: rows.slice((number - 1) * size, number * size),
  page: number,
  pageSize: size,
  totalCount: rows.length,
});
const conflict = (reason) => Response.json({ reason }, { status: 409 });

function fixture(ids = [PKG, "sibling"]) {
  const calls = [];
  const invalidated = [];
  let revision = 0;
  let intercept = () => null;
  const evidence = (status = "open", recorded = status !== "open") => ({
    status,
    revision: (++revision).toString(16).padStart(64, "0").toUpperCase(),
    updatedAtUtc: recorded ? UTC : null,
    updatedBy: recorded ? ACTOR : null,
    compilationEventId: recorded ? eventId(revision) : null,
    qc: {
      status: status === "open" ? "notReady" : "pending",
      updatedAtUtc: null,
      updatedBy: null,
      rejection: null,
    },
  });
  const member = (packageId) => ({ packageId, shortId: packageId, jobStatus: evidence() });
  const scopes = new Map([
    [key(ENC), ids.map(member)],
    [key(PAPER), [member(PKG)]],
  ]);
  const catalogue = createCatalogueService(
    createCatalogueClient({
      baseUrl: "/api",
      credentials: "include",
      async fetchImpl(url, options) {
        const { pathname, searchParams } = new URL(url, "https://fixture.invalid");
        const [, , , root, id, , workspace, resource, packageId, action] = pathname
          .split("/")
          .map(decodeURIComponent);
        const number = Number(searchParams.get("page") ?? 1);
        const size = Number(searchParams.get("pageSize") ?? 200);
        const kind =
          root === "packages"
            ? "metadata"
            : !id
              ? "pipelines"
              : workspace === "overview"
                ? "overview"
                : action === "status"
                  ? "write"
                  : action === "qc"
                    ? "qc"
                    : "membership";
        const call = { kind, id, workspace, packageId, number, size, url, ...options };
        calls.push(call);
        const intercepted = await intercept(call);
        if (intercepted) return intercepted;

        if (kind === "pipelines") {
          return Response.json(
            page(
              [ENC, PAPER].map((id) => ({ id, displayName: id })),
              1,
              200
            )
          );
        }
        if (kind === "overview") {
          const members = scopes.get(key(id));
          const rows = members
            ? [{ workspace: { id: EAST }, esriJSON: null, packages: page(members, 1, 200) }]
            : [];
          return Response.json(page(rows, number, size));
        }
        if (kind === "metadata") {
          if (!id) return Response.json(page([], number, size));
          const detail = (id) => ({ id, severity: "9007199254740993", metaData: { title: id } });
          if (id === "metadata") {
            assert.equal(options.method, "POST");
            const { packageIds } = JSON.parse(options.body);
            return Response.json({ items: packageIds.map(detail), missingPackageIds: [] });
          }
          return Response.json(detail(id));
        }
        assert.equal(resource, "packages");
        const members = scopes.get(key(id, workspace));
        if (!members) return new Response(null, { status: 404 });
        if (kind === "membership") return Response.json(page(members, number, size));

        const row = members.find((item) => item.packageId === packageId);
        if (!row) return conflict("jobMembershipChanged");
        const request = JSON.parse(options.body);
        if (kind === "qc") {
          assert.equal(options.method, "POST");
          if (row.jobStatus.revision !== request.expectedRevision)
            return conflict("jobStatusRevisionConflict");
          const before = row.jobStatus;
          const target = { approve: "approved", undoApproval: "pending", reject: "notReady" }[
            request.action
          ];
          const canReview =
            request.action === "reject"
              ? before.qc.status === "pending"
              : before.status !== "open" && Boolean(target);
          if (!canReview) return conflict("jobQcTransitionConflict");
          if (before.qc.status === target) return Response.json({ ...before, changed: false });
          const rejected = request.action === "reject";
          const next = evidence(rejected ? "open" : before.status, true);
          if (rejected) next.updatedBy = REVIEWER;
          else next.compilationEventId = before.compilationEventId;
          next.qc = {
            status: target,
            updatedAtUtc: UTC,
            updatedBy: REVIEWER,
            rejection: rejected
              ? {
                  eventId: next.compilationEventId,
                  reason: request.reason.trim(),
                  occurredAtUtc: UTC,
                  actor: REVIEWER,
                }
              : null,
          };
          row.jobStatus = next;
          return Response.json({ ...next, changed: true });
        }
        assert.equal(options.method, "PUT");
        assert.deepEqual(Object.keys(request).sort(), ["expectedRevision", "status"]);
        if (row.jobStatus.revision !== request.expectedRevision)
          return conflict("jobStatusRevisionConflict");
        const changed = row.jobStatus.status !== request.status;
        if (changed) row.jobStatus = evidence(request.status, true);
        return Response.json({ ...row.jobStatus, changed });
      },
    })
  );
  function createStore() {
    const adapter = createLiveJobServiceAdapter({
      catalogue,
      async ensureWorkspaces() {
        const snapshot = await loadWorkspaceOverview(catalogue);
        adapter.setWorkspaces(snapshot.workspaces, snapshot);
        return { ok: true };
      },
      readWorkspaceCatalogue: (options) => loadWorkspaceOverview(catalogue, options),
    });
    const store = createJobStore({
      service: createJobService({ adapter }),
      coordinateLiveRefresh: true,
      onPackageHistoryInvalidated: (id) => invalidated.push(id),
    });
    const find = (pipeline = ENC, id = PKG) =>
      store.getSnapshot().jobs.find((job) => job.pipelineId === pipeline && job.packageId === id);
    const write = (job, status) => store.updateJobStatus(job.id, status, job.jobStatus.revision);
    return { store, find, write };
  }
  return {
    ...createStore(),
    createStore,
    catalogue,
    calls,
    scopes,
    evidence,
    invalidated,
    intercept(callback) {
      intercept = callback;
    },
  };
}

test("Contextual status uses one explicit PUT per action and survives reload in another client", async (t) => {
  const f = fixture();
  assert.equal((await f.store.loadJobs()).ok, true);
  assert.deepEqual(f.calls.map(({ kind }) => kind).sort(), [
    "metadata",
    "overview",
    "overview",
    "pipelines",
  ]);
  const started = f.store.getSnapshot().lastSuccessfulLoadAt;
  f.calls.length = 0;

  for (const [status, wire] of [
    ["done", "done"],
    ["noUpdate", "noUpdate"],
    ["todo", "open"],
  ]) {
    const job = f.find();
    assert.equal((await f.write(job, status)).data.changed, true);
    assert.deepEqual(JSON.parse(f.calls.at(-1).body), {
      status: wire,
      expectedRevision: job.jobStatus.revision,
    });
    assert.equal(f.find().jobStatus.updatedAtUtc, UTC);
    assert.equal(f.find().jobStatus.updatedBy, ACTOR);
    assert.ok(f.find().jobStatus.compilationEventId);
    assert.notEqual(f.find().jobStatus.compilationEventId, job.jobStatus.compilationEventId);
    assert.equal(f.find().status, status);
    assert.equal(f.find(PAPER).status, "todo");
  }
  const done = await f.write(f.find(), "done");
  const noOp = await f.write(f.find(), "done");
  assert.equal(noOp.data.changed, false);
  assert.deepEqual(noOp.data.jobStatus, done.data.jobStatus);
  assert.equal(f.calls[0].credentials, "include");
  assert.equal(
    f.calls[0].url,
    `/api/v1/pipelines/ENC%20%2F%20edited/workspaces/${EAST}/packages/package%20%2F%20A/status`
  );
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    Array(5).fill("write")
  );
  assert.deepEqual(f.invalidated, Array(4).fill(PKG));
  assert.equal(f.store.getSnapshot().lastSuccessfulLoadAt, started);

  const other = f.createStore();
  await other.store.loadJobs();
  assert.equal(other.find().status, "done");
  assert.equal(other.find(PAPER).status, "todo");
  // An ordinary read (including geometry-driven refresh) keeps the server's status.
  f.store.invalidateMembership();
  await f.store.loadJobs();
  assert.equal(f.find().jobStatus.revision, done.data.jobStatus.revision);
  f.scopes.get(key(ENC))[0].jobStatus = f.evidence();
  await f.store.loadJobs({ source: "manual" });
  assert.equal(f.find().status, "todo", "A new binding round supplies a new Open token");
  assert.equal((await f.write(done.data.job, "noUpdate")).stale, true);
  assert.equal(countOpenJobsByWorkspace(f.store.getSnapshot().jobs).get(key(ENC)), 2);
  t.diagnostic(
    "Startup: 1 Pipeline GET, 2 Overview GETs, 1 deduplicated two-ID metadata POST. Five status actions: 5 PUTs, 0 membership, geometry, coverage or catalogue GETs."
  );
});

test("Concurrent writes publish in either order and preserve metadata without reentrant writes", async () => {
  for (const firstPipeline of [ENC, PAPER]) {
    const f = fixture();
    await f.store.loadJobs();
    const before = f.find();
    const otherPipeline = firstPipeline === ENC ? PAPER : ENC;
    const gates = new Map([
      [ENC, deferred()],
      [PAPER, deferred()],
    ]);
    f.intercept(({ kind, id }) => kind === "write" && gates.get(id).promise);
    const duplicates = [];
    let subscribed = false;
    f.store.subscribe(() => {
      if (f.store.hasPendingStatusUpdate() && !subscribed) {
        subscribed = true;
        duplicates.push(f.write(before, "done"));
      }
    });
    const pending = new Map([
      [ENC, f.write(before, "done")],
      [PAPER, f.write(f.find(PAPER), "noUpdate")],
    ]);
    assert.equal((await duplicates[0]).stale, true);
    await nextTurn();
    assert.equal(f.calls.filter(({ kind }) => kind === "write").length, 2);

    f.store.invalidateMetadata({ id: PKG, title: "Edited", severity: "0" });
    gates.get(firstPipeline).resolve();
    assert.equal((await pending.get(firstPipeline)).ok, true);
    assert.equal(f.store.statusBlocked(f.find(otherPipeline)), true);
    assert.equal(f.find(otherPipeline).status, "todo");
    gates.get(otherPipeline).resolve();
    assert.equal((await pending.get(otherPipeline)).ok, true);
    assert.equal(f.find().status, "done");
    assert.equal(f.find(PAPER).status, "noUpdate");
    assert.equal(f.find().packageTitle, "Edited");
    assert.equal(f.find(PAPER).severity, "0");
    assert.equal(f.store.hasPendingStatusUpdate(), false);
  }
});

test("Revision conflict reconciles only the affected scope and the next click sends the observed token", async (t) => {
  const f = fixture();
  await f.store.loadJobs();
  const old = f.find();
  const time = f.store.getSnapshot().lastSuccessfulLoadAt;
  const external = f.evidence("noUpdate");
  f.scopes.get(key(ENC))[0].jobStatus = external;
  f.calls.length = 0;
  const result = await f.write(old, "done");
  assert.equal(result.error.status, 409);
  assert.equal(result.error.kind, "http");
  assert.equal(result.error.reason, "jobStatusRevisionConflict");
  assert.match(result.error.message, /latest status has been loaded/);
  assert.equal(f.find().jobStatus.revision, external.revision);
  assert.equal(f.find().jobStatus.compilationEventId, external.compilationEventId);
  assert.equal(f.find(PAPER).status, "todo");
  assert.equal(f.store.getSnapshot().lastSuccessfulLoadAt, time);
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["write", "membership"]
  );
  assert.deepEqual(f.invalidated, [PKG]);
  assert.equal((await f.write(old, "done")).stale, true);
  await f.write(f.find(), "done");
  assert.equal(JSON.parse(f.calls.at(-1).body).expectedRevision, external.revision);
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["write", "membership", "write"]
  );
  t.diagnostic(
    "Revision conflict: 1 PUT and 1 affected Workspace membership GET. Explicit retry: 1 PUT. Zero catalogue, geometry or metadata GETs."
  );
});

test("Complete Workspace paging alone establishes membership loss; partial/duplicate results block writes", async () => {
  const f = fixture([PKG, ...Array.from({ length: 200 }, (_, index) => `row-${index}`)]);
  await f.store.loadJobs();
  const captured = f.find();
  const members = f.scopes.get(key(ENC));
  members.push(members.shift());
  f.calls.length = 0;
  f.intercept(({ kind }) => kind === "write" && conflict("jobMembershipChanged"));
  const retained = await f.write(captured, "done");
  assert.doesNotMatch(retained.error.message, /no longer assigned/);
  assert.equal(f.find().id, captured.id);
  assert.deepEqual(
    f.calls.slice(1).map(({ number, size }) => [number, size]),
    [
      [1, 200],
      [2, 200],
    ]
  );

  f.intercept(({ kind, number }) => {
    if (kind === "write") return conflict("jobMembershipChanged");
    if (kind === "membership" && number === 2)
      return Response.json({ ...page(members, 2, 200), items: [members[0]] });
    return null;
  });
  const failed = await f.write(f.find(), "done");
  assert.match(failed.error.message, /could not be saved or verified/);
  assert.equal(f.find().id, captured.id);
  assert.equal(f.store.statusBlocked(f.find()), true);
  assert.equal(f.store.statusBlocked(f.find(PAPER)), false);
  assert.equal((await f.write(f.find(), "done")).stale, true);

  f.intercept(() => null);
  await f.store.loadJobs({ source: "manual" });
  assert.equal(f.store.statusBlocked(f.find()), false);
  members.pop();
  f.calls.length = 0;
  const lost = await f.write(f.find(), "done");
  assert.match(lost.error.message, /no longer assigned in this Workspace/);
  assert.equal(f.find(), undefined);
  assert.ok(f.find(PAPER));
  assert.equal(countOpenJobsByWorkspace(f.store.getSnapshot().jobs).get(key(ENC)), 200);
  assert.equal(f.store.getSnapshot().lastChange.type, JOB_STORE_CHANGE_TYPE.WORKSPACE_RECONCILED);
  assert.equal(f.store.getSnapshot().lastChange.membershipChanged, true);
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["write", "membership"]
  );
});

test("Unknown result variants check the server without an automatic write or fictitious success", async () => {
  for (const response of [
    () => {
      throw new Error("Disconnected after append");
    },
    () => new Response(null, { status: 500 }),
    () => Response.json({ changed: true, status: "done" }),
    () => new Response(null, { status: 408 }),
  ]) {
    const f = fixture();
    await f.store.loadJobs();
    f.calls.length = 0;
    f.intercept(({ kind }) => {
      if (kind !== "write") return null;
      f.scopes.get(key(ENC))[0].jobStatus = f.evidence("done");
      return response();
    });
    const result = await f.write(f.find(), "done");
    assert.equal(result.ok, false);
    assert.match(result.error.message, /write result could not be confirmed/);
    assert.equal(f.find().status, "done");
    assert.deepEqual(
      f.calls.map(({ kind }) => kind),
      ["write", "membership"]
    );
    assert.deepEqual(f.invalidated, [PKG]);
  }
});

test("Same-Workspace uncertain writes share reconciliation after the raw requests settle", async () => {
  const f = fixture();
  await f.store.loadJobs();
  f.calls.length = 0;
  const sibling = deferred();
  f.intercept(async ({ kind, packageId }) => {
    if (kind !== "write") return null;
    if (packageId !== PKG) return sibling.promise;
    return new Response(null, { status: 500 });
  });
  const first = f.write(f.find(), "done");
  const second = f.write(f.find(ENC, "sibling"), "noUpdate");
  await nextTurn();
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["write", "write"]
  );
  assert.equal(f.store.statusBlocked(f.find()), true);
  assert.equal(f.store.statusBlocked(f.find(PAPER)), false);
  f.scopes.get(key(ENC))[1].jobStatus = f.evidence("noUpdate");
  sibling.resolve(new Response(null, { status: 500 }));
  const results = await Promise.all([first, second]);
  assert.ok(results.every((result) => !result.ok && /has been loaded/.test(result.error.message)));
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["write", "write", "membership"]
  );
  assert.equal(f.find(ENC, "sibling").status, "noUpdate");
  assert.equal(f.store.hasPendingStatusUpdate(), false);
});

test("Navigation and assignment invalidation cannot resurrect a removed member from a valid receipt", async () => {
  const f = fixture();
  await f.store.loadJobs();
  const held = deferred();
  f.intercept(({ kind }) => kind === "write" && held.promise);
  const write = f.write(f.find(), "done");
  await nextTurn();
  f.store.cancelNavigationLoad();
  f.store.invalidateMembership();
  f.scopes.get(key(ENC)).shift();
  f.store.resumeNavigation();
  const returned = f.store.loadJobs({ source: "assignment-return" });
  assert.equal(f.store.hasUnverifiedStatus(), true);
  held.resolve(Response.json({ ...f.evidence("done"), changed: true }));
  assert.equal((await write).stale, true);
  assert.equal((await returned).ok, true);
  assert.equal(f.find(), undefined);
  assert.ok(f.find(PAPER));
  assert.equal(f.store.hasPendingStatusUpdate(), false);
  assert.equal(f.store.hasUnverifiedStatus(), false);
});

test("Disposal retires pending writes and suppresses notifications and History publication", async () => {
  const f = fixture();
  await f.store.loadJobs();
  const held = deferred();
  f.intercept(({ kind }) => kind === "write" && held.promise);
  const write = f.write(f.find(), "done");
  await nextTurn();
  f.store.destroy();
  held.resolve(Response.json({ ...f.evidence("done"), changed: true }));
  assert.equal((await write).stale, true);
  assert.deepEqual(f.invalidated, []);
});

test("Definite authorization rejection does not reconcile or publish arbitrary API response text", async () => {
  const f = fixture();
  await f.store.loadJobs();
  f.calls.length = 0;
  f.intercept(
    ({ kind }) =>
      kind === "write" && Response.json({ title: "Private diagnostic" }, { status: 403 })
  );
  const result = await f.write(f.find(), "done");
  assert.equal(result.error.status, 403);
  assert.equal(result.error.message, "The status could not be saved.");
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["write"]
  );
  assert.deepEqual(f.invalidated, []);
  assert.equal(f.store.statusBlocked(f.find()), false);
});

test("Leaving during verification retires the Workspace read even if transport ignores abort", async () => {
  const f = fixture();
  await f.store.loadJobs();
  const verification = deferred();
  f.intercept(({ kind }) => {
    if (kind === "write") return conflict("jobStatusRevisionConflict");
    if (kind === "membership") return verification.promise;
    return null;
  });
  const result = f.write(f.find(), "done");
  await nextTurn();
  const old = f.calls.find(({ kind }) => kind === "membership");
  assert.ok(old);
  f.store.cancelNavigationLoad();
  assert.equal(old.signal.aborted, true);
  f.scopes.get(key(ENC))[0].jobStatus = f.evidence("noUpdate");
  f.store.resumeNavigation();
  assert.equal((await f.store.loadJobs({ source: "manual" })).ok, true);
  verification.resolve(Response.json(page([], 1, 200)));
  assert.equal((await result).stale, true);
  assert.equal(f.find().status, "noUpdate");
  assert.equal(f.store.hasPendingStatusUpdate(), false);
});

test("QC and Compilation share revision, isolate contextual rows and require no extra reads on receipts", async (t) => {
  const f = fixture();
  f.scopes.get(key(ENC))[0].jobStatus = f.evidence("noUpdate");
  f.scopes.get(key(PAPER))[0].jobStatus = f.evidence("done");
  assert.equal((await f.store.loadJobs()).ok, true);
  const review = (job, action, reason) =>
    f.store.updateJobQc(job.id, action, job.jobStatus.revision, reason);
  f.calls.length = 0;
  const start = f.find();
  const other = f.find(PAPER);
  const approving = review(start, "approve");
  assert.equal((await f.write(start, "todo")).stale, true);
  assert.equal((await approving).ok, true);
  assert.equal(f.find().status, "noUpdate");
  assert.equal(f.find().jobStatus.qc.status, "approved");
  assert.equal(f.find().jobStatus.qc.updatedBy, REVIEWER);
  assert.equal(f.find().jobStatus.updatedBy, ACTOR);
  assert.equal(f.find().jobStatus.compilationEventId, start.jobStatus.compilationEventId);
  const noOp = await review(f.find(), "approve");
  assert.equal(noOp.data.changed, false);
  assert.deepEqual(f.invalidated, [PKG]);
  noOp.data.jobStatus.qc.status = "pending";
  assert.equal(f.find().jobStatus.qc.status, "approved");
  assert.equal((await review(start, "reject", "Stale draft")).stale, true);
  assert.equal((await review(f.find(), "undoApproval")).ok, true);
  assert.equal(f.find().jobStatus.qc.status, "pending");
  assert.equal(f.find().jobStatus.compilationEventId, start.jobStatus.compilationEventId);
  const reason = " Review <source>\nCheck chart. ";
  const rejectionRevision = f.find().jobStatus.revision;
  assert.equal((await review(f.find(), "reject", reason)).ok, true);
  assert.equal(f.find().status, "todo");
  assert.equal(f.find().jobStatus.qc.rejection.reason, reason.trim());
  const rejectionId = f.find().jobStatus.qc.rejection.eventId;
  assert.equal(f.find().jobStatus.compilationEventId, rejectionId);
  assert.notEqual(rejectionId, start.jobStatus.compilationEventId);
  assert.deepEqual(f.find(PAPER).jobStatus, other.jobStatus);
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["qc", "qc", "qc", "qc"]
  );
  assert.deepEqual(JSON.parse(f.calls.at(-1).body), {
    action: "reject",
    expectedRevision: rejectionRevision,
    reason,
  });
  assert.equal(f.invalidated.length, 3);
  assert.equal((await f.write(f.find(), "done")).ok, true);
  assert.equal(f.find().jobStatus.qc.rejection, null);
  assert.notEqual(f.find().jobStatus.compilationEventId, rejectionId);
  assert.equal(f.find().jobStatus.qc.status, "pending");
  assert.equal((await review(f.find(), "approve")).ok, true);
  assert.equal((await f.write(f.find(), "noUpdate")).ok, true);
  assert.equal(f.find().jobStatus.qc.status, "pending");
  assert.equal(f.find().jobStatus.qc.updatedBy, null);
  t.diagnostic(
    "Five QC POSTs and two Compilation PUTs across both terminal outcomes; zero catalogue, membership or metadata reads after startup."
  );
});

test("QC conflict and uncertain receipt reconcile together with one complete affected Workspace read", async (t) => {
  const f = fixture();
  f.scopes.get(key(ENC))[0].jobStatus = f.evidence("done");
  f.scopes.get(key(ENC))[1].jobStatus = f.evidence("noUpdate");
  await f.store.loadJobs();
  f.calls.length = 0;
  const delayed = deferred();
  f.intercept(({ kind, packageId }) => {
    if (kind !== "qc") return null;
    if (packageId === PKG) return conflict("jobQcTransitionConflict");
    return delayed.promise;
  });
  const a = f.find();
  const b = f.find(ENC, "sibling");
  const first = f.store.updateJobQc(a.id, "approve", a.jobStatus.revision);
  const second = f.store.updateJobQc(b.id, "reject", b.jobStatus.revision, "Reason");
  await nextTurn();
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["qc", "qc"]
  );
  f.scopes.get(key(ENC))[0].jobStatus = {
    ...f.evidence("done"),
    qc: { status: "approved", updatedAtUtc: UTC, updatedBy: ACTOR, rejection: null },
  };
  delayed.resolve(Response.json({ changed: true }));
  assert.equal((await first).ok, false);
  assert.equal((await second).ok, false);
  assert.equal(f.find().jobStatus.qc.status, "approved");
  assert.equal(f.find(ENC, "sibling").status, "noUpdate");
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["qc", "qc", "membership"]
  );
  assert.ok(f.invalidated.includes(PKG));
  t.diagnostic(
    "Two distinct writes shared one Workspace membership read after both wire results settled."
  );
});

test("Contradictory Compilation and QC receipts reconcile the server event without replay", async () => {
  for (const variant of ["noop", "reuse", "approve", "reject"]) {
    const f = fixture();
    const member = f.scopes.get(key(ENC))[0];
    member.jobStatus = f.evidence("done");
    await f.store.loadJobs();
    const before = f.find();
    const priorEvent = before.jobStatus.compilationEventId;
    f.intercept(({ kind }) => {
      if (kind !== "write" && kind !== "qc") return null;
      const actual = variant === "noop" ? member.jobStatus : f.evidence("noUpdate");
      if (variant === "approve") {
        actual.status = "done";
        actual.compilationEventId = priorEvent;
        actual.qc = { ...actual.qc, status: "approved", updatedBy: REVIEWER, updatedAtUtc: UTC };
      } else if (variant === "reject") {
        actual.status = "open";
        actual.updatedBy = REVIEWER;
        actual.qc = {
          status: "notReady",
          updatedBy: REVIEWER,
          updatedAtUtc: UTC,
          rejection: {
            eventId: actual.compilationEventId,
            reason: "Review",
            actor: REVIEWER,
            occurredAtUtc: UTC,
          },
        };
      }
      member.jobStatus = actual;
      return Response.json({
        ...actual,
        changed: variant !== "noop",
        compilationEventId: ["reject", "reuse"].includes(variant) ? priorEvent : eventId(999),
      });
    });
    f.calls.length = 0;
    const result =
      variant === "approve" || variant === "reject"
        ? await f.store.updateJobQc(
            before.id,
            variant,
            before.jobStatus.revision,
            variant === "reject" ? "Review" : undefined
          )
        : await f.write(before, variant === "reuse" ? "noUpdate" : "done");
    assert.equal(result.ok, false, variant);
    assert.match(result.error.message, /current Workspace status has been loaded/);
    assert.equal(f.find().jobStatus.compilationEventId, member.jobStatus.compilationEventId);
    assert.equal(f.find().jobStatus.revision, member.jobStatus.revision);
    assert.deepEqual(
      f.calls.map(({ kind }) => kind),
      [["approve", "reject"].includes(variant) ? "qc" : "write", "membership"]
    );
    f.store.destroy();
  }
});

test("An optional event can arrive on a no-op receipt or be absent after a real change", async () => {
  const f = fixture();
  const member = f.scopes.get(key(ENC))[0];
  const recorded = f.evidence("done");
  const { compilationEventId, ...legacy } = recorded;
  member.jobStatus = legacy;
  await f.store.loadJobs();
  assert.equal(f.find().jobStatus.compilationEventId, undefined);

  member.jobStatus = { ...recorded, compilationEventId: compilationEventId.toUpperCase() };
  const noOp = await f.write(f.find(), "done");
  assert.equal(noOp.data.changed, false);
  assert.equal(f.find().jobStatus.compilationEventId, compilationEventId);
  assert.deepEqual(f.invalidated, []);

  f.intercept(({ kind }) => {
    if (kind !== "write") return null;
    member.jobStatus = { ...f.evidence("noUpdate"), compilationEventId: null };
    return Response.json({ ...member.jobStatus, changed: true });
  });
  assert.equal((await f.write(f.find(), "noUpdate")).ok, true);
  assert.equal(f.find().jobStatus.updatedBy, ACTOR);
  assert.equal(f.find().jobStatus.compilationEventId, undefined);
  f.store.destroy();
});

test("targeted reconciliation leaves status unverified if new metadata is missing", async () => {
  const f = fixture();
  assert.equal((await f.store.loadJobs()).ok, true);
  const members = f.scopes.get(key(ENC));
  const evidence = members[0].jobStatus;
  members.push({ packageId: "new-A", shortId: "New A", jobStatus: evidence });
  members.push({ packageId: "new-B", shortId: "New B", jobStatus: evidence });
  f.calls.length = 0;

  f.intercept(({ kind }) => {
    if (kind === "write") return conflict("jobStatusRevisionConflict");
    if (kind === "metadata") {
      return Response.json({ items: [{ id: "new-A" }], missingPackageIds: ["new-B"] });
    }
    return null;
  });
  const result = await f.write(f.find(), "done");
  assert.match(result.error.message, /could not be saved or verified/);
  const [write, membership, metadata] = f.calls;
  assert.deepEqual(
    f.calls.map(({ kind }) => kind),
    ["write", "membership", "metadata"]
  );
  assert.equal(write.method, "PUT");
  assert.equal(membership.workspace, EAST);
  assert.equal(metadata.method, "POST");
  assert.deepEqual(JSON.parse(metadata.body), { packageIds: ["new-A", "new-B"] });
  assert.equal(f.store.statusBlocked(f.find()), true);
  assert.equal(f.store.statusBlocked(f.find(PAPER)), false);
  assert.equal(f.store.getSnapshot().jobs.length, 3);

  f.intercept(() => null);
  const retried = await f.store.loadJobs({ source: "manual" });
  assert.equal(retried.ok, true);
  assert.equal(retried.data.jobs.length, 5);
  assert.equal(f.store.statusBlocked(f.find()), false);
});
