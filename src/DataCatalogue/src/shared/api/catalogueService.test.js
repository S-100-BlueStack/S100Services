import test from "node:test";
import assert from "node:assert/strict";
import {
  createCatalogueService,
  collectPages,
  normalizePage,
  normalizePackage,
  normalizeWorkspace,
} from "./catalogueService.js";
import { createCatalogueClient } from "./catalogueClient.js";
import { resolveSourceMode } from "../config/sourceMode.js";

const OPEN_STATUS = {
  status: "open",
  revision: "A".repeat(64),
  updatedAtUtc: null,
  updatedBy: null,
  qc: { status: "notReady", updatedAtUtc: null, updatedBy: null, rejection: null },
};

const page = (items, totalCount = items.length) => ({ items, page: 1, pageSize: 25, totalCount });

test("source choice defaults deterministically to mock and rejects unknown modes", () => {
  assert.equal(resolveSourceMode(), "mock");
  assert.equal(resolveSourceMode("live"), "live");
  for (const value of ["http", "LIVE", null, ""]) assert.throws(() => resolveSourceMode(value));
});

test("Package ID, short ID and GlobalID are separate; null fields and source HTML remain data", () => {
  const item = normalizePackage({
    id: "p",
    metaData: { shortId: "NM1000", title: "Notice" },
    geometryRef: { featureClass: "AOI", globalId: "g" },
    severity: "9007199254740993",
    descriptions: [{ language: "da", description: "<script>source</script>" }],
  });
  assert.equal(item.packageId, "p");
  assert.equal(item.shortId, "NM1000");
  assert.equal(item.geometryRef.globalId, "g");
  assert.equal(item.geometry, null);
  assert.equal(item.createdAt, null);
  assert.equal(item.category, null);
  assert.match(item.details, /<script>/);
  assert.equal(item.severity, "9007199254740993");
  assert.throws(() => normalizePackage({}), /identifier/);
});

test("Live Package list identity is shortId and never a Package name or fileName", () => {
  const item = normalizePackage({
    id: "canonical-package-id",
    fileName: "file-name-that-must-not-be-the-label",
    metaData: { shortId: "NM1000", title: "An optional description" },
  });
  assert.equal(item.name, "NM1000");
  assert.equal(item.packageId, "canonical-package-id");
  assert.equal(item.title, "An optional description");
  assert.equal(normalizePackage({ id: "fallback-id", fileName: "wrong" }).name, "fallback-id");
});

test("Workspace ownership is preserved without becoming workflow status", () => {
  const a = normalizeWorkspace({ id: "w", owner: "alice" }, "p");
  const b = normalizeWorkspace({ id: "w", owner: "alice" }, "q");
  assert.notEqual(a.key, b.key);
  assert.equal(a.owner, "alice");
  assert.equal(a.status, undefined);
});

test("Workspace summaries distinguish unassigned, unknown and an owned Workspace with no claim time", () => {
  const normalize = (value) => normalizeWorkspace({ id: "w", ...value }, "p");
  const lockedAtUtc = "2026-11-27T08:30:00.1234567+00:00";
  assert.equal(normalize({ owner: null, lockedAtUtc }).owner, null);
  assert.equal(normalize({ owner: null, lockedAtUtc }).lockedAtUtc, null);
  for (const owner of [undefined, "", " ", 42, {}, "alice\n"]) {
    assert.equal(normalize({ owner, lockedAtUtc }).owner, undefined);
    assert.equal(normalize({ owner, lockedAtUtc }).lockedAtUtc, null);
  }
  const owner = "PROD\\Ægir";
  assert.equal(normalize({ owner, lockedAtUtc }).owner, owner);
  assert.equal(normalize({ owner, lockedAtUtc }).lockedAtUtc, lockedAtUtc);
  for (const unavailable of [
    undefined,
    "2026-11-27",
    "2026-11-27T08:30:00",
    "2026-02-30T08:30:00Z",
    "2026-11-27T24:00:00Z",
    "2026-11-27T08:30:00+01:00",
    {},
  ]) {
    const workspace = normalize({ owner, lockedAtUtc: unavailable });
    assert.equal(workspace.owner, owner);
    assert.equal(workspace.lockedAtUtc, null);
  }
});

