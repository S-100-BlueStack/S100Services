import test from "node:test";
import assert from "node:assert/strict";
import { normalizeScheduledJob } from "../../data/api/productJobApi.js";
import {
  createProductJobRecord,
  normalizeStoredProductJob,
  createProductJobActionResult,
} from "../../products/domain/productJob.js";
import { createPackageActionSession } from "./packageActionSession.js";
import { createDatasetActionSession } from "./datasetActionSession.js";
import { matchesOwner } from "../../products/domain/schedulerJob.js";

const packageId = "01aa1316-fd99-4911-9772-f53d74ab9bce";
const jobId = "b29ec1e7-18b5-435a-bcf4-d5f93af19798";
const operationId = "110c365f-6320-4465-92a1-7051c9aeb104";
const revisionId = "54c1b019-c741-408a-903c-4c0a6404ed97";
const enc = { packageId, packageName: "CELL" };
const surface = { datasetName: "CELL", productSpecification: "S-102" };
const job = { ...enc, jobId, operationId, jobType: "PublishDataset", state: "Pending" };
const ok = (data, status = 200) => ({ success: true, status, data });
const flush = () => new Promise((resolve) => setImmediate(resolve));

for (const [jobType, target] of [
  ["PublishDataset", enc],
  ["CatalogueDataset", enc],
  ["CatalogueDataset", { ...surface, revisionId }],
  ["ExportDataset", enc],
  ["ExportDataset", { ...enc, datasetName: "CELL", productSpecification: "S-101", revisionId }],
  ["ValidateDataset", { ...enc, datasetName: "SECOND", productSpecification: "S-57", revisionId }],
  ["ExportBathymetricSurface", surface],
  ["PublishBathymetricSurface", { ...surface, revisionId }],
]) {
  test(`Scheduler round trip preserves ${jobType} for ${target.datasetName ?? "package"}`, () => {
    const source = {
      ...target,
      jobType,
      jobId,
      operationId,
      state: "Pending",
      correlationId: "trace",
      createdAtUtc: "2026-12-10T12:00:00Z",
      availableAtUtc: "2026-12-10T12:00:10Z",
      finishedAtUtc: null,
      cancellationRequested: false,
      attempt: 1,
      maxAttempts: 3,
      lastFailure: "LeaseExpired",
    };
    const pascal = Object.fromEntries(
      Object.entries(source).map(([key, value]) => [key[0].toUpperCase() + key.slice(1), value])
    );
    const record = createProductJobRecord({ response: normalizeScheduledJob(pascal) });
    const restored = normalizeStoredProductJob(JSON.parse(JSON.stringify(record)));
    assert.deepEqual(restored, record);
    for (const [key, value] of Object.entries(source)) assert.equal(restored[key], value);
    assert.equal(restored.datasetName, target.datasetName ?? null);
    assert.equal(restored.status, "Pending");
    assert.doesNotMatch(restored.label, /simulat|delivered|passed/i);
    assert.equal(restored.mode, undefined);
  });
}

test("unknown discriminators and malformed identities cannot bypass legacy result validation", () => {
  for (const change of [
    { jobType: "DetectENCChanges" },
    { jobType: "constructor" },
    { state: 2 },
    { state: "Ready" },
    { jobId: "bad" },
    { operationId: null },
    { packageId: null },
    { productSpecification: "S-102" },
  ]) {
    assert.equal(normalizeScheduledJob({ ...job, ...change }), null);
  }
  assert.equal(
    createProductJobActionResult({
      ...job,
      status: "Succeeded",
      state: "Succeeded",
      jobType: "Unknown",
      operationType: "SendToIcEnc",
    }).success,
    false
  );
});

