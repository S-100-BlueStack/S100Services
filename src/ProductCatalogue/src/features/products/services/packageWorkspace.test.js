import test from "node:test";
import assert from "node:assert/strict";
import { createPackageWorkspace } from "./packageWorkspace.js";
import { fetchAnalyzeProducts } from "../../analyze/api/analyzeApi.js";
import { loadAnalyzeProductHistories } from "../../analyze/services/analyzeHistoryLoader.js";
import { loadReviewHistories } from "../../review/services/reviewHistoryLoader.js";
import { createAnalyzePackageActions } from "../../analyze/services/analyzePackageActions.js";
import { loadAnalyzeMapTestPipeline } from "../../analyze/map/analyzeMapTestSupport.js";
import { createCanonicalPackageActionSession } from "../../map/popups/canonicalPackageActionSession.js";
import { getPackageCorrectionSymbol } from "../../map/symbology/correctionSymbols.js";

const id = (n) => String(n).repeat(8) + "-1111-1111-1111-111111111111";
const instant = "2026-12-01T10:00:00Z";
const polygon = {
  rings: [
    [
      [0, 0],
      [1, 0],
      [1, 1],
      [0, 0],
    ],
  ],
  spatialReference: { wkid: 4326 },
};

function fixture(single = false) {
  const calls = [];
  const products = (single ? ["A"] : ["A", "B"]).map((datasetName, i) => ({
    datasetName,
    productId: id(i + 2),
    productSpecification: i ? "S-57" : "S-101",
    publishedEdition: i,
    publishedUpdate: 0,
    status: i ? "ReadyForDistribution" : "Error",
    aoi: i ? null : JSON.stringify(polygon),
    currentCandidate: {
      candidateId: id(i + 4),
      productId: id(i + 2),
      packageId: id(1),
      edition: i + 1,
      update: 0,
      deliveries: [],
      status: i ? "ReadyForDistribution" : "Error",
    },
  }));
  const detail = {
    packageId: id(1),
    packageName: "A",
    products,
    availableActions: ["Hold"],
    held: false,
    catalogueConflict: false,
    status: "Error",
  };
  const get = async (path) => {
    calls.push(path);
    if (path === "packages/map?productSpecification=S-101") {
      const { packageId, packageName, status, held, catalogueConflict } = detail;
      return [
        {
          packageId,
          packageName,
          status,
          held,
          catalogueConflict,
          products: products.map(({ currentCandidate: _candidate, ...member }) => member),
        },
      ];
    }
    if (path === "packages/A") return structuredClone(detail);
    if (path === "products/A/aoi") return polygon;
    const product = products.find((p) => path.startsWith("products/" + p.datasetName + "/"));
    if (!product) throw Error(path);
    const candidate = product.currentCandidate;
    const previous = id(product.datasetName === "A" ? 9 : 8);
    const offset = product.datasetName === "A" ? 0 : 2;
    if (path.endsWith("/history"))
      return {
        candidates: [candidate, { ...candidate, candidateId: previous }],
        events: [{ ...candidate, eventId: 1, atUtc: instant, operation: "Hold", status: "Idle" }],
      };
    if (path.endsWith("/artifacts"))
      return [candidate.candidateId, previous].map((candidateId, i) => ({
        candidateId,
        artifactId: id(6 + offset + i),
        createdAtUtc: instant,
        bytes: 42,
        sha256: "a".repeat(64),
        kind: "ValidationReport",
        fileName: "stored.vld",
      }));
    throw Error(path);
  };
  return { calls, detail, get };
}

test("Analyze resolves both aliases once and uses the exact primary polygon", async () => {
  const { get, calls } = fixture();
  const workspace = createPackageWorkspace({ get, geometry: true });
  const [catalog, data] = await Promise.all([
    workspace.catalog(),
    fetchAnalyzeProducts(["B", "A"], { workspaceWorkUnitService: workspace }),
  ]);
  assert.deepEqual(
    catalog.map((p) => p.name),
    ["A", "B"]
  );
  const results = await loadAnalyzeProductHistories(data);
  assert.equal(results.length, 1);
  const [p] = results;
  assert.equal(p.datasetName, "A");
  assert.deepEqual(p.aoiGeometry, polygon);
  assert.equal(p.displayPackageStatus, 4);
  assert.deepEqual(
    p.members.map((m) => m.memberStatusObservation.status),
    [15, 11]
  );
  assert.equal(p.members[0].history.events[0].title, "Production paused");
  assert.equal(p.members[0].internalValidationReports.length, 1);
  assert.equal(p.members[0].internalValidationReports[0].raw.candidateId, id(4));
  assert.equal(p.members[0].history.attempts.find((a) => a.candidateId === id(9)).files.length, 1);
  assert.deepEqual(
    calls.sort(),
    [
      "packages/map?productSpecification=S-101",
      "packages/A",
      "products/A/aoi",
      "products/A/history",
      "products/B/history",
      "products/A/artifacts",
      "products/B/artifacts",
    ].sort()
  );
});