test("package paging converts zero-based UI pages and sends only supported server filters", async () => {
  let captured;
  const service = createCatalogueService({
    request: async (path, options) => {
      captured = { path, options };
      return { ...page([], 0), page: 3 };
    },
  });
  const result = await service.packages({
    page: 2,
    pageSize: 25,
    category: "cat",
    hasPipeline: false,
    pipelineId: "pipe",
  });
  assert.equal(result.page, 2);
  assert.deepEqual(captured.options.query, {
    page: 3,
    pageSize: 25,
    category: "cat",
    hasPipeline: false,
    pipelineId: "pipe",
  });
  assert.equal(result.total, 0);
  await assert.rejects(service.packages({ pageSize: 201 }), /pageSize/);
});

test("malformed or missing pages fail instead of appearing empty", () => {
  for (const value of [
    null,
    [],
    { ...page([]), page: 0 },
    { ...page([]), pageSize: 0 },
    { ...page([]), totalCount: -1 },
    page([{}], 0),
  ])
    assert.throws(() => normalizePage(value));
});

test("collectPages reads all pages and rejects inconsistent totals and repeated identities", async () => {
  assert.deepEqual(
    await collectPages(async ({ page: index }) => ({
      items: [{ id: String(index) }],
      page: index,
      pageSize: 1,
      total: 2,
    })),
    [{ id: "0" }, { id: "1" }]
  );
  await assert.rejects(
    collectPages(async ({ page: index }) => ({
      items: [{ id: "same" }],
      page: index,
      pageSize: 1,
      total: 2,
    })),
    /Duplicate/
  );
  await assert.rejects(
    collectPages(async ({ page: index }) => ({
      items: [{ id: String(index) }],
      page: index,
      pageSize: 1,
      total: index + 2,
    })),
    /changed/
  );
  await assert.rejects(
    collectPages(async () => ({ items: [], page: 0, pageSize: 200, total: 1 })),
    /complete/
  );
});

test("routes encode opaque identifiers and bindings validate package and Pipeline uniqueness", async () => {
  const requests = [];
  const service = createCatalogueService({
    request: async (path, options) => {
      requests.push({ path, options });
      if (path.endsWith("/packages"))
        return page([{ packageId: "p", shortId: "NM", jobStatus: OPEN_STATUS }]);
      return [{ id: "binding", packageId: "p", pipelineId: "q", workspaces: [{ id: "w" }] }];
    },
  });
  await service.workspacePackages("pipe/a", "work space");
  assert.equal(requests[0].path, "/v1/pipelines/pipe%2Fa/workspaces/work%20space/packages");
  assert.equal(requests[0].options.strictJsonTypes, true);
  const bindings = await service.bindings("p");
  assert.equal(bindings[0].workspaces[0].pipelineId, "q");
  await assert.rejects(service.bindings("other"), /inconsistent/);
  await service.unbind("p::q");
  assert.equal(requests.at(-1).path, "/v1/dispatcher/bindings/p%3A%3Aq");
});

test("Workspace detail preserves Esri JSON, validates identity and forwards abort ownership", async () => {
  const controller = new AbortController();
  const esriJSON = '{"rings":[]}';
  let captured;
  const service = createCatalogueService({
    request: async (path, options) => {
      captured = { path, options };
      return { workspace: { id: "work space" }, esriJSON };
    },
  });
  const detail = await service.workspace("pipe/a", "work space", { signal: controller.signal });
  assert.equal(captured.path, "/v1/pipelines/pipe%2Fa/workspaces/work%20space");
  assert.equal(captured.options.signal, controller.signal);
  assert.equal(detail.workspace.pipelineId, "pipe/a");
  assert.equal(detail.esriJSON, esriJSON);
  await assert.rejects(service.workspace("pipe/a", "other"), /different Workspace/);
});