function setup(t, standalone = false) {
  t.mock.timers.enable({ apis: ["setTimeout", "Date"], now: 1000 });
  const calls = [];
  const notices = [];
  const model = {
    actions: ["Publish", "Pause", "Hold"],
    packageId,
    rows: [],
    byId: ok(job),
    admission: ok({ jobId, ...(standalone ? surface : enc) }, 202),
  };
  const request = async (path, options) => {
    calls.push({ path, ...options });
    if (path.startsWith("jobs?")) return ok(model.rows);
    if (path === "jobs/" + jobId) {
      if (model.byId instanceof Error) throw model.byId;
      return model.byId;
    }
    if (options.method === "POST") return model.admission;
    if (model.status) return model.status;
    return ok({
      data: {
        datasetName: "CELL",
        exportId: revisionId,
        availableActions: model.actions,
        ...(standalone
          ? {}
          : {
              package: {
                packageId: model.packageId,
                sourceDatasetName: "CELL",
                s101: { datasetName: "CELL" },
                s57: { datasetName: "SECOND", status: "Error" },
              },
              packageControl: { packageId: model.packageId, paused: false, controlVersion: 1 },
            }),
      },
    });
  };
  function open(observe = true) {
    const session = standalone
      ? createDatasetActionSession({
          datasetName: "CELL",
          specification: "S-102",
          request,
          onError: () => {},
        })
      : createPackageActionSession({
          sourceName: "CELL",
          memberNames: { s101: "CELL", s57: "SECOND" },
          observe,
          request,
          notify: { info: (message) => notices.push(message) },
        });
    t.after(() => session.destroy());
    return session;
  }
  const advance = async (ms = 15000) => {
    t.mock.timers.tick(ms);
    await flush();
  };
  return {
    calls,
    model,
    notices,
    open,
    advance,
    reads: () => calls.filter(({ path }) => path.startsWith("jobs")),
  };
}

test("two selections share a clock, keep Pending past 30s and reconcile one exact terminal", async (t) => {
  const { open, model, calls, advance, reads } = setup(t);
  const a = open();
  const b = open();
  await Promise.all([a.start(), b.start()]);
  assert.equal(reads().length, 1);
  assert.equal(reads()[0].path, `jobs?active=true&packageId=${packageId}&packageName=CELL`);
  await advance();
  assert.equal(reads().length, 2);
  assert.equal(await a.invoke("send"), true);
  await flush();
  assert.equal(await b.invoke("send"), false);
  assert.equal(b.projection().actionEligibility.pause, true);
  a.destroy();
  for (const state of ["Running", "Pending", "Pending", "Succeeded"]) {
    model.byId = ok({ ...job, state });
    await advance();
    assert.equal(
      b.jobMessage(),
      {
        Running: "Publication in progress",
        Pending: "Publication queued",
        Succeeded: "Publication job completed",
      }[state]
    );
    assert.equal(b.jobIssue(), "");
    assert.equal(b.projection().actionEligibility.send, state === "Succeeded");
  }
  assert.equal(reads().length, 7);
  assert.ok(
    reads()
      .slice(2)
      .every(({ path }) => path === "jobs/" + jobId)
  );
  b.destroy();
  await advance(90000);
  assert.equal(reads().length, 7);
  model.rows = [job];
  const reopened = open();
  await reopened.start();
  assert.equal(reopened.jobMessage(), "Publication queued");
  assert.equal(reads().length, 8);
  assert.equal(calls.filter(({ method }) => method === "POST").length, 1);
});

for (const [state, expected] of [
  ["Failed", "job failed"],
  ["Cancelled", "cancelled"],
  ["Superseded", "no longer current"],
]) {
  test(`active omission requires an exact read before ${state} and fresh permission`, async (t) => {
    const { model, open, reads, advance } = setup(t);
    model.rows = [job];
    const session = open();
    await session.start();
    model.rows = [];
    model.byId = ok({ ...job, state });
    model.status = Promise.withResolvers().promise;
    await advance();
    assert.equal(reads().length, 3);
    assert.equal(session.jobMessage(), "Publication " + expected);
    assert.equal(session.jobIssue(), "Publication " + (state === "Failed" ? "failed" : expected));
    assert.equal(await session.invoke("send"), false);
  });
}

for (const [failure, expected] of [
  ["LeaseExpired", "Publication failed: worker lease expired"],
  ["ResultRejected", "Publication failed: result rejected by API"],
  ["unexpected internal diagnostic", "Publication failed"],
]) {
  test(`publication issue uses only known failure reasons: ${failure}`, async (t) => {
    const { model, open, advance } = setup(t);
    model.rows = [job];
    const session = open();
    await session.start();
    model.rows = [];
    model.byId = ok({ ...job, state: "Failed", lastFailure: failure });
    await advance();
    assert.equal(session.jobIssue(), expected);
    assert.equal(session.jobMessage(), "Publication job failed");
  });
}