test("Review supports a primary alone and makes no AOI or mutation request", async () => {
  const { get, calls } = fixture(true);
  const workspace = createPackageWorkspace({ get });
  const [p] = await loadReviewHistories(["A"], { workspaceWorkUnitService: workspace });
  assert.equal(p.loadState, "loaded", p.error);
  assert.equal(p.members.length, 1);
  assert.equal(p.members[0].validationArtifacts.length, 1);
  assert.equal(p.members[0].history.events[0].title, "Production paused");
  assert.equal(
    calls.some((path) => path.endsWith("/aoi")),
    false
  );
});

test("freshness reads one detail per package, includes candidate changes and rejects remapping", async () => {
  const { get, calls, detail } = fixture();
  const workspace = createPackageWorkspace({ get });
  const resolution = await workspace.resolveWorkUnit("B");
  const [a, b] = await workspace.fetchFreshness(["A", "B"]);
  assert.equal(a.revision, b.revision);
  assert.equal(calls.filter((p) => p === "packages/A").length, 1);
  detail.products[0].currentCandidate.candidateId = id(8);
  assert.notEqual((await workspace.fetchFreshness(["A"]))[0].revision, a.revision);
  detail.products[1].productId = id(7);
  const [p] = await loadReviewHistories(["A"], { resolutions: [resolution] });
  assert.equal(p.loadState, "failed");
});

test("Analyze preserves the selected Graphic, gates commands on live detail and disconnects observation", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const { get, detail } = fixture();
  detail.availableActions = ["Export", "Hold", "Validate"];
  const service = createPackageWorkspace({ get, geometry: true });
  const read = async () =>
    (await fetchAnalyzeProducts(["B"], { workspaceWorkUnitService: service }))[0];
  let product = await read();
  const pipeline = await loadAnalyzeMapTestPipeline(async (_map, definition) => {
    const graphics = pipeline.esriJsonToGraphics(definition.data, {
      layerId: definition.id,
      symbolization: definition.symbolization,
    });
    const layer = { graphics, visible: true };
    for (const graphic of graphics) graphic.layer = layer;
    return layer;
  });
  const layers = await pipeline.createAnalyzeLayers({}, [product]);
  const [graphic] = layers[0].graphics;
  const calls = [];
  const job = {
    jobId: id(7),
    operationId: id(8),
    jobType: "ValidateDataset",
    state: "Running",
    packageName: "A",
    packageId: id(1),
    datasetName: "A",
    candidateId: id(4),
    productSpecification: "S-101",
    createdAtUtc: instant,
    availableAtUtc: instant,
    finishedAtUtc: null,
    attempt: 1,
    maxAttempts: 3,
    cancellationRequested: false,
    lastFailure: null,
    longPending: false,
    leaseExpired: false,
    deliveries: [],
  };
  let admitted = false;
  let signal;
  let refreshes = 0;
  const manager = createAnalyzePackageActions({
    getProduct: () => product,
    getProducts: () => [product],
    isEnabled: () => true,
    isCurrentGraphicLayer: (layer) => layers.includes(layer),
    refreshProduct: () => {
      refreshes++;
    },
    createCanonicalSession: (options) =>
      createCanonicalPackageActionSession({
        ...options,
        notify: {},
        request: async (path, request) => {
          calls.push([path, request.method]);
          if (request.method === "GET") {
            signal = request.signal;
            if (path === `jobs/${job.jobId}`)
              return { success: true, status: 200, data: { ...job } };
            const active = admitted && job.state === "Running" ? [{ ...job }] : [];
            return { success: true, status: 200, data: active };
          }
          if (path === "packages/A/validate") {
            admitted = true;
            detail.availableActions = [];
            return { success: true, status: 202, data: { jobId: job.jobId } };
          }
          return { success: true, status: 204 };
        },
      }),
  });
  t.after(() => manager.destroy());
  manager.reconcile([product], ["A"]);
  assert.deepEqual(calls, []);
  const close = manager.observeGraphic(graphic, () => true);
  await new Promise((resolve) => setImmediate(resolve));
  assert.deepEqual(calls, [["jobs?active=true&packageName=A", "GET"]]);
  const actions = () => manager.actionsForGraphic(graphic);
  assert.ok(!actions().some((action) => action.operation === "export"));
  assert.equal(actions().find((action) => action.operation === "validate").disabled, false);
  const old = actions().find((action) => action.operation === "pause");
  detail.availableActions = ["Hold"];
  assert.equal(await old.onClick(), false);
  assert.equal(calls.length, 1);
  const fresh = actions().find((action) => action.operation === "pause");
  assert.equal(await fresh.onClick(), true);
  assert.deepEqual(calls[1], ["packages/A/hold", "PUT"]);
  assert.equal(refreshes, 1);
  detail.held = true;
  detail.availableActions = ["Release"];
  const next = await read();
  assert.equal(pipeline.updatePackageGraphics(layers, [product], [next]), true);
  product = next;
  manager.reconcile([product], ["A"]);
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(layers[0].graphics[0], graphic);
  assert.equal(graphic.attributes.workUnitStatus.held, true);
  assert.deepEqual(graphic.symbol, getPackageCorrectionSymbol(5));
  assert.equal(actions().find((action) => action.operation === "resume").disabled, false);
  assert.equal(calls.length, 2);
  detail.held = false;
  detail.availableActions = ["Validate"];
  product = await read();
  manager.reconcile([product], ["A"]);
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(
    await actions()
      .find((action) => action.operation === "validate")
      .onClick(),
    true
  );
  await new Promise((resolve) => setImmediate(resolve));
  assert.ok(manager.jobProgress(graphic));
  assert.equal(refreshes, 1, "admission does not retire the running observation");
  job.state = "Succeeded";
  job.finishedAtUtc = instant;
  t.mock.timers.tick(15000);
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(refreshes, 2);
  assert.ok(calls.some(([path]) => path === `jobs/${job.jobId}`));
  assert.deepEqual(
    calls.filter(([, method]) => method === "POST"),
    [["packages/A/validate", "POST"]]
  );
  const count = calls.length;
  close();
  assert.equal(signal.aborted, true);
  assert.equal(await fresh.onClick(), false);
  assert.equal(calls.length, count);
});

