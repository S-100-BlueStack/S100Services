import test from "node:test";
import assert from "node:assert/strict";
import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import { loadCanonicalHistory } from "./canonicalHistory.js";

const id = (n) => String(n).repeat(8) + "-1111-1111-1111-111111111111";
function fixture() {
  const registry = createDataSourceRegistry();
  const source = registry.byId.get("s101");
  const products = ["S-101", "S-57"].map((productSpecification, i) => ({
    productId: id(i + 2),
    datasetName: i ? "B" : "A",
    productSpecification,
    publishedEdition: 0,
    publishedUpdate: 0,
    status: "Idle",
  }));
  const detail = {
    packageId: id(1),
    packageName: "A",
    held: false,
    catalogueConflict: false,
    status: "Idle",
    products,
  };
  const attributes = {
    packageId: id(1),
    workUnitMetadata: { members: { s101: products[0], s57: products[1] } },
  };
  const candidates = [4, 5].map((n) => ({
    candidateId: id(n),
    productId: id(2),
    packageId: id(7),
    edition: 1,
    update: 0,
    status: "Error",
    outcome: "Discarded",
  }));
  const events = candidates.map((c, i) => ({
    ...c,
    eventId: i + 1,
    actor: "User",
    operation: "Export",
    status: "Exported",
    atUtc: "2026-12-01T10:00:00Z",
  }));
  const calls = [];
  const options = {
    source,
    attributes,
    registry,
    assertCurrent() {},
    get: async (path) => {
      calls.push(path);
      if (path === "packages/A") return detail;
      if (path === "products/A/history") return { candidates, events };
      if (path === "products/B/history") return { candidates: [], events: [] };
      throw Error(path);
    },
    files: async () => [5, 6, 4].map((n) => ({ candidateId: id(n), fileName: n + ".zip" })),
  };
  return { options, calls, detail, candidates, events };
}

test("same-version attempts use exact files, event status and historical package", async () => {
  const { options, calls } = fixture();
  const { members } = await loadCanonicalHistory("A", options);
  assert.deepEqual(calls, ["packages/A", "products/A/history", "products/B/history", "packages/A"]);
  assert.deepEqual(
    members[0].history.events.map((e) => e.id),
    ["2", "1"]
  );
  assert.equal(members[0].history.events[0].description, "Status: Exported");
  assert.deepEqual(
    members[0].history.attempts.map((a) => a.files[0].fileName),
    ["5.zip", "4.zip"]
  );
  assert.equal(members[1].history.events.length, 0);
});

test("contradictory candidate evidence isolates the affected member", async () => {
  const { options, events } = fixture();
  events[0].packageId = id(8);
  const { members } = await loadCanonicalHistory("A", options);
  assert.ok(members[0].error);
  assert.equal(members[1].error, null);
});

test("attachment failure preserves events and reports unavailable files", async () => {
  const { options } = fixture();
  options.files = async () => {
    throw Error("offline");
  };
  const { members } = await loadCanonicalHistory("A", options);
  assert.equal(members[0].history.events.length, 2);
  assert.equal(members[0].history.warnings.length, 1);
});

test("membership changes during a read reject the entire snapshot", async () => {
  const { options, detail } = fixture();
  options.files = async () => {
    detail.products = [{ ...detail.products[0], productId: id(8) }];
    return [];
  };
  await assert.rejects(loadCanonicalHistory("A", options));
});

test("unknown operations without a candidate remain visible without revision attribution", async () => {
  const { options, events } = fixture();
  events[0].candidateId = null;
  events[0].operation = "FutureOperation";
  const { members } = await loadCanonicalHistory("A", options);
  const event = members[0].history.events.find((row) => row.id === "1");
  assert.equal(event.title, "Future Operation");
  assert.equal(event.candidateId, null);
  assert.equal(
    event.details.some((item) => item.label === "Edition"),
    false
  );
});

test("duplicate candidate IDs and foreign Products cannot authorize file reads", async () => {
  for (const duplicate of [true, false]) {
    const { options, candidates } = fixture();
    if (duplicate) candidates.push(candidates[0]);
    else candidates[0].productId = id(8);
    let reads = 0;
    options.files = async () => {
      reads++;
      return [];
    };
    const { members } = await loadCanonicalHistory("A", options);
    assert.ok(members[0].error);
    assert.equal(reads, 0);
  }
});