test("member-specific issue identifies the affected standard", async (t) => {
  const { model, open, advance } = setup(t);
  const exportJob = {
    ...job,
    jobType: "ExportDataset",
    datasetName: "SECOND",
    productSpecification: "S-57",
    revisionId,
  };
  model.rows = [exportJob];
  const session = open();
  await session.start();
  model.rows = [];
  model.byId = ok({ ...exportJob, state: "Failed", lastFailure: "ExecutionFailed" });
  await advance();
  assert.equal(session.jobIssue(), "S-57 Export failed");
});

test("a completed validation job leaves the negative member result intact", async (t) => {
  const { open, model, advance } = setup(t);
  const validation = {
    ...job,
    jobType: "ValidateDataset",
    datasetName: "SECOND",
    productSpecification: "S-57",
    revisionId,
  };
  model.rows = [validation];
  const session = open();
  await session.start();
  assert.equal(session.projection().actionEligibility.pause, true);
  model.rows = [];
  model.byId = ok({ ...validation, state: "Succeeded" });
  model.actions = ["Discard"];
  await advance();
  assert.equal(session.jobMessage(), "Validation job completed");
  assert.equal(session.jobIssue(), "");
  assert.equal(session.projection().actionEligibility.send, false);
  assert.equal(session.projection().actionEligibility.discard, true);
});

test("errors back off to 60s and retain accepted identity across transport and ownership failures", async (t) => {
  const { model, open, advance, reads } = setup(t);
  const session = open();
  await session.start();
  model.byId = { success: false, status: 404 };
  await session.invoke("send");
  await flush();
  await advance();
  assert.equal(reads().length, 2);
  for (const response of [
    { success: false, status: 403 },
    { success: false, status: 503 },
    new Error("offline"),
    { success: false, timedOut: true },
    ...[
      { jobId: operationId },
      { packageId: revisionId },
      { packageName: "OTHER" },
      { jobType: "CatalogueDataset" },
      { state: "Unknown" },
    ].map((change) => ok({ ...job, state: "Succeeded", ...change })),
  ]) {
    const before = reads().length;
    model.byId = response;
    await advance(60000);
    assert.equal(reads().length, before + 1);
    assert.equal(session.jobMessage(), "Job status unavailable");
    assert.equal(session.jobIssue(), "Job status unavailable");
    assert.equal(await session.invoke("send"), false);
  }
  model.byId = ok({ ...job, state: "Running" });
  await advance(60000);
  assert.equal(session.jobMessage(), "Publication in progress");
  assert.equal(session.jobIssue(), "");
  assert.ok(
    reads()
      .slice(1)
      .every(({ path }) => path === "jobs/" + jobId)
  );
});

test("invalid admissions reconcile once without retrying POST or adopting an untrusted ID", async (t) => {
  const { model, calls, open, reads } = setup(t);
  for (const admission of [
    ok({ ...enc, jobId }),
    ok({ jobId }, 202),
    ok({ ...surface, jobId }, 202),
    ok({ ...enc, jobId, jobType: "ValidateDataset" }, 202),
    { success: false, networkError: true },
  ]) {
    model.admission = admission;
    const session = open();
    await session.start();
    const before = calls.length;
    assert.equal(await session.invoke("send"), false);
    await flush();
    assert.equal(session.jobMessage(), "Job status unavailable");
    assert.equal(calls.slice(before).filter(({ method }) => method === "POST").length, 1);
    assert.ok(calls.slice(before).some(({ path }) => path.endsWith("/status")));
    assert.ok(reads().every(({ path }) => path.startsWith("jobs?")));
    session.destroy();
  }
});