test("History and file errors stay local to the affected member and content type", async () => {
  const { get } = fixture();
  const service = createPackageWorkspace({
    get: async (path) => {
      if (path === "products/B/history" || path === "products/A/artifacts") throw Error("offline");
      return get(path);
    },
  });
  const [p] = await loadReviewHistories(["B", "A"], { workspaceWorkUnitService: service });
  assert.equal(p.loadState, "loaded");
  assert.equal(p.members[0].history.events.length, 1);
  assert.ok(p.members[0].artifactError);
  assert.ok(p.members[1].historyError);
  assert.equal(p.members[1].validationArtifacts.length, 1);
  assert.equal(p.members[1].validationArtifacts[0].productSpecificationLabel, "S-57");
});

test("a contradictory version of the same candidate cannot be published", async () => {
  const { get } = fixture(true);
  const service = createPackageWorkspace({
    get: async (path) => {
      const value = structuredClone(await get(path));
      if (path.endsWith("/history")) value.candidates[0].edition++;
      return value;
    },
  });
  const [p] = await loadReviewHistories(["A"], { workspaceWorkUnitService: service });
  assert.equal(p.loadState, "failed");
});

test("manual refresh retires old package authority and reads a new catalogue and boundary", async () => {
  const { get, calls } = fixture(true);
  const service = createPackageWorkspace({ get, geometry: true });
  const old = await service.resolveWorkUnit("A");
  const current = await old.loadPackage();
  service.invalidate();
  await assert.rejects(current.readPackageDetail(), /identity/);
  const next = await service.resolveWorkUnit("A");
  assert.equal(next.status, "resolved");
  assert.equal(calls.filter((path) => path.endsWith("/aoi")).length, 2);
  assert.equal(calls.filter((path) => path.startsWith("packages/map")).length, 2);
});

test("no candidate or artifact identity may be claimed by two different members", async () => {
  for (const field of ["candidateId", "artifactId"]) {
    const { get } = fixture();
    const service = createPackageWorkspace({
      get: async (path) => {
        const value = await get(path);
        if (path === "products/B/artifacts") value[0][field] = id(field === "candidateId" ? 4 : 6);
        return value;
      },
    });
    const [p] = await loadReviewHistories(["B"], { workspaceWorkUnitService: service });
    assert.equal(p.loadState, "failed");
  }
});
