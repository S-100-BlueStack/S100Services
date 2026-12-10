import test from "node:test";
import assert from "node:assert/strict";
import { loadLivePackageMetadata } from "./loadLivePackageMetadata.js";
import { createLiveJobServiceAdapter } from "./liveJobServiceAdapter.js";
import { createCatalogueService } from "../../../shared/api/catalogueService.js";

const ids = (length) => Array.from({ length }, (_, index) => `pkg-${index}`);
const packageItem = (id) => ({ id, severity: "18446744073709551614", title: `Title ${id}` });
const page = (items, total, pageSize) => ({ items, total, page: 0, pageSize });
const OPEN_STATUS = {
  status: "todo",
  revision: "A".repeat(64),
  updatedAtUtc: null,
  updatedBy: null,
  qc: { status: "notReady", updatedAtUtc: null, updatedBy: null, rejection: null },
};
const membership = (values, jobStatus = OPEN_STATUS) => ({
  page: 0,
  pageSize: 200,
  total: values.length,
  items: values.map((packageId) => ({ packageId, shortId: packageId, jobStatus })),
});

function catalogueFixture({ assignedIds, allIds = assignedIds } = {}) {
  const calls = [];
  const catalog = {
    calls,
    async packages(options) {
      calls.push({ kind: "list", ...options });
      return page(
        allIds.slice(0, options.pageSize).map(packageItem),
        allIds.length,
        options.pageSize
      );
    },
    async package(id, options) {
      calls.push({ kind: "detail", id, signal: options.signal });
      return packageItem(id);
    },
  };
  return catalog;
}

test("empty membership does not call the API", async () => {
  const catalogue = catalogueFixture({ assignedIds: [] });
  assert.equal((await loadLivePackageMetadata(catalogue, [])).size, 0);
  assert.deepEqual(catalogue.calls, []);
});

test("small membership keeps targeted reads without a catalogue probe", async () => {
  const selected = ids(11);
  const catalogue = catalogueFixture({ assignedIds: selected });
  const result = await loadLivePackageMetadata(catalogue, [...selected, selected[0]]);
  assert.equal(result.size, 11);
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, 11);
  assert.equal(catalogue.calls.filter((call) => call.kind === "list").length, 0);
});

test("bounded assigned Package summary uses two requests instead of 30 targeted reads", async () => {
  const selected = ids(30);
  const catalogue = catalogueFixture({ assignedIds: selected, allIds: ids(60) });
  const result = await loadLivePackageMetadata(catalogue, [...selected, "pkg-0"]);
  assert.equal(result.size, 30);
  assert.deepEqual(
    catalogue.calls.map((call) => [call.kind, call.pageSize, call.hasPipeline]),
    [
      ["list", 1, true],
      ["list", 60, true],
    ]
  );
  assert.equal(result.get("pkg-29").severity, "18446744073709551614");
});

test("large assigned catalogue does not download 200 unrelated descriptions", async () => {
  const selected = ids(30);
  const catalogue = catalogueFixture({ assignedIds: selected, allIds: ids(500) });
  const result = await loadLivePackageMetadata(catalogue, selected);
  assert.equal(result.size, selected.length);
  assert.deepEqual(
    catalogue.calls.filter((call) => call.kind === "list").map((c) => c.pageSize),
    [1]
  );
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, selected.length);
});

test("more than one bulk page of member IDs skips the summary probe entirely", async () => {
  const selected = ids(201);
  const catalogue = catalogueFixture({ assignedIds: selected });
  const result = await loadLivePackageMetadata(catalogue, selected);
  assert.equal(result.size, 201);
  assert.equal(catalogue.calls.filter((call) => call.kind === "list").length, 0);
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, 201);
});

test("targeted fallback never exceeds six concurrent metadata reads", async () => {
  const selected = ids(90);
  let active = 0;
  let peak = 0;
  const catalogue = {
    async package(id) {
      active++;
      peak = Math.max(peak, active);
      await Promise.resolve();
      active--;
      return packageItem(id);
    },
  };
  assert.equal((await loadLivePackageMetadata(catalogue, selected)).size, 90);
  assert.equal(peak, 6);
});

