import assert from "node:assert/strict";
import test from "node:test";
import { parseCoordinateEntry } from "../../packageCreator/parseCoordinateEntry.js";
import { createPackageRequest } from "../../packageCreator/createPackageRequest.js";
import { prepareCoordinateShapes } from "./prepareCoordinateShapes.js";
import { createDetailedGeometry } from "./detailedGeometry.js";
import { createAoiGeometry } from "./aoiGeometry.js";

const geographic = { wkid: 4326 };
const mercator = { wkid: 3857, isWebMercator: true };

function batch(text, type = "point") {
  const result = parseCoordinateEntry({ text, type, format: "dd", order: "lon-lat" });
  assert.deepEqual(result.errors, []);
  return result.batch;
}

const forbiddenProjection = () => assert.fail("WGS 84 must not project.");

test("shapes and coalesced preview labels retain every ordinal and actual view reference", () => {
  const input = batch("12.123456789,55\n13,56\n12.123456789,55");
  const calls = [];
  const projected = prepareCoordinateShapes(input, mercator, (position) => {
    calls.push(position);
    return position.map((value) => value * 1000);
  });
  assert.equal(calls.length, 2);
  assert.equal(projected.shapes.length, 3);
  assert.equal(projected.shapes[0].spatialReference, mercator);
  assert.notEqual(projected.shapes[0], projected.shapes[2]);
  assert.deepEqual(projected.shapes[0], projected.shapes[2]);
  assert.deepEqual(
    projected.labels.map(({ text }) => text),
    ["1, 3", "2"]
  );
  const original = prepareCoordinateShapes(input, geographic, forbiddenProjection);
  assert.equal(original.shapes[0].x, 12.123456789);
  assert.equal(original.shapes[0].y, 55);
});

test("one line path and one clockwise polygon ring use the projected source vertices", () => {
  const project = ([x, y]) => [x * 1000, y * 1000];
  const line = prepareCoordinateShapes(batch("12,55\n13,56\n12,55", "polyline"), mercator, project);
  assert.deepEqual(line.shapes[0].paths, [
    [
      [12000, 55000],
      [13000, 56000],
      [12000, 55000],
    ],
  ]);
  const surface = prepareCoordinateShapes(
    batch("12,55\n13,55\n13,56\n12,56", "polygon"),
    mercator,
    project
  );
  assert.deepEqual(surface.shapes[0].rings, [
    [
      [12000, 55000],
      [12000, 56000],
      [13000, 56000],
      [13000, 55000],
      [12000, 55000],
    ],
  ]);
  assert.deepEqual(
    surface.labels.map(({ geometry: { x, y }, text }) => [x, y, text]),
    [
      [12000, 55000, "1"],
      [13000, 55000, "2"],
      [13000, 56000, "3"],
      [12000, 56000, "4"],
    ]
  );
});

test("projection rejects unsupported references, poles, world edges and invalid output", () => {
  assert.throws(
    () => prepareCoordinateShapes(batch("12,55"), { wkid: 25832 }, forbiddenProjection),
    /requires a WGS 84/
  );
  for (const text of ["12,90", "180,55", "12,-86"]) {
    assert.throws(
      () => prepareCoordinateShapes(batch(text), mercator, forbiddenProjection),
      /Line 1:.*visible Web Mercator/
    );
  }
  for (const value of [null, [NaN, 1], [1, Infinity], [20037509, 1], [1, 20037509]]) {
    assert.throws(
      () => prepareCoordinateShapes(batch("12,55"), mercator, () => value),
      /Line 1:.*could not be represented/
    );
  }
  assert.equal(
    prepareCoordinateShapes(batch("180,90"), geographic, forbiddenProjection).shapes[0].x,
    180
  );
});

test("prospective readback validation uses the existing display budget and coverage", () => {
  const detailed = createDetailedGeometry({
    polygon: { combine: () => null },
    linearize: (value) => value,
  });
  const values = Array.from({ length: 10_001 }, () => ({ type: "point", value: [12, 55] }));
  const tooMany = detailed.combine(values);
  assert.throws(() => detailed.validateDisplay(tooMany, null), /invalid detailed Package geometry/);
  const result = detailed.combine(values.slice(0, 2));
  assert.doesNotThrow(() => detailed.validateDisplay(result, null));
  assert.throws(
    () => detailed.validateDisplay(result, { rings: [[[12, 55]]], spatialReference: geographic }),
    /incomplete ring/
  );
});