test("production history groups exact attempts and preserves raw steps and unrelated actions", async () => {
  const { options, events } = fixture();
  const base = events[0];
  const sid = "S-1-5-21-999-888";
  events.splice(
    0,
    2,
    ...[
      ["DevelopmentExport", "Idle", null],
      ["ExportDataset.Succeeded", "Exporting"],
      ["ExportDataset.Succeeded", "Exported"],
      ["Hold", "Exported"],
      ["Release", "Exported"],
      ["ExportDataset.Succeeded", "Validating"],
      ["ValidateDataset.Succeeded", "ReadyForDistribution"],
    ].map(([operation, status, candidateId = base.candidateId], i) => ({
      ...base,
      eventId: i + 1,
      operation,
      status,
      candidateId,
      actor: sid,
    }))
  );
  const { members } = await loadCanonicalHistory("A", options);
  const history = members[0].history;
  assert.equal(history.rawEvents.length, 7);
  assert.equal(history.rawEvents[0].actor, sid);
  assert.equal(history.events[0].title, "Export and validation completed");
  assert.equal(history.events[0].steps.length, 4);
  assert.equal(history.events[0].attempt.files[0].fileName, "4.zip");
  assert.equal(history.events[0].actor, null);
  assert.deepEqual(
    history.events.slice(1).map((e) => e.title),
    ["Production resumed", "Production paused", "Export requested"]
  );
});

test("a retry cannot erase a failed run or duplicate its files", async () => {
  const { options, events } = fixture();
  const base = events[0];
  events.splice(
    0,
    2,
    ...[
      ["ExportDataset.Succeeded", "Exported"],
      ["ValidateDataset.Failed", "Error"],
      ["Validate", "Validating"],
      ["ValidateDataset.Succeeded", "ReadyForDistribution"],
    ].map(([operation, status], i) => ({ ...base, eventId: i + 1, operation, status }))
  );
  const { members } = await loadCanonicalHistory("A", options);
  const rows = members[0].history.events;
  assert.equal(rows.length, 2);
  assert.equal(rows[1].expanded, true);
  assert.equal(rows[1].steps.length, 2);
  assert.equal(rows[0].title, "Validation completed");
  assert.equal(rows.filter((e) => e.attempt).length, 1);
});

test("job success alone cannot establish successful validation", async () => {
  const { options, events, candidates } = fixture();
  events[0].operation = "ExportDataset.Succeeded";
  events[0].status = "Validating";
  events[1] = { ...events[0], eventId: 2, operation: "ValidateDataset.Succeeded", status: "Error" };
  candidates[0].validationPassed = false;
  const { members } = await loadCanonicalHistory("A", options);
  assert.equal(members[0].history.events[0].title, "Validation failed");
  assert.equal(members[0].history.events[0].expanded, true);
});

test("S-57 does not claim S-101 validation from package job events", async () => {
  const { options, events, candidates } = fixture();
  const get = options.get;
  options.get = async (path) =>
    path === "products/B/history"
      ? {
          candidates: [{ ...candidates[1], productId: id(3) }],
          events: ["ExportDataset.Succeeded", "ValidateDataset.Succeeded"].map((operation, i) => ({
            ...events[1],
            eventId: i + 1,
            productId: id(3),
            operation,
            status: "ReadyForDistribution",
          })),
        }
      : get(path);
  const { members } = await loadCanonicalHistory("A", options);
  assert.deepEqual(
    members[1].history.events.map((row) => row.title),
    ["Dataset exported"]
  );
});

test("IC-ENC files stay within enabled member and candidate boundaries", async () => {
  for (const enabled of [true, false]) {
    const { options, candidates } = fixture();
    const source = {
      ...options.source,
      capabilities: { ...options.source.capabilities, icEncReports: enabled },
    };
    options.source = source;
    options.registry = { ...options.registry, byId: new Map(options.registry.byId) };
    options.registry.byId.set(source.id, source);
    const file = { kind: "IcEncReport", candidateId: candidates[0].candidateId, datasetName: "A" };
    options.files = async () => [
      file,
      { ...file, datasetName: "B" },
      { ...file, candidateId: id(9) },
    ];
    const { members } = await loadCanonicalHistory("A", options);
    assert.deepEqual(
      members[0].history.attempts.flatMap((a) => a.files),
      enabled ? [file] : []
    );
  }
});