test("a repeated read always uses fresh metadata without a cross-refresh cache", async () => {
  const selected = ids(20);
  const catalogue = catalogueFixture({ assignedIds: selected });
  await loadLivePackageMetadata(catalogue, selected);
  await loadLivePackageMetadata(catalogue, selected);
  assert.equal(catalogue.calls.filter((call) => call.kind === "list").length, 4);
});

test("an undercounted subscription projection falls back to exact Package reads", async () => {
  const selected = ids(15);
  const catalogue = catalogueFixture({ assignedIds: selected, allIds: ids(10) });
  const result = await loadLivePackageMetadata(catalogue, selected);
  assert.equal(result.size, 15);
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, 15);
});

test("missing membership in a complete summary falls back without mixing metadata sources", async () => {
  const selected = ids(12);
  const catalogue = catalogueFixture({ assignedIds: selected, allIds: [...ids(11), "unrelated"] });
  const result = await loadLivePackageMetadata(catalogue, selected);
  assert.equal(result.size, 12);
  assert.equal(catalogue.calls.filter((call) => call.kind === "list").length, 2);
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, 12);
});

test("a changing summary count reuses only targeted metadata, never a mixed page", async () => {
  const selected = ids(16);
  const catalogue = catalogueFixture({ assignedIds: selected });
  let reads = 0;
  catalogue.packages = async ({ pageSize }) => {
    reads++;
    return page(
      ids(reads === 1 ? 16 : 17)
        .slice(0, pageSize)
        .map(packageItem),
      reads === 1 ? 16 : 17,
      pageSize
    );
  };
  const result = await loadLivePackageMetadata(catalogue, selected);
  assert.equal(result.size, 16);
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, 16);
});

test("invalid duplicate or missing list identities fail closed", async () => {
  const selected = ids(12);
  const catalogue = catalogueFixture({ assignedIds: selected });
  catalogue.packages = async ({ pageSize }) =>
    page(
      pageSize === 1 ? [packageItem(selected[0])] : Array(12).fill(packageItem(selected[0])),
      12,
      pageSize
    );
  await assert.rejects(loadLivePackageMetadata(catalogue, selected), /duplicate identifier/);
});

test("invalid first-page shape fails rather than inventing an empty Package list", async () => {
  const catalogue = catalogueFixture({ assignedIds: ids(12) });
  catalogue.packages = async () => page([], 12, 1);
  await assert.rejects(loadLivePackageMetadata(catalogue, ids(12)), /inconsistent first page/);
});

test("a failed optional list request cannot publish a successful empty catalogue", async () => {
  const catalogue = catalogueFixture({ assignedIds: ids(12) });
  catalogue.packages = async () => {
    throw new Error("Catalogue unavailable");
  };
  await assert.rejects(loadLivePackageMetadata(catalogue, ids(12)), /Catalogue unavailable/);
});

test("aborted summary probing never falls through to targeted reads", async () => {
  const selected = ids(20);
  const controller = new AbortController();
  const catalogue = catalogueFixture({ assignedIds: selected });
  catalogue.packages = async () => {
    controller.abort();
    return page([packageItem(selected[0])], selected.length, 1);
  };
  await assert.rejects(
    loadLivePackageMetadata(catalogue, selected, { signal: controller.signal }),
    {
      name: "AbortError",
    }
  );
  assert.deepEqual(catalogue.calls, []);
});

test("an abort during the full summary page cannot publish stale metadata", async () => {
  const selected = ids(20);
  const controller = new AbortController();
  const catalogue = catalogueFixture({ assignedIds: selected });
  catalogue.packages = async ({ pageSize }) => {
    if (pageSize > 1) controller.abort();
    return page(selected.slice(0, pageSize).map(packageItem), selected.length, pageSize);
  };
  await assert.rejects(
    loadLivePackageMetadata(catalogue, selected, { signal: controller.signal }),
    {
      name: "AbortError",
    }
  );
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, 0);
});