test("installed SDK projects entered shapes into the same view SR as drawn surfaces and preserves payload forms", async (t) => {
  let Point;
  try {
    ({ default: Point } = await import("@arcgis/core/geometry/Point.js"));
  } catch (error) {
    if (error.code !== "ERR_MODULE_NOT_FOUND" || !error.message.includes("'@arcgis/core'"))
      throw error;
    t.skip("The pinned ArcGIS Core dependency is not installed.");
    return;
  }
  const { default: Polygon } = await import("@arcgis/core/geometry/Polygon.js");
  const { default: Polyline } = await import("@arcgis/core/geometry/Polyline.js");
  const { default: SpatialReference } = await import("@arcgis/core/geometry/SpatialReference.js");
  const { geographicToWebMercator } =
    await import("@arcgis/core/geometry/support/webMercatorUtils.js");
  const { loadCreatorGeometry } = await import("./loadAoiGeometry.js");
  const { detailed, aoi } = await loadCreatorGeometry({ isWebMercator: true });
  const viewSR = new SpatialReference({ wkid: 3857 });
  const project = ([x, y]) => {
    const point = geographicToWebMercator(new Point({ x, y, spatialReference: geographic }));
    return [point.x, point.y];
  };
  const types = { point: Point, polyline: Polyline, polygon: Polygon };
  const construct = (input) =>
    prepareCoordinateShapes(input, viewSR, project).shapes.map(
      ({ type, ...properties }) => new types[type](properties)
    );
  const drawn = new Polygon({
    rings: [
      [
        [10, 55],
        [10, 56],
        [11, 56],
        [11, 55],
        [10, 55],
      ].map(project),
    ],
    spatialReference: viewSR,
  });
  const enteredSurface = construct(batch("12,55\n13,55\n13,56\n12,56", "polygon"));
  const enteredPoints = construct(batch("12,55\n13,56\n12,55"));
  const firstLine = construct(batch("12,55\n12,56", "polyline"));
  const secondLine = construct(batch("13,55\n13,56", "polyline"));
  const items = [drawn, ...enteredPoints, ...firstLine, ...enteredSurface, ...secondLine];
  const result = detailed.combine(items.map(detailed.prepare));
  assert.equal(result.surfaces.rings.length, 2);
  assert.equal(result.curves.paths.length, 2);
  assert.equal(result.points.points.length, 3);
  assert.deepEqual(result.points.points[0], result.points.points[2]);
  assert.ok(Math.abs(result.points.points[0][0] - 12) < 1e-8);
  assert.ok(Math.abs(result.points.points[0][1] - 55) < 1e-8);
  const manual = aoi.combine([aoi.prepare(drawn)]);
  detailed.validateDisplay(result, manual);
  const fields = {
    absoluteUri: "urn:example:coordinate-test",
    calculateSimplifiedAoiIfMissing: true,
  };
  const categories = [{ id: "GeneralSubmission" }];
  const manualOnly = createPackageRequest(fields, categories, manual, null);
  const mixed = createPackageRequest(fields, categories, manual, result);
  const automatic = createPackageRequest(fields, categories, null, result);
  assert.equal(manualOnly.esriJSON, JSON.stringify(manual));
  assert.equal(manualOnly.detailedGeometry, undefined);
  assert.equal(mixed.esriJSON, manualOnly.esriJSON);
  assert.equal(mixed.detailedGeometry.aoi, mixed.esriJSON);
  assert.equal(mixed.calculateSimplifiedAoiIfMissing, undefined);
  assert.equal(automatic.esriJSON, undefined);
  assert.equal(automatic.calculateSimplifiedAoiIfMissing, true);
  assert.equal(automatic.detailedGeometry.aoi, JSON.stringify(result.aoi));
  assert.deepEqual(JSON.parse(automatic.detailedGeometry.points).points, result.points.points);
});