test("live Package pages expose authoritative Pipeline assignment summaries", async () => {
  const service = createCatalogueService({
    request: async () =>
      page([
        {
          id: "p1",
          hasPipeline: true,
          pipelineBindings: [{ id: "p1::ENC", pipelineId: "ENC" }],
        },
        { id: "p2", hasPipeline: false, pipelineBindings: [], assignmentStatus: "notAssigned" },
        { id: "p4", hasPipeline: false, pipelineBindings: [], assignmentStatus: "discarded" },
        { id: "p3" },
      ]),
  });
  const result = await service.packages();
  assert.deepEqual(
    result.items.map((item) => [item.status, item.pipelineIds]),
    [
      ["Assigned", ["ENC"]],
      ["Not assigned", []],
      ["Discarded", []],
      [null, null],
    ]
  );
});

test("paged Package AOI uses the geometry route without detail reads or fabricated features", async () => {
  const calls = [];
  const aoi = {
    rings: [
      [
        [10, 54],
        [11, 54],
        [11, 55],
        [10, 55],
        [10, 54],
      ],
    ],
    spatialReference: { wkid: 4326 },
  };
  const service = createCatalogueService({
    async request(path, options) {
      calls.push({ path, options });
      return page([{ packageId: "p", shortId: "NM", aoi }]);
    },
  });
  const result = await service.packageGeometries({ page: 0, pageSize: 200 });
  assert.equal(calls[0].path, "/v1/packages/geometry");
  assert.equal(calls[0].options.query.includeDetails, false);
  assert.equal(calls[0].options.query.pageSize, 200);
  assert.equal(result.items[0].packageId, "p");
  assert.deepEqual(result.items[0].aoi, aoi);
});

test("Workspace overview uses bounded Pipeline pages and preserves nullable components", async () => {
  const calls = [];
  const abort = new AbortController();
  const service = createCatalogueService({
    async request(path, options) {
      calls.push({ path, options });
      return {
        page: 2,
        pageSize: 20,
        totalCount: 21,
        items: [
          {
            workspace: { id: "work space", displayName: "North", geometryRef: { globalId: "g" } },
            esriJSON: null,
            packages: { page: 1, pageSize: 200, totalCount: 0, items: [] },
          },
        ],
      };
    },
  });
  const result = await service.workspaceOverview({
    pipelineId: "pipe/a",
    page: 1,
    signal: abort.signal,
  });
  assert.equal(calls[0].path, "/v1/pipelines/pipe%2Fa/workspaces/overview");
  assert.deepEqual(calls[0].options.query, { page: 2, pageSize: 20, includeAoi: false });
  assert.equal(calls[0].options.strictJsonTypes, true);
  assert.equal(calls[0].options.signal, abort.signal);
  assert.equal(result.page, 1);
  assert.equal(result.total, 21);
  assert.equal(result.items[0].workspace.key, JSON.stringify(["pipe/a", "work space"]));
  assert.equal(result.items[0].workspace.geometryRef.globalId, "g");
  assert.equal(result.items[0].esriJSON, null);
  assert.deepEqual(result.items[0].packages, { items: [], page: 0, pageSize: 200, total: 0 });
  await assert.rejects(service.workspaceOverview({ pipelineId: "p", pageSize: 21 }), /pageSize/);
});

test("Workspace overview rejects missing or malformed components instead of empty data", async () => {
  let row;
  const service = createCatalogueService({
    async request() {
      return { items: [row], page: 1, pageSize: 20, totalCount: 1 };
    },
  });
  for (const invalid of [
    { workspace: { id: "w" }, packages: null },
    { workspace: { id: "w" }, esriJSON: null },
    { workspace: { id: "w" }, esriJSON: [], packages: null },
    {
      workspace: { id: "w" },
      esriJSON: null,
      packages: { items: [], page: 2, pageSize: 200, totalCount: 0 },
    },
    {
      workspace: { id: "w" },
      esriJSON: null,
      packages: { items: [{}], page: 1, pageSize: 200, totalCount: 1 },
    },
  ]) {
    row = invalid;
    await assert.rejects(service.workspaceOverview({ pipelineId: "p" }));
  }
  row = { workspace: { id: "w" }, esriJSON: null, packages: null };
  assert.equal((await service.workspaceOverview({ pipelineId: "p" })).items[0].packages, null);
});