test("real catalogue normalization and paging preserve exact Severity and assigned filtering", async () => {
  const selected = ids(24);
  const requests = [];
  const catalogue = createCatalogueService({
    async request(path, { query }) {
      requests.push({ path, ...query });
      assert.equal(path, "/v1/packages");
      assert.equal(query.hasPipeline, true);
      return {
        items: selected.slice(0, query.pageSize).map((id) => ({
          id,
          severity: "18446744073709551614",
          metaData: { shortId: id, title: `Title ${id}` },
          hasPipeline: true,
          pipelineBindings: [{ id: `${id}-binding`, pipelineId: "enc" }],
        })),
        totalCount: selected.length,
        page: query.page,
        pageSize: query.pageSize,
      };
    },
  });
  const result = await loadLivePackageMetadata(catalogue, selected);
  assert.equal(result.get("pkg-3").severity, "18446744073709551614");
  assert.equal(result.get("pkg-3").title, "Title pkg-3");
  assert.deepEqual(result.get("pkg-3").pipelineIds, ["enc"]);
  assert.equal(result.get("pkg-3").status, "Assigned");
  assert.deepEqual(
    requests.map((request) => request.pageSize),
    [1, 24]
  );
});

test("bulk metadata hydration observes authoritative Job status on reload", async () => {
  const selected = ids(20);
  const catalogue = catalogueFixture({ assignedIds: selected });
  catalogue.workspacePackages = async () => membership(selected);
  const adapter = createLiveJobServiceAdapter({ catalogue });
  const workspace = { pipelineId: "enc", workspaceId: "east", pipelineName: "ENC", name: "East" };
  adapter.setWorkspaces([workspace]);
  await adapter.loadJobs();
  catalogue.workspacePackages = async () =>
    membership(selected, {
      status: "done",
      revision: "C".repeat(64),
      updatedAtUtc: "2026-12-09T10:00:00Z",
      updatedBy: "B123456",
      qc: { status: "pending", updatedAtUtc: null, updatedBy: null, rejection: null },
    });
  const second = await adapter.loadJobs();
  assert.equal(second.jobs[0].status, "done");
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, 0);
});

test("summary hydration preserves separate Jobs for a Package shared across Workspaces", async () => {
  const selected = ids(20);
  const catalogue = catalogueFixture({ assignedIds: selected });
  catalogue.workspacePackages = async (_pipelineId, _workspaceId) => membership(selected);
  const adapter = createLiveJobServiceAdapter({ catalogue });
  adapter.setWorkspaces([
    { pipelineId: "enc", workspaceId: "west", pipelineName: "ENC", name: "West" },
    { pipelineId: "enc", workspaceId: "east", pipelineName: "ENC", name: "East" },
  ]);
  const result = await adapter.loadJobs();
  assert.equal(result.jobs.length, 40);
  assert.equal(result.jobs.filter((job) => job.packageId === "pkg-0").length, 2);
  assert.equal(catalogue.calls.filter((call) => call.kind === "list").length, 2);
  assert.equal(catalogue.calls.filter((call) => call.kind === "detail").length, 0);
});

test("Bulk and targeted metadata preserve the fields required by Package information", async () => {
  const selected = ids(12);
  const records = selected.map((id) => ({
    id,
    metaData: { shortId: id, title: `Title ${id}`, source: "Publication" },
    category: "NM",
    severity: "9007199254740993",
    descriptions: [{ language: "en", description: "<p>Full description</p>" }],
    charts: [{ chartNumber: "123", internationalNumber: "456" }],
  }));
  const requests = [];
  const catalogue = createCatalogueService({
    async request(path, { query }) {
      requests.push(path);
      if (path === "/v1/packages") {
        return {
          items: records.slice(0, query.pageSize),
          totalCount: records.length,
          page: query.page,
          pageSize: query.pageSize,
        };
      }
      return records.find((item) => path === `/v1/packages/${item.id}`);
    },
  });
  const fromList = await loadLivePackageMetadata(catalogue, selected);
  const fromDetails = await loadLivePackageMetadata(catalogue, [selected[0]]);
  const item = fromList.get(selected[0]);
  assert.deepEqual(item, fromDetails.get(selected[0]));
  assert.equal(item.title, `Title ${selected[0]}`);
  assert.equal(item.category, "NM");
  assert.equal(item.severity, "9007199254740993");
  assert.deepEqual(item.descriptionEntries, [
    { language: "en", description: "<p>Full description</p>" },
  ]);
  assert.equal(item.nauticalCharts, "123 / 456");
  assert.equal(item.publication, "Publication");
  assert.deepEqual(requests, ["/v1/packages", "/v1/packages", `/v1/packages/${selected[0]}`]);
});

