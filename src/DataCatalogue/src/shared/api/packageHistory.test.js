import assert from "node:assert/strict";
import test from "node:test";
import { createCatalogueService } from "./catalogueService.js";
import { createCatalogueClient } from "./catalogueClient.js";
import { normalizePackageHistoryPage } from "./packageHistory.js";

const A = "00000000-0000-4000-8000-000000000001";
const B = "00000000-0000-4000-8000-000000000002";
const PKG = "opaque package/id";
const event = (overrides = {}) => ({
  id: A,
  eventType: "severityUpdated",
  occurredAtUtc: "2026-01-15T10:00:00.1234567+00:00",
  actor: null,
  pipelineId: null,
  pipelineName: null,
  severity: "18446744073709551615",
  ...overrides,
});
const page = (items, nextBefore = null) => ({
  contractVersion: 5,
  packageId: PKG,
  items,
  nextBefore,
});

test("Package history uses the canonical encoded v1 route, credentials and continuation", async () => {
  const calls = [];
  const signal = new AbortController().signal;
  const client = createCatalogueClient({
    baseUrl: "/api",
    credentials: "include",
    async fetchImpl(url, options) {
      calls.push({ url, options });
      return new Response(JSON.stringify(page([event()], A)), {
        headers: { "Content-Type": "application/json" },
      });
    },
  });
  const service = createCatalogueService(client);
  const result = await service.packageHistory(PKG, { pageSize: 1, before: B, signal });
  assert.equal(
    calls[0].url,
    `/api/v1/packages/opaque%20package%2Fid/history?pageSize=1&before=${B}&contractVersion=5`
  );
  assert.equal(calls[0].options.credentials, "include");
  assert.equal(calls[0].options.signal, signal);
  assert.equal(calls[0].options.method, "GET");
  assert.equal(result.items[0].severity, "18446744073709551615");
  assert.equal(result.nextBefore, A);
  await assert.rejects(service.packageHistory(PKG, { pageSize: 101 }), /pageSize/);
  await assert.rejects(service.packageHistory(PKG, { before: "invalid" }), /continuation/);
  assert.equal(calls.length, 1);
});

test("Package history accepts an explicit empty page but rejects invalid or mismatched responses", () => {
  assert.deepEqual(normalizePackageHistoryPage(page([]), PKG, 50), { items: [], nextBefore: null });
  for (const invalid of [
    null,
    {},
    { ...page([]), packageId: "other" },
    { packageId: PKG, items: [] },
    page([event(), event()]),
    page([event()], B),
    page([], A),
    page([event({ occurredAtUtc: "2026-01-15T10:00:00" })]),
    page([event({ eventType: "unknown" })]),
    page([event({ eventType: "pipelineAssigned", severity: null })]),
    page([event({ severity: "18446744073709551616" })]),
    page([event(), event({ id: B, occurredAtUtc: "2026-01-16T10:00:00Z" })]),
  ])
    assert.throws(() => normalizePackageHistoryPage(invalid, PKG, 2));
  assert.throws(() => normalizePackageHistoryPage(page([event()]), PKG, 50, A));
});

test("Binding history retains the backend pipeline identity without claiming Workspace context", () => {
  const result = normalizePackageHistoryPage(
    page([
      event({
        eventType: "pipelineUnassigned",
        severity: null,
        pipelineId: "pipeline-id",
        pipelineName: "ENC",
        actor: null,
      }),
    ]),
    PKG,
    50
  );
  assert.equal(result.items[0].pipelineId, "pipeline-id");
  assert.equal(result.items[0].pipelineName, "ENC");
  assert.equal(result.items[0].actor, null);
  assert.equal(result.items[0].workspaceId, undefined);
});

test("History normalization preserves recorded actor identities and does not invent missing ones", () => {
  for (const actor of ["PROD\\B123456", "System", null, undefined]) {
    const result = normalizePackageHistoryPage(page([event({ actor })]), PKG, 50);
    assert.equal(result.items[0].actor, actor ?? null);
  }
  assert.throws(() => normalizePackageHistoryPage(page([event({ actor: " " })]), PKG, 50));
});

test("Committed binding comments retain plain text, recorded actor and Workstream context", () => {
  const comment = event({
    eventType: "bindingCommentAdded",
    pipelineId: "enc",
    pipelineName: "ENC",
    severity: null,
    actor: "PROD\\B123456",
    commentText: "First line\n<img src=x onerror=alert(1)>",
  });
  const history = normalizePackageHistoryPage(page([comment]), PKG, 50);
  assert.equal(history.items[0].commentText, comment.commentText);
  assert.equal(history.items[0].actor, comment.actor);
  assert.equal(history.items[0].pipelineId, comment.pipelineId);
  for (const invalid of [
    { ...comment, commentText: null },
    { ...comment, pipelineId: null },
    { ...comment, actor: null },
    event({ commentText: "not a binding comment" }),
  ]) {
    assert.throws(() => normalizePackageHistoryPage(page([invalid]), PKG, 50));
  }
});