test("collectPages continues after the embedded membership page without rereading page one", async () => {
  const calls = [];
  const first = {
    page: 0,
    pageSize: 200,
    total: 201,
    items: Array.from({ length: 200 }, (_, i) => ({ packageId: `pkg-${i}` })),
  };
  const result = await collectPages(
    async ({ page, pageSize }) => {
      calls.push({ page, pageSize });
      return { page, pageSize: 200, total: 201, items: [{ packageId: "pkg-200" }] };
    },
    { initialPage: first }
  );
  assert.equal(result.length, 201);
  assert.deepEqual(calls, [{ page: 1, pageSize: 200 }]);
  await assert.rejects(
    collectPages(
      async ({ page }) => ({
        page,
        pageSize: 200,
        total: 201,
        items: [{ packageId: "pkg-0" }],
      }),
      { initialPage: first }
    ),
    /Duplicate/
  );
  await assert.rejects(
    collectPages(
      async ({ page }) => ({
        page,
        pageSize: 200,
        total: 202,
        items: [{ packageId: "pkg-200" }],
      }),
      { initialPage: first }
    ),
    /changed/
  );
});

test("Process presentation leaves Pipeline wire contracts intact", async () => {
  const pipelineId = "Pipeline ID / 42";
  const packageId = "Package ID / 7";
  const requests = [];
  const service = createCatalogueService({
    request: async (path, options) => {
      requests.push({ path, options });
      if (path === "/v1/pipelines")
        return page([{ id: pipelineId, displayName: "Pipeline Survey" }]);
      return null;
    },
  });
  assert.deepEqual(await service.pipelines(), [
    { id: pipelineId, name: "Pipeline Survey", description: null, layerIds: [] },
  ]);
  await service.bind(packageId, pipelineId);
  await service.unbind("Pipeline binding / 42");
  assert.deepEqual(requests, [
    { path: "/v1/pipelines", options: { signal: undefined } },
    {
      path: "/v1/dispatcher/bindings",
      options: { method: "POST", signal: undefined, body: { packageId, pipelineId } },
    },
    {
      path: "/v1/dispatcher/bindings/Pipeline%20binding%20%2F%2042",
      options: { method: "DELETE", signal: undefined },
    },
  ]);
});

test("Incomplete Pipeline catalogue fails with application-owned Process wording", async () => {
  const service = createCatalogueService({
    request: async () => page([{ id: "pipe", displayName: "Pipeline Survey" }], 2),
  });
  await assert.rejects(service.pipelines(), { message: "Process catalogue is incomplete." });
});

