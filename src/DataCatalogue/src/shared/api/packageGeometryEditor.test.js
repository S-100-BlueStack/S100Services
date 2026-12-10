import assert from "node:assert/strict";
import test from "node:test";
import { createCatalogueClient } from "./catalogueClient.js";
import { createCatalogueService } from "./catalogueService.js";
import {
  geometryFromGroups,
  normalizeGeometryEdit,
  replacementShape,
  serializeGeometryEdit,
  validateGeometryReceipt,
} from "./packageGeometryEditor.js";
import { GEOMETRY_FIELDS, geometryModes } from "./packageGeometryEvidence.js";

const id = "package with /";
const spatialReference = { wkid: 4326 };
const aoi = {
  rings: [
    [
      [0, 0],
      [0, 9],
      [9, 9],
      [9, 0],
      [0, 0],
    ],
  ],
  spatialReference,
};
const line = {
  paths: [
    [
      [1, 1],
      [2, 2],
    ],
    [
      [3, 3],
      [4, 4],
    ],
  ],
  spatialReference,
};
const surface = {
  rings: [
    ...aoi.rings,
    [
      [1, 1],
      [2, 1],
      [2, 2],
      [1, 2],
      [1, 1],
    ],
  ],
  spatialReference,
};
const point = { x: 1, y: 1, spatialReference };
const revision = "A".repeat(64);
const absent = {
  present: false,
  featureCount: 0,
  partCount: 0,
  positionCount: 0,
  geometryTypes: [],
};
const summary = (geometryTypes, featureCount, partCount, positionCount) => ({
  present: true,
  geometryTypes,
  featureCount,
  partCount,
  positionCount,
});
const all = [
  summary(["polygon"], 1, 1, 5),
  summary(["point"], 2, 0, 2),
  summary(["polyline"], 1, 2, 4),
  summary(["polygon"], 1, 2, 10),
];

function wire({
  advanced = false,
  original = false,
  changed = [],
  points = [point, point],
  available = true,
} = {}) {
  const sums = all.slice();
  sums[1] = points.length ? summary(["point"], points.length, 0, points.length) : absent;
  return {
    ...geometryFromGroups([aoi, points, line, surface]),
    geometryEditContext: {
      contractVersion: 1,
      comparisonScope: "geometry",
      packageId: id,
      editRevision: (advanced ? "B" : "A").repeat(64),
      lastUpdatedUtc: "2026-12-08T06:42:00.1234567Z",
      readOnlyReason: available ? null : "originalUnavailable",
      originalAvailable: available,
      editableFields: available ? [...GEOMETRY_FIELDS] : [],
      modifiedFields: available ? changed : null,
      fields: GEOMETRY_FIELDS.map((field, i) => ({
        field,
        allowedModes: available ? geometryModes(i) : [],
        replacementReadOnlyReason: available ? null : "originalUnavailable",
        comparison: available
          ? changed.includes(field)
            ? "modified"
            : "unchanged"
          : "unavailable",
        current: sums[i],
        original: available ? all[i] : null,
      })),
      currentComplexity: {
        positionCount: 19 + points.length,
        partAndPointFeatureCount: 5 + points.length,
        limitStatus: "withinLimit",
      },
      ...(original && {
        originalGeometry: available
          ? geometryFromGroups([aoi, [point, point], line, surface])
          : null,
      }),
    },
  };
}

test("edit context retains exact multipart paths, holes and duplicate point features separately from display", () => {
  const stored = wire();
  const base = normalizeGeometryEdit(stored, id);
  assert.deepEqual(base.groups, [aoi, [point, point], line, surface]);
  assert.equal(Object.hasOwn(base, "originalGroups"), false);
  assert.deepEqual(
    normalizeGeometryEdit(wire({ original: true }), id, { original: true }).originalGroups,
    base.groups
  );
  assert.equal(
    normalizeGeometryEdit(wire({ original: true, available: false }), id, { original: true })
      .originalGroups,
    null
  );
  const sparse = serializeGeometryEdit(base, {
    "detailedGeometry.points": { mode: "replace", geometries: [point, { ...point, x: 2 }, point] },
  });
  assert.deepEqual(sparse, {
    expectedRevision: revision,
    detailedGeometry: {
      points: { mode: "replace", geometries: [point, { ...point, x: 2 }, point] },
    },
  });
  assert.deepEqual(replacementShape(line, 2).geometry, line);
  assert.deepEqual(replacementShape(surface, 3).geometry, surface);
});