test("Metadata history preserves raw before and after values and rejects malformed changes", () => {
  const change = {
    field: "metaData.title",
    previousValueAvailable: true,
    before: " <b>Old</b> ",
    after: null,
  };
  const entry = event({
    eventType: "metadataUpdated",
    actor: "PROD\\B123456",
    severity: null,
    editOperationId: B,
    changes: [change],
  });
  assert.deepEqual(normalizePackageHistoryPage(page([entry]), PKG, 50).items[0].changes, [change]);
  for (const invalid of [
    { ...entry, editOperationId: A },
    { ...entry, editOperationId: "invalid" },
    { ...entry, actor: null },
    { ...entry, changes: [change, change] },
    { ...entry, changes: [{ ...change, field: "severity" }] },
    { ...entry, changes: [{ ...change, previousValueAvailable: false }] },
    { ...entry, changes: [{ ...change, after: 12 }] },
    { ...entry, changes: [{ ...change, after: change.before }] },
  ])
    assert.throws(() => normalizePackageHistoryPage(page([invalid]), PKG, 50));
});

test("Severity history distinguishes a known null from unavailable and retains initial events", () => {
  for (const previousValueAvailable of [true, false]) {
    const change = {
      field: "severity",
      previousValueAvailable,
      before: null,
      after: "18446744073709551615",
    };
    assert.deepEqual(
      normalizePackageHistoryPage(page([event({ changes: [change] })]), PKG, 50).items[0].changes,
      [change]
    );
    assert.throws(() =>
      normalizePackageHistoryPage(
        page([event({ changes: [{ ...change, after: "9007199254740993" }] })]),
        PKG,
        50
      )
    );
  }
  assert.equal(normalizePackageHistoryPage(page([event()]), PKG, 50).items[0].changes, undefined);
});

test("History retains cursor casing, server row identity and sub-millisecond wire order", () => {
  const upper = "CAFE0000-0000-4000-8000-000000000001";
  const first = event({ id: upper, occurredAtUtc: "2026-01-15T10:00:00.1234567Z" });
  const second = event({ id: B, occurredAtUtc: "2026-01-15T10:00:00.1234566+00:00" });
  const result = normalizePackageHistoryPage(page([first], upper), PKG, 1);
  assert.equal(result.items[0].id, upper);
  assert.equal(result.nextBefore, upper);
  assert.deepEqual(
    normalizePackageHistoryPage(page([first, second]), PKG, 2).items.map(({ id }) => id),
    [upper, B]
  );
  assert.throws(() => normalizePackageHistoryPage(page([second, first]), PKG, 2));
  assert.throws(() => normalizePackageHistoryPage(page([first]), PKG, 2, upper.toLowerCase()));
  assert.throws(() =>
    normalizePackageHistoryPage(page([event({ occurredAtUtc: "2026-02-31T10:00:00Z" })]), PKG, 1)
  );
});

test("Version 5 History refuses legacy and malformed empty envelopes", async () => {
  for (const contractVersion of [undefined, 1, 2, 3, 4, "5", 6]) {
    const replies = [];
    const catalogue = createCatalogueService({
      async request(path, { query }) {
        replies.push([path, query.contractVersion]);
        return { ...page([]), contractVersion };
      },
    });
    await assert.rejects(catalogue.packageHistory(PKG), /invalid Package history/);
    assert.deepEqual(replies, [[`/v1/packages/${encodeURIComponent(PKG)}/history`, 5]]);
  }
});