test("Both membership routes require the same exact Compilation evidence", async () => {
  let jobStatus;
  const service = createCatalogueService({
    async request(path) {
      const row = { packageId: "package", shortId: "Short ID", jobStatus };
      return path.endsWith("/overview")
        ? {
            page: 1,
            pageSize: 20,
            totalCount: 1,
            items: [
              {
                workspace: { id: "ws" },
                esriJSON: null,
                packages: { page: 1, pageSize: 200, totalCount: 1, items: [row] },
              },
            ],
          }
        : { page: 2, pageSize: 200, totalCount: 201, items: [row] };
    },
  });
  const overview = async () =>
    (await service.workspaceOverview({ pipelineId: "enc" })).items[0].packages.items[0];
  const continuation = async () =>
    (await service.workspacePackages("enc", "ws", { page: 1, pageSize: 200 })).items[0];
  const recorded = {
    ...OPEN_STATUS,
    updatedAtUtc: "2026-12-09T10:00:00.1234567+00:00",
    updatedBy: "PROD\\B123456",
  };
  for (const [wire, status] of [
    [OPEN_STATUS, "todo"],
    [recorded, "todo"],
    [
      {
        ...recorded,
        status: "done",
        qc: { status: "pending", updatedAtUtc: null, updatedBy: null, rejection: null },
      },
      "done",
    ],
    [
      {
        ...recorded,
        status: "noUpdate",
        qc: { status: "pending", updatedAtUtc: null, updatedBy: null, rejection: null },
      },
      "noUpdate",
    ],
  ]) {
    jobStatus = wire;
    assert.deepEqual((await overview()).jobStatus, { ...wire, status });
    assert.deepEqual(await overview(), await continuation());
  }
  const compilationEventId = "70d275eb-bd00-4b88-81d1-e39803631223";
  jobStatus = { ...recorded, compilationEventId: compilationEventId.toUpperCase() };
  assert.deepEqual((await overview()).jobStatus, {
    ...recorded,
    compilationEventId,
    status: "todo",
  });
  assert.deepEqual(await overview(), await continuation());
  for (const optional of [null, 42, "not-a-guid", "00000000-0000-0000-0000-000000000000"]) {
    jobStatus = { ...recorded, compilationEventId: optional };
    assert.deepEqual((await overview()).jobStatus, { ...recorded, status: "todo" });
    assert.deepEqual(await overview(), await continuation());
  }
  jobStatus = { ...OPEN_STATUS, compilationEventId };
  assert.deepEqual((await continuation()).jobStatus, { ...OPEN_STATUS, status: "todo" });
  for (const invalid of [
    undefined,
    null,
    "open",
    { ...OPEN_STATUS, qc: undefined },
    { ...OPEN_STATUS, qc: { ...OPEN_STATUS.qc, status: "pending" } },
    { ...OPEN_STATUS, status: "todo" },
    { ...OPEN_STATUS, status: "inProgress" },
    { ...OPEN_STATUS, revision: "a".repeat(64) },
    { ...OPEN_STATUS, revision: "A".repeat(64) + "\n" },
    { ...OPEN_STATUS, revision: 1 },
    { ...OPEN_STATUS, updatedBy: undefined },
    { ...OPEN_STATUS, updatedBy: 123 },
    { ...OPEN_STATUS, status: "done" },
    { ...recorded, updatedBy: " " },
    { ...recorded, updatedAtUtc: "2026-02-31T10:00:00Z" },
    { ...recorded, updatedAtUtc: "2026-12-09T11:00:00+01:00" },
    { ...recorded, updatedAtUtc: null },
  ]) {
    jobStatus = invalid;
    await assert.rejects(overview(), /invalid Compilation or QC status evidence/);
    await assert.rejects(continuation(), /invalid Compilation or QC status evidence/);
  }
});

