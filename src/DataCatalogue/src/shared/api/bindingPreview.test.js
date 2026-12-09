import assert from "node:assert/strict";
import test from "node:test";
import { setImmediate } from "node:timers/promises";
import { createAssignmentSession } from "../../features/assignments/state/createAssignmentSession.js";
import { createBindingPreviewOwner } from "../../features/assignments/state/createBindingPreviewOwner.js";
import { createPackageGeometryOverlay } from "../../features/map/packages/createPackageGeometryOverlay.js";
import { createPackageGeometrySource } from "../../features/map/packages/createPackageGeometrySource.js";
import { createLiveAssignmentServices } from "../../features/assignments/services/liveAssignmentServices.js";
import {
  normalizeBindingPreview,
  normalizePreviewPolygon,
  previewAoiKey,
  validateBindingPreviewIds,
} from "./bindingPreview.js";
import { createCatalogueClient } from "./catalogueClient.js";
import { createCatalogueService } from "./catalogueService.js";

const ring = [
  [12, 55],
  [12, 56],
  [13, 56],
  [13, 55],
  [12, 55],
];
const aoi = { rings: [ring], spatialReference: { wkid: 4326 } };
const example = {
  packageId: "Case/Å +",
  pipelineId: "Work&Stream?",
  aoi,
  workspaces: [{ id: "w", displayName: "Example", geometry: aoi }],
};
const json = (body, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json" } });

test("Preview uses one exact, credentialed no-store GET and preserves the deadline signal", async () => {
  const calls = [];
  const service = createCatalogueService(
    createCatalogueClient({
      baseUrl: "/catalogue",
      credentials: "include",
      fetchImpl: async (url, options) => {
        calls.push({ url, options });
        return json(example);
      },
    })
  );
  const live = createLiveAssignmentServices(service);
  const controller = new AbortController();
  const result = await live.assignments.readPreview(example.packageId, example.pipelineId, {
    signal: controller.signal,
  });

  assert.deepEqual(result, { aoiKey: previewAoiKey(aoi), workspaces: example.workspaces });
  assert.equal(calls.length, 1);
  assert.equal(
    calls[0].url,
    "/catalogue/v1/dispatcher/bindings/preview?packageId=Case%2F%C3%85+%2B&pipelineId=Work%26Stream%3F"
  );
  const { method, credentials, cache, body, signal } = calls[0].options;
  assert.equal(method, "GET");
  assert.equal(credentials, "include");
  assert.equal(cache, "no-store");
  assert.equal(body, undefined);
  assert.ok(signal instanceof AbortSignal);
});

test("Preview discards HTTP, network, invalid JSON and invalid contract responses", async () => {
  let response;
  const service = createCatalogueService(
    createCatalogueClient({
      fetchImpl: async () => {
        if (response instanceof Error) throw response;
        return response;
      },
    })
  );
  for (const status of [400, 401, 403, 404, 409, 500, 503]) {
    response = json({ title: "Test response" }, status);
    await assert.rejects(service.bindingPreview("P", "W"), { status });
  }
  response = new TypeError("disconnected");
  await assert.rejects(service.bindingPreview("P", "W"), { kind: "network" });
  response = new Response("{", { headers: { "content-type": "application/json" } });
  await assert.rejects(service.bindingPreview("P", "W"), { kind: "contract" });
  response = json({ packageId: "P", pipelineId: "W", aoi, workspaces: [null] });
  await assert.rejects(service.bindingPreview("P", "W"), { kind: "contract" });
});

test("Invalid IDs never reach transport and preview times out or aborts a hung request", async () => {
  const signals = [];
  const service = createCatalogueService(
    createCatalogueClient({
      fetchImpl: async (_url, { signal }) => {
        signals.push(signal);
        return new Promise(() => {});
      },
    })
  );
  for (const id of ["", " P", "P ", "P::W", "P\u0085", "x".repeat(201), 1]) {
    assert.throws(() => validateBindingPreviewIds(id, "W"));
    await assert.rejects(service.bindingPreview(id, "W"), /identifier/);
  }
  const live = createLiveAssignmentServices(service, { bindingRequestTimeoutMs: 15 });
  await assert.rejects(live.assignments.readPreview("P", "W"), {
    name: "BindingRequestTimeoutError",
  });
  assert.equal(signals.length, 1);
  assert.equal(signals[0].aborted, true);
  const controller = new AbortController();
  const pending = live.assignments.readPreview("P", "W", { signal: controller.signal });
  await Promise.resolve();
  controller.abort();
  await assert.rejects(pending, { name: "AbortError" });
  assert.equal(signals.length, 2);
  assert.equal(signals[1].aborted, true);
});

test("Preview requires complete identity and AOI evidence even for an empty result", () => {
  const normalize = (raw) => normalizeBindingPreview(raw, example.packageId, example.pipelineId);
  assert.deepEqual(normalize({ ...example, workspaces: [] }).workspaces, []);
  for (const patch of [
    { packageId: undefined },
    { packageId: example.packageId.toLowerCase() },
    { pipelineId: "other" },
    { aoi: undefined },
    { aoi: null },
    { workspaces: null },
    { workspaces: [...example.workspaces, ...example.workspaces] },
    { workspaces: [{ ...example.workspaces[0], displayName: undefined }] },
  ])
    assert.throws(() => normalize({ ...example, ...patch }));
  const many = Array.from({ length: 1_000 }, (_, i) => ({
    ...example.workspaces[0],
    id: String(i),
  }));
  assert.deepEqual(normalize({ ...example, workspaces: many }).workspaces, many);
  const oversized = Array.from({ length: 30_001 }, (_, i) => ({
    ...example.workspaces[0],
    id: String(i),
  }));
  assert.throws(() => normalize({ ...example, workspaces: oversized }), /display limit/);
});

test("Polygon comparison preserves exact XY, parts, holes and aliases while omitting validated Z/M", () => {
  const hole = [
    [12.2, 55.2],
    [12.4, 55.2],
    [12.4, 55.4],
    [12.2, 55.4],
    [12.2, 55.2],
  ];
  const part = ring.map(([x, y]) => [x + 3, y]);
  const plain = { ...aoi, rings: [ring, hole, part] };
  const zm = {
    hasZ: true,
    hasM: true,
    spatialReference: { latestWkid: 4326, wkid: 4326, vcsWkid: 5703 },
    rings: plain.rings.map((item) => item.map(([x, y]) => [x, y, 4, null])),
  };
  assert.deepEqual(normalizePreviewPolygon(zm), plain);
  assert.equal(previewAoiKey(zm), previewAoiKey(plain));
  assert.notEqual(previewAoiKey(plain), previewAoiKey({ ...plain, rings: [ring, part, hole] }));
  assert.equal(
    previewAoiKey({ ...aoi, spatialReference: { latestWkid: 3857, wkid: 102100 } }),
    previewAoiKey({ ...aoi, spatialReference: { wkid: 3857 } })
  );
  for (const patch of [
    { paths: aoi.rings },
    { curveRings: aoi.rings },
    { spatialReference: {} },
    { spatialReference: { wkid: 4326, latestWkid: 3857 } },
    { rings: [[...ring.slice(0, -1), [11, 55]]] },
    {
      rings: [
        [
          [12, 55],
          [13, 55],
          [14, 55],
          [12, 55],
        ],
      ],
    },
    { rings: [[...ring.slice(0, -1), [12, Infinity]]] },
    { hasZ: true },
    { rings: [[...ring.slice(0, -1), [12, 55, 9]]] },
  ])
    assert.throws(() => normalizePreviewPolygon({ ...aoi, ...patch }));
});

test("Curve comparison preserves segment parameters and rejects ambiguous or invalid forms", () => {
  const curve = {
    spatialReference: { wkid: 4326 },
    curveRings: [
      [
        ring[0],
        {
          c: [
            [12, 56],
            [11, 55.5],
          ],
        },
        ...ring.slice(2),
      ],
    ],
  };
  assert.deepEqual(normalizePreviewPolygon(curve), curve);
  const other = structuredClone(curve);
  other.curveRings[0][1].c[1][0] = 11.000001;
  assert.notEqual(previewAoiKey(curve), previewAoiKey(other));
  assert.throws(() => normalizePreviewPolygon({ ...curve, rings: aoi.rings }));
  other.curveRings[0][1] = { a: [[12, 56], [11, 55.5], 2, 1] };
  assert.throws(() => normalizePreviewPolygon(other), /unsupported curve/);
});

test("Assignment AOI evidence is opt-in and shares the ordinary geometry request", async () => {
  const calls = [];
  const rawAoi = {
    hasZ: true,
    rings: [ring.map(([x, y]) => [x, y, 4])],
    spatialReference: { latestWkid: 4326, wkid: 4326 },
  };
  const catalogue = createCatalogueService({
    async request(path, options) {
      calls.push({ path, options });
      return { aoi: rawAoi, detailedGeometry: null };
    },
  });
  const result = await catalogue.packageGeometry("A+", { includeAoiEvidence: true });
  assert.equal(calls.length, 1);
  assert.equal(calls[0].path, "/v1/packages/A%2B/geometry");
  assert.equal(calls[0].options.cache, "no-store");
  assert.equal(result.rawAoi, rawAoi);
  assert.deepEqual(result.aoi, aoi);
  assert.deepEqual(await catalogue.packageGeometry("A+"), { aoi, detailedGeometry: null });
  assert.equal(calls.length, 2);
});

const nativeAoi = {
  rings: [
    [
      [14.682200000000023, 55.095416699999987],
      [14.682200000000023, 55.097116700000015],
      [14.687099999999987, 55.097116700000015],
      [14.687099999999987, 55.095416699999987],
      [14.682200000000023, 55.095416699999987],
    ],
  ],
  spatialReference: {
    wkid: 4326,
    latestWkid: 4326,
    xyTolerance: 1.9999999999999999e-7,
    zTolerance: 1.7986440921511315e-7,
    mTolerance: 0.001,
    falseX: -400,
    falseY: -400,
    xyUnits: 10000000,
    falseZ: -100000,
    zUnits: 11119487.222222224,
    falseM: -100000,
    mUnits: 10000,
  },
};

const expectedNativeFootprint = { rings: nativeAoi.rings, spatialReference: { wkid: 4326 } };

test("Native Package AOI evidence enables one preview GET before Save", async () => {
  const calls = [];
  const preview = {
    packageId: "A",
    pipelineId: "W",
    aoi: nativeAoi,
    workspaces: [{ id: "workspace", displayName: "Native Workspace", geometry: nativeAoi }],
  };
  const catalogue = createCatalogueService(
    createCatalogueClient({
      fetchImpl: async (url, { method }) => {
        calls.push([method, url]);
        if (url === "/v1/packages/A/geometry") {
          return json({ aoi: nativeAoi, detailedGeometry: null });
        }
        assert.equal(url, "/v1/dispatcher/bindings/preview?packageId=A&pipelineId=W");
        return json(preview);
      },
    })
  );
  const { assignments } = createLiveAssignmentServices(catalogue);
  const session = createAssignmentSession({
    services: {
      source: "live",
      features: { get: async (id) => ({ id }) },
      assignments: { load: async () => ({ relations: {} }) },
    },
  });
  const owner = createBindingPreviewOwner({ read: assignments.readPreview, onStatus() {} });
  const overlay = createPackageGeometryOverlay({
    source: createPackageGeometrySource({ catalogue }),
    onAoiEvidence: owner.observe,
    renderer: {
      async prepare({ aoi, rawAoi }) {
        assert.deepEqual(aoi, expectedNativeFootprint);
        assert.deepEqual(rawAoi, nativeAoi);
        return { graphics: [{}], detailCount: 0 };
      },
      stop() {},
      replace() {},
      destroy() {},
    },
  });
  const displayed = new Map();
  owner.setRenderer({
    async set(id, workspaces) {
      displayed.set(id, workspaces);
    },
    remove: (id) => displayed.delete(id),
  });
  session.subscribe(owner.sync);
  try {
    assert.equal(await session.select("A"), true);
    assert.equal((await overlay.setPackage("A")).status, "ready");
    assert.deepEqual(calls, [["GET", "/v1/packages/A/geometry"]]);
    session.setAssigned("W", true);
    await setImmediate();

    assert.deepEqual(calls, [
      ["GET", "/v1/packages/A/geometry"],
      ["GET", "/v1/dispatcher/bindings/preview?packageId=A&pipelineId=W"],
    ]);
    assert.deepEqual(owner.status("W"), { status: "ready", names: ["Native Workspace"] });
    assert.deepEqual(displayed.get("W"), [
      { id: "workspace", displayName: "Native Workspace", geometry: expectedNativeFootprint },
    ]);
    assert.equal(owner.stageGeometryReadback("A", expectedNativeFootprint), false);
    assert.equal(session.snapshot().dirty, true);
    assert.deepEqual(session.snapshot().record.relations, {});
  } finally {
    overlay.destroy();
    owner.destroy();
    session.destroy();
  }
});

test("Native precision and false origins leave exact horizontal AOI comparison intact", () => {
  const nativeKey = previewAoiKey(nativeAoi);
  assert.equal(nativeKey, previewAoiKey(expectedNativeFootprint));

  const otherPoint = structuredClone(nativeAoi);
  for (const index of [0, 4]) otherPoint.rings[0][index][0] += 1e-10;
  assert.notEqual(nativeKey, previewAoiKey(otherPoint), "A difference below tolerance is distinct");
  assert.notEqual(
    nativeKey,
    previewAoiKey({ ...nativeAoi, spatialReference: { wkid: 4258, latestWkid: 4258 } })
  );
});

test("Native precision validation rejects invalid references even on empty previews", () => {
  const responses = [
    { xyTolerance: 0 },
    { zTolerance: -1 },
    { mTolerance: Infinity },
    { xyUnits: "10000000" },
    { zUnits: NaN },
    { mUnits: 0 },
    { falseX: "0" },
    { falseY: NaN },
    { falseZ: null },
    { falseM: Infinity },
    { extraPrecision: 1 },
    { latestWkid: 3857 },
    { wkid: 0 },
    { wkt: "GEOGCS[...]" },
  ];
  for (const patch of responses) {
    const invalid = {
      ...nativeAoi,
      spatialReference: { ...nativeAoi.spatialReference, ...patch },
    };
    assert.throws(
      () =>
        normalizeBindingPreview(
          { ...example, aoi: invalid, workspaces: [] },
          example.packageId,
          example.pipelineId
        ),
      /spatial reference/,
      JSON.stringify(patch)
    );
  }
  const invalidRing = { ...nativeAoi, rings: [nativeAoi.rings[0].slice(0, -1)] };
  assert.throws(() =>
    normalizeBindingPreview(
      { ...example, aoi: invalidRing, workspaces: [] },
      example.packageId,
      example.pipelineId
    )
  );
  const invalidWorkspaceReference = {
    ...nativeAoi,
    spatialReference: { ...nativeAoi.spatialReference, xyUnits: 0 },
  };
  for (const geometry of [invalidRing, invalidWorkspaceReference]) {
    assert.throws(() =>
      normalizeBindingPreview(
        {
          ...example,
          aoi: nativeAoi,
          workspaces: [{ ...example.workspaces[0], geometry }],
        },
        example.packageId,
        example.pipelineId
      )
    );
  }
});