test("Description History keeps exact bounded snapshots and rejects malformed associations", () => {
  const entry = event({
    eventType: "descriptionsUpdated",
    actor: "PROD\\B123456",
    severity: null,
    editOperationId: B,
  });
  const before = [
    { language: null, description: " <b>One</b>\r\n" },
    { language: "", description: "Another\t🚢" },
  ];
  const change = { previousValueAvailable: true, before, after: [] };
  for (const descriptionChange of [
    change,
    { previousValueAvailable: false, before: null, after: before },
    { previousValueAvailable: true, before: null, after: before },
    { previousValueAvailable: true, before: [], after: before },
  ]) {
    const [item] = normalizePackageHistoryPage(
      page([{ ...entry, descriptionChange }]),
      PKG,
      50
    ).items;
    assert.deepEqual(item.descriptionChange, descriptionChange);
    assert.equal(item.editOperationId, B);
  }
  for (const invalid of [
    { ...entry },
    { ...entry, descriptionChange: { ...change, previousValueAvailable: false } },
    { ...entry, descriptionChange: { ...change, previousValueAvailable: "true" } },
    { ...entry, descriptionChange: { ...change, before: undefined } },
    { ...entry, descriptionChange: { ...change, after: null } },
    { ...entry, descriptionChange: { ...change, after: [{ description: "Missing language" }] } },
    { ...entry, descriptionChange: { ...change, after: Array(17).fill(before[0]) } },
    {
      ...entry,
      descriptionChange: { ...change, after: [{ language: null, description: "x".repeat(9000) }] },
    },
    {
      ...entry,
      descriptionChange: { ...change, before: [{ language: null, description: "\ud800" }] },
    },
    { ...entry, descriptionChange: change, changes: [] },
    { ...entry, descriptionChange: change, operationId: B },
    { ...entry, descriptionChange: change, actor: null },
    { ...entry, descriptionChange: change, pipelineId: "ENC" },
    { ...entry, descriptionChange: change, commentText: "Binding comment" },
    { ...entry, descriptionChange: change, severity: "0" },
    { ...entry, descriptionChange: change, editOperationId: A },
    { ...entry, descriptionChange: change, editOperationId: undefined },
    event({ descriptionChange: change }),
  ]) {
    assert.throws(
      () => normalizePackageHistoryPage(page([invalid]), PKG, 50),
      /invalid Package history/
    );
  }
});

test("Description History rejects impossible UTF-8 bytes in either snapshot", () => {
  const atBound = [{ language: null, description: "🚢".repeat(2039) }];
  const tooLarge = [{ language: null, description: "🚢".repeat(3000) }];
  const descriptionEvent = (before, after) =>
    event({
      eventType: "descriptionsUpdated",
      severity: null,
      actor: "PROD\\B123456",
      editOperationId: B,
      descriptionChange: { previousValueAvailable: true, before, after },
    });

  assert.equal(Buffer.byteLength(JSON.stringify(tooLarge), "utf8"), 12036);
  for (const entry of [descriptionEvent(tooLarge, []), descriptionEvent(null, tooLarge)]) {
    assert.throws(
      () => normalizePackageHistoryPage(page([entry]), PKG, 50),
      /invalid Package history/
    );
  }
  // The lexical byte boundary exercises the client lower bound independently of Web JSON escaping.
  assert.deepEqual(
    normalizePackageHistoryPage(page([descriptionEvent(null, atBound)]), PKG, 50).items[0]
      .descriptionChange.after,
    atBound
  );
});

test("History v5 accepts mixed geometry evidence and retains legacy rows with equal-count changes", async () => {
  const pointSummary = {
    present: true,
    featureCount: 1,
    partCount: 0,
    positionCount: 1,
    geometryTypes: ["point"],
  };
  const coverage = {
    present: true,
    featureCount: 1,
    partCount: 1,
    positionCount: 5,
    geometryTypes: ["polygon"],
  };
  const change = {
    field: "detailedGeometry.points",
    mode: "replace",
    before: pointSummary,
    after: pointSummary,
  };
  const aoi = { field: "aoi", mode: "calculate", before: coverage, after: coverage };
  const item = {
    id: A,
    eventType: "geometryReplaced",
    occurredAtUtc: "2026-12-08T07:00:00Z",
    actor: null,
  };
  const replies = [
    { ...item, geometryChange: { groups: [aoi, change] } },
    { ...item, id: B, occurredAtUtc: "2026-12-07T07:00:00Z" },
  ];
  const service = createCatalogueService({
    async request() {
      return page(replies);
    },
  });
  const loaded = await service.packageHistory(PKG);
  assert.deepEqual(loaded.items[0].geometryChange.groups, [aoi, change]);
  assert.equal(Object.hasOwn(loaded.items[1], "geometryChange"), false);
  for (const bad of [
    { ...item, eventType: "packageCreated", geometryChange: { groups: [change] } },
    { ...item, geometryChange: null },
    ...[
      [change, aoi],
      [change, change],
      [],
      [{ ...aoi, mode: "clear" }],
      [{ ...change, mode: "calculate" }],
      [{ ...change, before: { ...pointSummary, positionCount: 2 } }],
      [{ ...change, after: { ...pointSummary, featureCount: 2 ** 31 } }],
    ].map((groups) => ({ ...item, geometryChange: { groups } })),
  ]) {
    replies[0] = bad;
    await assert.rejects(service.packageHistory(PKG), /invalid Package history/);
  }
});