test("QC validates the captured receipt and trims rejection reasons using .NET whitespace rules", async () => {
  const calls = [];
  const context = {
    packageId: "opaque/id",
    pipelineId: "ENC",
    workspaceId: "workspace",
    jobStatus: {
      ...OPEN_STATUS,
      status: "done",
      updatedBy: "B123456",
      updatedAtUtc: "2026-12-09T10:00:00Z",
      qc: { ...OPEN_STATUS.qc, status: "pending" },
    },
  };
  const decided = { updatedAtUtc: "2026-12-09T11:00:00Z", updatedBy: "B654321" };
  const rejected = {
    ...decided,
    status: "open",
    revision: "B".repeat(64),
    changed: true,
    qc: {
      ...decided,
      status: "notReady",
      rejection: {
        eventId: "70d275eb-bd00-4b88-81d1-e39803631223",
        reason: "\ufeffReview\nchart",
        occurredAtUtc: decided.updatedAtUtc,
        actor: decided.updatedBy,
      },
    },
  };
  let reply = rejected;
  const service = createCatalogueService({
    async request(path, { method, body }) {
      calls.push({ path, method, body });
      return reply;
    },
  });
  for (const reason of [null, "\u0085", "x".repeat(4001), "\u0085" + "😀".repeat(2000)]) {
    await assert.rejects(service.updateJobQc(context, "reject", reason));
  }
  assert.equal(calls.length, 0);
  const reason = "\u0085\ufeffReview\nchart\u2002";
  const result = await service.updateJobQc(context, "reject", reason);
  assert.equal(result.qc.rejection.reason, "\ufeffReview\nchart");
  assert.deepEqual(calls, [
    {
      path: "/v1/pipelines/ENC/workspaces/workspace/packages/opaque%2Fid/qc",
      method: "POST",
      body: { expectedRevision: context.jobStatus.revision, action: "reject", reason },
    },
  ]);
  for (const invalid of [
    { ...rejected, revision: context.jobStatus.revision },
    { ...rejected, updatedBy: "Different actor" },
    { ...rejected, qc: { ...rejected.qc, rejection: null } },
    {
      ...rejected,
      qc: { ...rejected.qc, rejection: { ...rejected.qc.rejection, reason: "Other" } },
    },
  ]) {
    reply = invalid;
    await assert.rejects(service.updateJobQc(context, "reject", reason));
  }
  const atLimit = "😀".repeat(2000);
  reply = {
    ...rejected,
    qc: { ...rejected.qc, rejection: { ...rejected.qc.rejection, reason: atLimit } },
  };
  assert.equal(
    (await service.updateJobQc(context, "reject", atLimit)).qc.rejection.reason,
    atLimit
  );
  reply = {
    ...context.jobStatus,
    revision: "B".repeat(64),
    changed: true,
    qc: { ...decided, status: "approved", rejection: null },
  };
  assert.equal((await service.updateJobQc(context, "approve")).qc.updatedBy, decided.updatedBy);
  reply.updatedBy = decided.updatedBy;
  await assert.rejects(service.updateJobQc(context, "approve"), /invalid QC receipt/);
});

test("batch transport preserves canonical IDs and ordinary Package normalization", async () => {
  const values = ["0", "null", "9007199254740993", "18446744073709551614", "18446744073709551615"];
  const ids = ["Case", "case", "élève/?# 🚢", "\uFEFFvalid", "x".repeat(200)];
  const rawRows = ids.map((id, index) => {
    const item = {
      id,
      category: "GeneralSubmission",
      metaData: { shortId: "Short", title: "Title", source: "Original", refId: "Reference" },
      lastUpdatedUtc: "2026-12-11T08:00:00Z",
      hasPipeline: index !== 1,
      pipelineBindings:
        index === 1
          ? []
          : [
              { id: "a-binding", pipelineId: "ENC" },
              { id: "b-binding", pipelineId: "S-102" },
            ],
      assignmentStatus: index === 1 ? "discarded" : "assigned",
      descriptions: [
        { language: "da", description: "<p>Ændring</p>" },
        { language: null, description: "<p>Supplement</p>" },
      ],
      charts: [{ chartNumber: "123", internationalNumber: "456" }],
      severity: "SEVERITY_TOKEN",
    };
    return JSON.stringify(item).replace('"SEVERITY_TOKEN"', values[index]);
  });
  const calls = [];
  const { signal } = new AbortController();
  const service = createCatalogueService(
    createCatalogueClient({
      baseUrl: "/private-api",
      credentials: "include",
      async fetchImpl(url, options) {
        calls.push({ url, options });
        let text;
        if (url.endsWith("/batch")) {
          text = `{"items":[${[...rawRows].reverse()}],"missingPackageIds":[]}`;
        } else if (url.includes("?")) {
          text = `{"items":[${rawRows}],"totalCount":5,"page":1,"pageSize":5}`;
        } else {
          text = rawRows[ids.indexOf(decodeURIComponent(url.split("/").at(-1)))];
        }
        return new Response(text, { headers: { "Content-Type": "application/json" } });
      },
    })
  );
  const { items, missingPackageIds } = await service.packageMetadataBatch(ids, { signal });
  assert.deepEqual(missingPackageIds, []);
  const projected = await service.packages({ pageSize: 5, signal });
  for (const [index, id] of ids.entries()) {
    const single = await service.package(id, { signal });
    assert.deepEqual(
      items.find((item) => item.id === id),
      single
    );
    assert.deepEqual(projected.items[index], single);
    assert.equal(single.severity, values[index] === "null" ? null : values[index]);
  }
  const { url, options } = calls[0];
  assert.equal(url, "/private-api/v1/packages/metadata/batch");
  assert.equal(options.method, "POST");
  assert.equal(options.credentials, "include");
  assert.equal(options.signal, signal);
  assert.equal(options.headers["Content-Type"], "application/json");
  assert.deepEqual(JSON.parse(options.body), { packageIds: ids });
  assert.equal(calls.length, 7);
});