test("Metadata protection matches only authoritative details and retires when the bulk projection catches up", async (t) => {
  const { createPackageMetadataGuard } =
    await import("../../../shared/domain/packageMetadataProjection.js");
  const guard = createPackageMetadataGuard();
  const members = Array.from({ length: 12 }, (_, index) => `pkg-${index}`);
  const timestamp = "2026-12-01T10:00:00.1234567Z";
  const item = (title, severity, lastUpdatedUtc = timestamp, extras = {}) => ({
    id: members[0],
    title,
    severity,
    lastUpdatedUtc,
    ...extras,
  });
  const old = item("Old projection", "0");
  const receipt = item("Saved title", "18446744073709551614");
  const external = item("Different user's title", "9007199254740993");
  const reverted = item("Old projection", "0", "2026-12-01T10:00:00.1234568Z");
  let projection = old;
  let authoritative = receipt;
  let fail = false;
  const calls = [];
  const catalogue = {
    async packages({ pageSize }) {
      calls.push(["list", pageSize]);
      return {
        total: members.length,
        page: 0,
        items: [projection, ...members.slice(1).map((id) => ({ id }))].slice(0, pageSize),
      };
    },
    async package(id) {
      calls.push(["detail", id]);
      if (fail) throw new Error("Readback unavailable");
      return { id, ...authoritative };
    },
  };
  guard.confirm(receipt);
  const read = () =>
    loadLivePackageMetadata(catalogue, [...members, members[0]], {
      metadataGuard: guard,
    });
  assert.equal((await read()).get(members[0]).title, receipt.title);
  assert.equal(guard.pending(members[0]), true);
  authoritative = external;
  projection = receipt;
  assert.equal((await read()).get(members[0]).title, external.title);
  assert.equal(guard.pending(members[0]), true, "Equal timestamps are insufficient");
  fail = true;
  await assert.rejects(read(), /Could not verify changed Package metadata/);
  assert.equal(guard.pending(members[0]), true);
  fail = false;
  projection = external;
  assert.equal((await read()).get(members[0]).severity, external.severity);
  assert.equal(guard.pending(members[0]), false);
  projection = reverted;
  assert.equal((await read()).get(members[0]).severity, "0");
  assert.deepEqual(calls, [
    ["list", 1],
    ["list", 12],
    ["detail", members[0]],
    ["list", 1],
    ["list", 12],
    ["detail", members[0]],
    ["list", 1],
    ["list", 12],
    ["detail", members[0]],
    ["list", 1],
    ["list", 12],
    ["detail", members[0]],
    ["list", 1],
    ["list", 12],
  ]);
  t.diagnostic(
    "Each guarded bulk refresh: 2 existing list GETs plus 1 detail GET for the affected canonical ID; after proof of catch-up: 2 list GETs, 0 details."
  );
});