test("adapter doubles combine entered and drawn groups through the existing WGS 84 request path", () => {
  const wgs84 = { ...geographic, equals: (other) => other?.wkid === 4326 };
  const viewSR = { ...mercator, equals: (other) => other?.wkid === 3857 };
  const project = ([x, y]) => [x * 1000, y * 1000];
  const unproject = ([x, y]) => [x / 1000, y / 1000];
  function geometry(shape) {
    if (shape.type === "point") return shape;
    const positions = (shape.rings ?? shape.paths).flat();
    const xs = positions.map(([x]) => x);
    const ys = positions.map(([, y]) => y);
    return {
      ...shape,
      extent: {
        xmin: Math.min(...xs),
        xmax: Math.max(...xs),
        ymin: Math.min(...ys),
        ymax: Math.max(...ys),
      },
    };
  }
  const construct = (input) => prepareCoordinateShapes(input, viewSR, project).shapes.map(geometry);
  let unionCalls = 0;
  const aoi = createAoiGeometry({
    linearize: (value) => value,
    union(polygons) {
      unionCalls++;
      assert.ok(polygons.every((polygon) => polygon.spatialReference === viewSR));
      // This double models two already-disjoint rings; native dissolution is
      // exercised by the installed SDK test above, not claimed by this test.
      return geometry({
        type: "polygon",
        rings: polygons.flatMap(({ rings }) => rings),
        spatialReference: viewSR,
      });
    },
    project: (value) =>
      geometry({
        ...value,
        rings: value.rings.map((ring) => ring.map(unproject)),
        spatialReference: wgs84,
      }),
    isSimple: () => true,
  });
  const detailed = createDetailedGeometry({
    polygon: aoi,
    linearize: (value) => value,
    projectPoint: (value) => ({
      ...value,
      x: value.x / 1000,
      y: value.y / 1000,
      spatialReference: wgs84,
    }),
    projectLine: (value) =>
      geometry({
        ...value,
        paths: value.paths.map((path) => path.map(unproject)),
        spatialReference: wgs84,
      }),
  });
  const drawnSurface = geometry({
    type: "polygon",
    spatialReference: viewSR,
    rings: [
      [
        [10000, 55000],
        [10000, 56000],
        [11000, 56000],
        [11000, 55000],
        [10000, 55000],
      ],
    ],
  });
  const drawnPoint = { type: "point", spatialReference: viewSR, x: 12000, y: 55000 };
  const input = [
    drawnSurface,
    drawnPoint,
    ...construct(batch("13,56\n12,55\n13,56")),
    ...construct(batch("12,55\n13,56", "polyline")),
    ...construct(batch("12,55\n13,55\n13,56\n12,56", "polygon")),
    ...construct(batch("13,55\n13,56", "polyline")),
  ];
  const result = detailed.combine(input.map(detailed.prepare));
  assert.equal(unionCalls, 1);
  assert.equal(result.surfaces.rings.length, 2);
  assert.deepEqual(result.points.points, [
    [12, 55],
    [13, 56],
    [12, 55],
    [13, 56],
  ]);
  assert.deepEqual(result.curves.paths, [
    [
      [12, 55],
      [13, 56],
    ],
    [
      [13, 55],
      [13, 56],
    ],
  ]);
  const manual = aoi.combine([aoi.prepare(drawnSurface)]);
  detailed.validateDisplay(result, manual);
  const categories = [{ id: "GeneralSubmission" }];
  const fields = {
    absoluteUri: "urn:example:coordinate-test",
    calculateSimplifiedAoiIfMissing: true,
  };
  const manualOnly = createPackageRequest(fields, categories, manual, null);
  const mixed = createPackageRequest(fields, categories, manual, result);
  const automatic = createPackageRequest(fields, categories, null, result);
  assert.equal(manualOnly.esriJSON, JSON.stringify(manual));
  assert.equal(manualOnly.detailedGeometry, undefined);
  assert.equal(mixed.esriJSON, manualOnly.esriJSON);
  assert.equal(mixed.detailedGeometry.aoi, mixed.esriJSON);
  assert.equal(mixed.calculateSimplifiedAoiIfMissing, undefined);
  assert.equal(automatic.esriJSON, undefined);
  assert.equal(automatic.calculateSimplifiedAoiIfMissing, true);
  assert.equal(automatic.detailedGeometry.aoi, JSON.stringify(result.aoi));
  assert.deepEqual(JSON.parse(automatic.detailedGeometry.points).points, result.points.points);
  assert.deepEqual(JSON.parse(automatic.detailedGeometry.curves).paths, result.curves.paths);
  assert.deepEqual(JSON.parse(automatic.detailedGeometry.surfaces).rings, result.surfaces.rings);
  const singleton = detailed.combine(construct(batch("12,55")).map(detailed.prepare));
  const repeated = detailed.combine(construct(batch("12,55\n12,55")).map(detailed.prepare));
  assert.deepEqual(singleton.aoi, repeated.aoi);
  assert.equal(singleton.aoi.rings[0][0][0], 12 - 0.000005);
  assert.equal(singleton.aoi.rings[0][0][1], 55 - 0.000005);
  const pointRequest = createPackageRequest(fields, categories, null, singleton);
  assert.deepEqual(JSON.parse(pointRequest.detailedGeometry.points).points, [[12, 55]]);
  assert.equal(pointRequest.calculateSimplifiedAoiIfMissing, true);
  assert.throws(
    () => detailed.combine(construct(batch("-179,55\n179,55")).map(detailed.prepare)),
    /date line/
  );
});