test("invalid batch inputs fail before transport", async () => {
  const service = createCatalogueService({ request: () => assert.fail("Unexpected request") });
  for (const ids of [
    null,
    [],
    Array(201).fill("a"),
    ["A", "A"],
    ["a".repeat(201)],
    [12],
    ["x::y"],
    [""],
    [" x"],
    ["x\u00A0"],
    ["x\u0085y"],
    ["x\uD800y"],
    Array(1),
  ]) {
    await assert.rejects(service.packageMetadataBatch(ids), /canonical identifier/);
  }
});

test("batch response requires a complete exact partition and normalizable items", async () => {
  const ids = ["A", "a"];
  for (const envelope of [
    null,
    undefined,
    [],
    { items: [] },
    { items: {}, missingPackageIds: ids },
    { items: [], missingPackageIds: null },
    { items: [{ id: "A" }], missingPackageIds: [] },
    { items: [{ id: "A" }, { id: "A" }], missingPackageIds: ["a"] },
    { items: [{ id: "A" }], missingPackageIds: ["A", "a"] },
    { items: [], missingPackageIds: ["A", "A"] },
    { items: [{ id: " A" }], missingPackageIds: ["a"] },
    { items: [null], missingPackageIds: ["a"] },
    { items: [{ id: "A", severity: "18446744073709551616" }], missingPackageIds: ["a"] },
    { items: [{ id: "A", hasPipeline: true }], missingPackageIds: ["a"] },
    { items: [], missingPackageIds: ["A", 0] },
    { items: [], missingPackageIds: ["A", "unrelated"] },
  ]) {
    const service = createCatalogueService({ request: async () => envelope });
    await assert.rejects(service.packageMetadataBatch(ids), { kind: "contract" });
  }
  const allMissing = { items: [], missingPackageIds: ids };
  const service = createCatalogueService({ request: async () => allMissing });
  assert.deepEqual(await service.packageMetadataBatch(ids), allMissing);
});

test("batch errors keep transport status and never issue fallback reads", async () => {
  for (const status of [400, 401, 403, 404, 405, 413, 415, 500, "network", "invalid"]) {
    let calls = 0;
    const service = createCatalogueService(
      createCatalogueClient({
        fetchImpl() {
          calls++;
          if (status === "network") throw new Error("Offline");
          if (status === "invalid") {
            return new Response("{", { headers: { "Content-Type": "application/json" } });
          }
          return Response.json({}, { status });
        },
      })
    );
    const expected =
      status === "network"
        ? { kind: "network" }
        : status === "invalid"
          ? { kind: "contract", status: 200 }
          : { kind: "http", status };
    await assert.rejects(service.packageMetadataBatch(["A", "B"]), expected);
    assert.equal(calls, 1);
  }
});