test("History v5 requires contextual status transition and assignment-round evidence", () => {
  const change = {
    workspaceId: "d06434d5-2159-42d2-b9d2-70fe47537c45",
    assignmentRoundId: B,
    before: "done",
    after: "open",
    workspaceName: "Eastern Denmark",
  };
  const entry = event({
    eventType: "jobStatusChanged",
    actor: "PROD\\B123456",
    severity: null,
    pipelineId: "opaque/pipeline",
    pipelineName: "ENC",
    jobStatusChange: change,
  });
  assert.deepEqual(normalizePackageHistoryPage(page([entry]), PKG, 50).items[0], entry);
  const withoutLabel = { ...entry, jobStatusChange: { ...change, workspaceName: undefined } };
  assert.equal(
    normalizePackageHistoryPage(page([withoutLabel]), PKG, 50).items[0].jobStatusChange
      .workspaceName,
    null
  );
  for (const invalid of [
    { ...entry, actor: null },
    { ...entry, pipelineId: null },
    { ...entry, operationId: B },
    { ...entry, commentText: "not a comment" },
    { ...entry, jobStatusChange: null },
    { ...entry, jobStatusChange: { ...change, workspaceId: "workspace label" } },
    { ...entry, jobStatusChange: { ...change, assignmentRoundId: "invalid" } },
    { ...entry, jobStatusChange: { ...change, before: "todo" } },
    { ...entry, jobStatusChange: { ...change, after: "done" } },
    { ...entry, jobStatusChange: { ...change, workspaceName: 123 } },
    event({ jobStatusChange: change }),
    event({ jobStatusChange: null }),
  ]) {
    assert.throws(
      () => normalizePackageHistoryPage(page([invalid]), PKG, 50),
      /invalid Package history/
    );
  }
});

test("History v5 validates contextual QC transitions and rejects unrelated evidence", () => {
  const change = {
    workspaceId: "d06434d5-2159-42d2-b9d2-70fe47537c45",
    assignmentRoundId: B,
    workspaceName: "Eastern Denmark",
    action: "approve",
    compilationBefore: "noUpdate",
    compilationAfter: "noUpdate",
    qcBefore: "pending",
    qcAfter: "approved",
    reason: null,
  };
  const entry = event({
    eventType: "jobQcChanged",
    actor: "PROD\\B123456",
    severity: null,
    pipelineId: "enc",
    jobQcChange: change,
  });
  const approve = { ...change };
  const undo = { ...change, action: "undoApproval", qcBefore: "approved", qcAfter: "pending" };
  const reject = {
    ...change,
    action: "reject",
    compilationAfter: "open",
    qcAfter: "notReady",
    reason: "Check <source>\r\nReview the chart.",
  };
  const invalidation = {
    ...change,
    action: "compilationChanged",
    compilationAfter: "done",
    qcBefore: "approved",
    qcAfter: "pending",
  };
  for (const valid of [approve, undo, reject, invalidation]) {
    const row = { ...entry, jobQcChange: valid };
    assert.deepEqual(normalizePackageHistoryPage(page([row]), PKG, 50).items[0], row);
  }
  for (const invalid of [
    { ...approve, qcBefore: "approved" },
    { ...approve, reason: "reason" },
    { ...undo, compilationAfter: "done" },
    { ...reject, qcBefore: "approved" },
    { ...reject, reason: "\u0085" },
    { ...reject, reason: " Extra whitespace " },
    { ...reject, reason: "x".repeat(4001) },
    { ...invalidation, compilationAfter: "noUpdate" },
    { ...invalidation, compilationAfter: "open" },
    { ...change, workspaceId: "label" },
    { ...change, assignmentRoundId: "00000000-0000-0000-0000-000000000000" },
    { ...change, action: ["approve"] },
  ]) {
    assert.throws(() =>
      normalizePackageHistoryPage(page([{ ...entry, jobQcChange: invalid }]), PKG, 50)
    );
  }
  for (const invalid of [
    { ...entry, jobStatusChange: null },
    { ...entry, editOperationId: B },
    { ...entry, operationId: B },
    { ...entry, actor: null },
    { ...entry, pipelineId: null },
    { ...entry, commentText: "Not a binding comment" },
    event({ jobQcChange: change }),
  ]) {
    assert.throws(() => normalizePackageHistoryPage(page([invalid]), PKG, 50));
  }
});