test("Bulk and targeted reads protect ordered descriptions with equal scalars and timestamps", async (t) => {
  const { createPackageMetadataGuard, mergeJobPackageMetadata } =
    await import("../../../shared/domain/packageMetadataProjection.js");
  const guard = createPackageMetadataGuard();
  const members = ids(12);
  const target = members[0];
  const html = "<b>Stored</b>\r\n";
  const entry = (language) => ({ language, description: html });
  const item = (descriptions) => ({
    id: target,
    title: "Same title",
    severity: "0",
    lastUpdatedUtc: "2026-12-01T10:00:00.1234567Z",
    descriptionEntries: descriptions,
    details: html,
  });
  const receipt = item([entry("en"), entry(null)]);
  const external = item([entry(null), entry("en")]);
  let projection = receipt;
  let authoritative = external;
  const calls = [];
  const catalogue = {
    async packages({ pageSize }) {
      calls.push(["list", pageSize]);
      return {
        total: members.length,
        page: 0,
        items: [projection, ...members.slice(1).map((id) => ({ id }))].slice(0, pageSize),
      };
    },
    async package(id) {
      calls.push(["detail", id]);
      return structuredClone(authoritative);
    },
  };
  guard.confirm(receipt);
  const jobs = [
    { id: "job-east", status: "Open" },
    { id: "job-west", status: "Done" },
  ].map((job) => ({ ...job, packageId: target, workspaceId: job.id, geometry: null }));
  assert.deepEqual(
    jobs.map((job) => {
      const next = mergeJobPackageMetadata(job, receipt);
      return [next.id, next.status, next.workspaceId, next.geometry, next.descriptionEntries];
    }),
    jobs.map((job) => [job.id, job.status, job.workspaceId, null, receipt.descriptionEntries])
  );

  const bulk = () => loadLivePackageMetadata(catalogue, members, { metadataGuard: guard });
  assert.deepEqual((await bulk()).get(target).descriptionEntries, external.descriptionEntries);
  assert.equal(
    guard.pending(target),
    true,
    "Identical display text and scalars cannot prove catch-up"
  );
  projection = structuredClone(external);
  assert.deepEqual((await bulk()).get(target).descriptionEntries, external.descriptionEntries);
  assert.equal(
    guard.pending(target),
    false,
    "Fresh arrays with equal ordered values can retire a guard"
  );
  await bulk();
  authoritative = receipt;
  const targeted = await loadLivePackageMetadata(catalogue, [target, target], {
    metadataGuard: guard,
  });
  assert.deepEqual(targeted.get(target).descriptionEntries, receipt.descriptionEntries);
  assert.deepEqual(calls, [
    ["list", 1],
    ["list", 12],
    ["detail", target],
    ["list", 1],
    ["list", 12],
    ["detail", target],
    ["list", 1],
    ["list", 12],
    ["detail", target],
  ]);
  t.diagnostic(
    "Description-only Main Map guard: 2 list GETs plus 1 detail GET until catch-up; 2 list GETs and 0 details thereafter. Duplicated targeted membership uses 1 detail GET."
  );
});

test("Existing targeted metadata loads reuse their single detail and skip Packages outside scope", async () => {
  const { createPackageMetadataGuard } =
    await import("../../../shared/domain/packageMetadataProjection.js");
  const guard = createPackageMetadataGuard();
  guard.confirm({ id: "A", title: "Receipt" });
  const calls = [];
  const catalogue = {
    async package(id) {
      calls.push(id);
      return { id, title: "External" };
    },
  };
  await loadLivePackageMetadata(catalogue, ["B"], { metadataGuard: guard });
  const result = await loadLivePackageMetadata(catalogue, ["A", "A"], { metadataGuard: guard });
  assert.equal(result.get("A").title, "External");
  assert.deepEqual(calls, ["B", "A"]);
});

test("A second receipt retires older detail publication while a projection check is in flight", async () => {
  const { createPackageMetadataGuard } =
    await import("../../../shared/domain/packageMetadataProjection.js");
  const guard = createPackageMetadataGuard();
  guard.confirm({ id: "A", title: "First receipt" });
  let complete;
  const older = guard.reconcile(
    { id: "A", title: "Projection" },
    {
      read: () =>
        new Promise((resolve) => {
          complete = resolve;
        }),
    }
  );
  guard.confirm({ id: "A", title: "Second receipt" });
  complete({ id: "A", title: "Late older detail" });
  assert.equal((await older).item.title, "Second receipt");
  assert.equal(guard.pending("A"), true);
});