test("batch checks abort before dispatch and after an ignored response abort", async () => {
  const controller = new AbortController();
  let requests = 0;
  const service = createCatalogueService({
    async request() {
      requests++;
      controller.abort();
      return { items: [{ id: "A" }], missingPackageIds: [] };
    },
  });
  for (let attempt = 0; attempt < 2; attempt++) {
    await assert.rejects(service.packageMetadataBatch(["A"], { signal: controller.signal }), {
      name: "AbortError",
    });
  }
  assert.equal(requests, 1);
});

test("cancellation during Package normalization cannot expose a batch", async () => {
  const controller = new AbortController();
  const service = createCatalogueService({
    async request() {
      return {
        items: [
          {
            id: "A",
            get severity() {
              controller.abort();
              return "9007199254740993";
            },
          },
        ],
        missingPackageIds: [],
      };
    },
  });
  await assert.rejects(service.packageMetadataBatch(["A"], { signal: controller.signal }), {
    name: "AbortError",
  });
});

test("single and batch reads reject the same out-of-range raw uint64 token", async () => {
  const item = '{"id":"A","severity":18446744073709551616}';
  const client = createCatalogueClient({
    fetchImpl: (url) =>
      new Response(url.endsWith("/batch") ? `{"items":[${item}],"missingPackageIds":[]}` : item, {
        headers: { "Content-Type": "application/json" },
      }),
  });
  const catalogue = createCatalogueService(client);
  await assert.rejects(catalogue.package("A"), /Severity exceeds uint64/);
  await assert.rejects(catalogue.packageMetadataBatch(["A"]), { kind: "contract" });
});

test("Both lean membership URLs preserve paging, polygons and full response compatibility", async () => {
  const calls = [];
  const { signal } = new AbortController();
  const esriJSON = '{"rings":[]}';
  let full = true;
  const service = createCatalogueService(
    createCatalogueClient({
      async fetchImpl(url, options) {
        calls.push(url);
        assert.equal(options.signal, signal);
        assert.equal(options.cache, "no-store");
        signal.throwIfAborted();
        const member = {
          packageId: "p",
          shortId: "NM",
          jobStatus: OPEN_STATUS,
          ...(full && { aoi: { rings: [] } }),
        };
        const items = [member];
        const packages = { items, page: 1, pageSize: 200, totalCount: 1 };
        const overview = { workspace: { id: "w ?" }, esriJSON, packages };
        return Response.json({
          items: url.includes("/overview?") ? [overview] : items,
          page: 2,
          pageSize: 10,
          totalCount: 11,
        });
      },
    })
  );
  const options = { page: 1, pageSize: 10, signal };
  const read = () =>
    Promise.all([
      service.workspaceOverview({ pipelineId: "p/a", ...options }),
      service.workspacePackages("p/a", "w ?", options),
    ]);
  const legacy = await read();
  full = false;
  const lean = await read();
  assert.deepEqual(lean, legacy);
  assert.equal(lean[0].items[0].esriJSON, esriJSON);
  assert.deepEqual(lean[0].items[0].packages.items, lean[1].items);
  for (const result of lean) {
    assert.equal(result.page, 1);
    assert.equal(result.total, 11);
  }
  const prefix = "/v1/pipelines/p%2Fa/workspaces/";
  const query = "?page=2&pageSize=10&includeAoi=false";
  const urls = [prefix + "overview" + query, prefix + "w%20%3F/packages" + query];
  assert.deepEqual(calls, [...urls, ...urls]);
});

test("Membership transport propagates cancellation without retry", async () => {
  const controller = new AbortController();
  const { signal } = controller;
  let calls = 0;
  const service = createCatalogueService(
    createCatalogueClient({
      fetchImpl(_url, options) {
        calls++;
        return new Promise((_resolve, reject) => {
          options.signal.addEventListener("abort", () => reject(options.signal.reason));
        });
      },
    })
  );
  const overview = service.workspaceOverview({ pipelineId: "p", signal });
  const members = service.workspacePackages("p", "w", { signal });
  controller.abort();
  for (const request of [overview, members]) {
    await assert.rejects(request, (error) => error === signal.reason);
  }
  assert.equal(calls, 2);
});