test("geometry endpoint enforces the distinct wire queries and a sparse PATCH", async () => {
  const calls = [];
  const service = createCatalogueService({
    async request(path, options) {
      calls.push({ path, ...options });
      if (options.method === "PATCH")
        return wire({ advanced: true, changed: [GEOMETRY_FIELDS[1]], points: [] });
      return wire({ original: options.query.includeOriginal });
    },
  });
  const base = await service.packageGeometryEditContext(id);
  await service.packageGeometryEditContext(id, { original: true });
  const result = await service.savePackageGeometryEdit(base, {
    "detailedGeometry.points": { mode: "clear" },
  });
  assert.deepEqual(result.changed, [GEOMETRY_FIELDS[1]]);
  assert.ok(calls.every(({ path }) => path === "/v1/packages/package%20with%20%2F/geometry"));
  assert.deepEqual(
    calls.map(({ query }) => query),
    [{ includeEditContext: true }, { includeEditContext: true, includeOriginal: true }, undefined]
  );
  assert.deepEqual(calls[2].body, {
    expectedRevision: revision,
    detailedGeometry: { points: { mode: "clear" } },
  });
});

test("geometry receipts distinguish equal-summary changes, unchanged AOI operations and whole-save no-ops", () => {
  const base = normalizeGeometryEdit(wire(), id);
  const ops = {
    aoi: { mode: "calculate" },
    "detailedGeometry.points": { mode: "replace", geometries: [point, { ...point, x: 2 }] },
  };
  const advanced = normalizeGeometryEdit(
    wire({
      advanced: true,
      changed: [GEOMETRY_FIELDS[1]],
      points: ops[GEOMETRY_FIELDS[1]].geometries,
    }),
    id
  );
  assert.deepEqual(advanced.context.fields[1].current, base.context.fields[1].current);
  assert.deepEqual(validateGeometryReceipt(base, advanced, ops).changed, [GEOMETRY_FIELDS[1]]);
  assert.deepEqual(validateGeometryReceipt(base, base, ops).changed, []);
  assert.throws(() => validateGeometryReceipt(base, advanced, { aoi: ops.aoi }), /acknowledge/);
  assert.throws(
    () => validateGeometryReceipt(base, { ...advanced, context: base.context }, ops),
    /acknowledge/
  );
});

test("invalid geometry contracts and shape transformations fail closed without losing retained oversized groups", () => {
  const stored = wire();
  const ctx = stored.geometryEditContext;
  for (const patch of [
    { editRevision: revision.toLowerCase() },
    { packageId: "other" },
    { fields: [...ctx.fields].reverse() },
    { modifiedFields: [GEOMETRY_FIELDS[1]] },
    { originalGeometry: null },
    { editableFields: [] },
  ])
    assert.throws(
      () => normalizeGeometryEdit({ ...stored, geometryEditContext: { ...ctx, ...patch } }, id),
      /invalid/
    );
  for (const shape of [
    {
      ...surface,
      rings: [
        [
          [0, 0],
          [0, 1],
          [1, 1],
          [1, 0],
        ],
      ],
    },
    { ...surface, hasZ: true },
    { ...surface, curveRings: surface.rings },
    {
      ...surface,
      rings: [
        [
          [0, 0],
          [181, 0],
          [181, 2],
          [0, 0],
        ],
      ],
    },
  ])
    assert.throws(() => replacementShape(shape, 3));
  const oversized = {
    ...stored,
    geometryEditContext: {
      ...ctx,
      fields: ctx.fields.map((field, i) =>
        i === 3
          ? {
              ...field,
              current: { ...field.current, positionCount: 150_001 },
              allowedModes: ["clear", "restoreOriginal"],
              replacementReadOnlyReason: "geometryLimitExceeded",
            }
          : field
      ),
      currentComplexity: {
        positionCount: 150_012,
        partAndPointFeatureCount: 7,
        limitStatus: "overLimit",
      },
    },
  };
  const base = normalizeGeometryEdit(oversized, id);
  assert.deepEqual(
    serializeGeometryEdit(base, { "detailedGeometry.surfaces": { mode: "restoreOriginal" } }),
    { expectedRevision: revision, detailedGeometry: { surfaces: { mode: "restoreOriginal" } } }
  );
  assert.throws(
    () =>
      serializeGeometryEdit(base, {
        "detailedGeometry.surfaces": { mode: "replace", geometry: surface },
      }),
    /unavailable/
  );
  const tooMany = Array.from({ length: 10_001 }, () => point);
  assert.throws(
    () =>
      serializeGeometryEdit(base, {
        "detailedGeometry.points": { mode: "replace", geometries: tooMany },
      }),
    /limits/
  );
});