test("one S-102 clock, exact revision, bodyless POST and no ENC traffic", async (t) => {
  const { model, calls, open, advance, reads } = setup(t, true);
  const session = open();
  await session.refresh();
  await flush();
  assert.equal(reads()[0].path, "jobs?active=true&datasetName=CELL&productSpecification=S-102");
  const publication = {
    ...surface,
    jobId,
    operationId,
    jobType: "PublishBathymetricSurface",
    revisionId,
  };
  model.byId = ok({ ...publication, state: "Pending" });
  assert.equal(await session.invoke("Publish"), true);
  const post = calls.find(({ method }) => method === "POST");
  assert.equal(post.body, undefined);
  assert.equal(post.path, "datasets/CELL/publications?productSpecification=S-102");
  await advance();
  assert.equal(reads().length, 2);
  model.byId = ok({ ...publication, state: "Succeeded", revisionId: packageId });
  await Promise.all([session.tick(), session.tick()]);
  assert.equal(session.jobMessage(), "Job status unavailable");
  assert.equal(session.available("Publish"), false);
  assert.equal(session.available("Hold"), true);
  await advance(30000);
  model.byId = ok({ ...publication, state: "Succeeded" });
  await session.tick();
  assert.equal(session.jobMessage(), "Publication job completed");
  assert.equal(session.jobIssue(), "");
  assert.equal(reads().length, 4);
  assert.ok(calls.every(({ path }) => path.includes("S-102") || path === "jobs/" + jobId));
});

test("replaced package, close and a late ID result cannot publish or restart work", async (t) => {
  const { model, open, advance, reads, notices } = setup(t);
  const session = open();
  await session.start();
  const late = Promise.withResolvers();
  model.byId = late.promise;
  await session.invoke("send");
  await advance(60000);
  assert.equal(reads().length, 2);
  model.packageId = revisionId;
  await session.refresh();
  assert.equal(reads()[1].signal.aborted, true);
  session.destroy();
  late.resolve(ok({ ...job, state: "Succeeded" }));
  await advance(90000);
  assert.equal(reads().length, 3);
  assert.deepEqual(notices, []);
});

test("S-102 pending export accepts its own job as ExportId and rejects a different dataset", async (t) => {
  const { open, model, advance } = setup(t, true);
  model.status = ok({ Data: { DatasetName: "CELL", ExportId: jobId, AvailableActions: [] } });
  model.rows = [
    { ...surface, jobId, operationId, jobType: "ExportBathymetricSurface", state: "Pending" },
  ];
  const session = open();
  await session.refresh();
  await flush();
  assert.equal(session.jobMessage(), "Export queued");
  assert.equal(session.jobIssue(), "");
  model.rows = [{ ...model.rows[0], datasetName: "OTHER" }];
  await advance();
  await session.tick();
  assert.equal(session.jobMessage(), "Job status unavailable");
});

test("deselection during admission never starts a detached observer or emits a notice", async (t) => {
  const { open, reads, model, notices, advance } = setup(t);
  const session = open(false);
  await session.start();
  assert.equal(reads().length, 0);
  session.select(true);
  await flush();
  const late = Promise.withResolvers();
  model.admission = late.promise;
  const sending = session.invoke("send");
  session.select(false);
  late.resolve(ok({ ...enc, jobId }, 202));
  assert.equal(await sending, false);
  await advance(90000);
  assert.equal(reads().length, 1);
  assert.equal(session.jobMessage(), "");
  assert.deepEqual(notices, []);
});

test("S-102 receipt can bind a previously null revision to the exact export job ID", async (t) => {
  const { open, model, advance } = setup(t, true);
  model.status = ok({ Data: { DatasetName: "CELL", ExportId: jobId, AvailableActions: [] } });
  const queued = {
    ...surface,
    jobId,
    operationId,
    jobType: "ExportBathymetricSurface",
    state: "Pending",
  };
  model.rows = [queued];
  const session = open();
  await session.refresh();
  await flush();
  model.rows = [];
  model.byId = ok({ ...queued, revisionId: jobId, state: "Succeeded" });
  await advance();
  await session.tick();
  assert.equal(session.jobMessage(), "Export job completed");
  assert.equal(session.jobIssue(), "");
});

test("late standalone admission after source disposal cannot notify, follow or resend", async (t) => {
  const { open, calls, model, reads, advance } = setup(t, true);
  const session = open();
  await session.refresh();
  await flush();
  const late = Promise.withResolvers();
  model.admission = late.promise;
  const sending = session.invoke("Publish");
  session.destroy();
  late.resolve(ok({ jobId, ...surface }, 202));
  assert.equal(await sending, false);
  await advance(90000);
  assert.equal(reads().length, 1);
  assert.equal(calls.filter(({ method }) => method === "POST").length, 1);
});