test("malformed stored members fail closed in current context, Original and a 2xx PATCH response", async () => {
  const malformed = [
    { ...aoi, rings: ["not a ring"] },
    {
      ...aoi,
      rings: [
        [
          [0, 0],
          [0, 9],
          [9, 9],
          [9, 0],
        ],
      ],
    },
    {
      ...aoi,
      rings: [
        [
          [0, 0],
          [0, 9],
          [9, "9"],
          [9, 0],
          [0, 0],
        ],
      ],
    },
    {
      ...aoi,
      curveRings: [
        [
          [0, 0],
          [0, 0],
        ],
      ],
    },
    { curveRings: [[[0, 0], { c: [[0, 0], "not a point"] }]], spatialReference },
    { curveRings: [[[0, 0], { a: [[0, 0], [0, 0], 1, 2] }]], spatialReference },
    {
      curveRings: [
        [
          {
            c: [
              [0, 0],
              [1, 1],
            ],
          },
          [0, 0],
        ],
      ],
      spatialReference,
    },
  ];
  for (const shape of malformed) {
    const current = wire();
    current.aoi = shape;
    assert.throws(() => normalizeGeometryEdit(current, id), /invalid Package geometry/);
    const original = wire({ original: true });
    original.geometryEditContext.originalGeometry.aoi = shape;
    assert.throws(
      () => normalizeGeometryEdit(original, id, { original: true }),
      /invalid Package geometry/
    );
  }
  const service = createCatalogueService({
    async request(_path, options) {
      const result = wire({ advanced: options.method === "PATCH" });
      if (options.method === "PATCH") result.aoi = malformed[0];
      return result;
    },
  });
  const base = await service.packageGeometryEditContext(id);
  await assert.rejects(
    service.savePackageGeometryEdit(base, { aoi: { mode: "restoreOriginal" } }),
    /invalid Package geometry/
  );
});

test("stored curves, projected coordinates and meaningful dimensions retain raw evidence and allowed reference operations", () => {
  const response = wire({ original: true });
  const rawPoint = { x: 900000, y: 1200000, z: 15, m: 38, spatialReference: { wkid: 25832 } };
  const rawCurve = {
    hasZ: true,
    hasM: true,
    spatialReference: { wkid: 25832 },
    curvePaths: [
      [
        [900000, 1200000, 6, 0],
        {
          b: [
            [900030, 1200020, 7, 10],
            [900010, 1200010],
            [900010, 1200015],
          ],
        },
      ],
    ],
  };
  const rawSurface = {
    spatialReference: { wkt2: "LOCAL_WKT" },
    curveRings: [[[0, 0], { a: [[0, 0], [1, 1], 0, 1] }]],
  };
  response.detailedGeometry = {
    points: [rawPoint, rawPoint],
    curves: rawCurve,
    surfaces: rawSurface,
  };
  for (const index of [1, 2, 3]) {
    const field = response.geometryEditContext.fields[index];
    field.allowedModes = ["clear", "restoreOriginal"];
    field.replacementReadOnlyReason = "unsupportedGeometry";
  }
  response.geometryEditContext.fields[2].current = summary(["polyline"], 1, null, null);
  response.geometryEditContext.fields[3].current = summary(["polygon"], 1, null, null);
  response.geometryEditContext.currentComplexity = {
    positionCount: null,
    partAndPointFeatureCount: null,
    limitStatus: "unknown",
  };
  const base = normalizeGeometryEdit(response, id, { original: true });
  assert.equal(base.groups[1][0], rawPoint);
  assert.equal(base.groups[2], rawCurve);
  assert.equal(base.groups[3], rawSurface);
  assert.equal(base.originalGroups[2], line);
  assert.deepEqual(
    serializeGeometryEdit(base, {
      "detailedGeometry.points": { mode: "clear" },
      "detailedGeometry.curves": { mode: "restoreOriginal" },
      "detailedGeometry.surfaces": { mode: "clear" },
    }),
    {
      expectedRevision: revision,
      detailedGeometry: {
        points: { mode: "clear" },
        curves: { mode: "restoreOriginal" },
        surfaces: { mode: "clear" },
      },
    }
  );
  assert.throws(
    () =>
      serializeGeometryEdit(base, {
        "detailedGeometry.curves": { mode: "replace", geometry: rawCurve },
      }),
    /unavailable/
  );
});

test("the individual event-backed geometry read bypasses the browser cache without loading edit context", async () => {
  const calls = [];
  const client = createCatalogueClient({
    async fetchImpl(url, options) {
      calls.push({ url, options });
      return Response.json(geometryFromGroups([aoi, [point], line, surface]));
    },
  });
  const result = await createCatalogueService(client).packageGeometry(id);
  assert.deepEqual(result.aoi, aoi);
  assert.equal(calls.length, 1);
  assert.equal(calls[0].url, "/v1/packages/package%20with%20%2F/geometry");
  assert.equal(calls[0].options.cache, "no-store");
});