test("bounded discovery cannot fan out to 100 ID requests or authorize Send", async (t) => {
  const { open, model, reads, advance } = setup(t);
  const session = open();
  model.rows = Array.from({ length: 100 }, (_, index) => ({
    ...job,
    jobId: jobId.slice(0, -3) + String(index).padStart(3, "0"),
  }));
  await session.start();
  assert.equal(session.jobMessage(), "Job status unavailable");
  model.rows = [];
  await advance(30000);
  assert.equal(reads().length, 10);
  assert.equal(await session.invoke("send"), false);
});

test("an admitted but unbound ENC source snapshot is a valid Scheduler job", () => {
  const snapshot = {
    jobId,
    operationId,
    jobType: "ExportDataset",
    state: "Pending",
    packageName: "CELL",
    packageId: null,
    datasetName: null,
    productSpecification: null,
    revisionId: null,
  };
  const record = normalizeScheduledJob(snapshot);
  assert.ok(record);
  assert.equal(record.packageId, null);
  assert.equal(record.packageName, "CELL");
  assert.equal(record.datasetName, null);
  assert.deepEqual(normalizeStoredProductJob(JSON.parse(JSON.stringify(record))), record);
  assert.equal(
    matchesOwner(record, { packageId, packageName: "CELL", members: { s101: "CELL" } }),
    false
  );
  assert.equal(normalizeScheduledJob({ ...snapshot, jobType: "PublishDataset" }), null);
  assert.equal(normalizeScheduledJob({ ...snapshot, jobType: "CatalogueDataset" }), null);
});

test("shared publication admission refreshes authority in the other mounted session", async (t) => {
  const { open, model, reads } = setup(t);
  model.actions = ["Publish", "Pause", "Discard"];
  const a = open();
  const b = open();
  await Promise.all([a.start(), b.start()]);
  assert.equal(b.projection().actionEligibility.pause, true);
  model.actions = [];
  assert.equal(await a.invoke("send"), true);
  await flush();
  assert.equal(b.projection().actionEligibility.pause, false);
  assert.equal(b.projection().actionEligibility.discard, false);
  assert.equal(b.projection().actionEligibility.send, false);
  assert.equal(reads().length, 2);
});

test("new active work discovered after status read reconciles authoritative actions", async (t) => {
  const { open, model, advance } = setup(t);
  model.actions = ["Publish", "Pause", "Discard"];
  const session = open();
  await session.start();
  assert.equal(session.projection().actionEligibility.pause, true);
  model.rows = [job];
  model.actions = [];
  await advance();
  assert.equal(session.projection().actionEligibility.pause, false);
  assert.equal(session.projection().actionEligibility.discard, false);
  assert.equal(session.projection().actionEligibility.send, false);
});

test("job transitions refresh action authority once without increasing steady-state job reads", async (t) => {
  const { open, model, reads, calls, advance } = setup(t);
  const statusReads = () => calls.filter(({ path }) => path.endsWith("/status")).length;
  const session = open();
  await session.start();
  assert.equal(statusReads(), 1);
  await advance();
  assert.equal(statusReads(), 1);
  model.actions = [];
  await session.invoke("send");
  await flush();
  assert.equal(statusReads(), 2);
  assert.equal(reads().length, 3);
  await advance();
  assert.equal(statusReads(), 2);
  model.byId = ok({ ...job, state: "Running" });
  await advance();
  assert.equal(statusReads(), 3);
  await advance();
  assert.equal(statusReads(), 3);
  model.byId = ok({ ...job, state: "Pending" });
  await advance();
  assert.equal(statusReads(), 4);
  model.byId = ok({ ...job, state: "Succeeded" });
  model.actions = ["Pause"];
  await advance();
  assert.equal(statusReads(), 5);
  assert.equal(session.projection().actionEligibility.pause, true);
  assert.equal(session.projection().actionEligibility.send, false);
  assert.equal(reads().length, 8);
  assert.equal(calls.filter(({ method }) => method === "POST").length, 1);
  session.destroy();
  await advance(60000);
  assert.equal(statusReads(), 5);
  assert.equal(reads().length, 8);
});
