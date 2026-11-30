import assert from "node:assert/strict";
import test from "node:test";
import { createDetailedGeometry } from "./detailedGeometry.js";

function sr(wkid, isWebMercator = false) {
  return { wkid, isWebMercator, equals: (other) => other?.wkid === wkid };
}
const geographic = sr(4326);
const mercator = sr(3857, true);
const point = (x, y, spatialReference = geographic) => ({
  type: "point",
  x,
  y,
  spatialReference,
});
function line(paths, spatialReference = geographic) {
  const positions = paths.flat();
  const x = positions.map(([value]) => value);
  const y = positions.map(([, value]) => value);
  return {
    type: "polyline",
    paths,
    spatialReference,
    extent: {
      xmin: Math.min(...x),
      xmax: Math.max(...x),
      ymin: Math.min(...y),
      ymax: Math.max(...y),
    },
  };
}

const shell = [
  [12, 54],
  [12, 58],
  [14, 58],
  [14, 54],
  [12, 54],
];
const hole = [
  [12.1, 55],
  [13.5, 55],
  [13.5, 57],
  [12.1, 57],
  [12.1, 55],
];
const island = [
  [15, 56],
  [15, 57],
  [16, 57],
  [16, 56],
  [15, 56],
];
const surfaces = { rings: [shell, hole, island], spatialReference: { wkid: 4326 } };

function fixture(overrides = {}) {
  return createDetailedGeometry({
    polygon: { prepare: (value) => value, combine: () => null },
    linearize: (value) => value,
    ...overrides,
  });
}

test("mixed details preserve exact point order, repeated positions, separate paths and surface rings", () => {
  const a = { type: "polygon", spatialReference: geographic };
  const b = { ...a };
  const ops = fixture({
    polygon: {
      prepare: (value) => value,
      combine(polygons) {
        assert.deepEqual(polygons, [a, b]);
        return surfaces;
      },
    },
  });
  const paths = [
    [
      [12.999999999, 55],
      [13, 56],
    ],
    [
      [16, 57],
      [17, 58],
    ],
  ];
  const items = [point(13, 56), a, point(12, 55), line(paths), point(13, 56), b];
  const draft = ops.combine(items.map(ops.prepare));
  assert.deepEqual(draft.points.points, [
    [13, 56],
    [12, 55],
    [13, 56],
  ]);
  assert.deepEqual(draft.curves.paths, paths);
  assert.deepEqual(draft.surfaces, surfaces);
  assert.deepEqual(draft.aoi.rings[0], [
    [12, 54],
    [12, 58],
    [17, 58],
    [17, 54],
    [12, 54],
  ]);
});

test("fallback pads only collapsed axes, clamps WGS 84 bounds and omits absent groups", () => {
  const ops = fixture();
  const build = (...values) => ops.combine(values.map(ops.prepare));
  const pad = 0.000005;
  assert.equal(build(), null);
  assert.deepEqual(Object.keys(build(point(180, 90))), ["aoi", "points"]);
  assert.deepEqual(build(point(180, 90)).aoi.rings[0], [
    [180 - pad, 90 - pad],
    [180 - pad, 90],
    [180, 90],
    [180, 90 - pad],
    [180 - pad, 90 - pad],
  ]);
  assert.deepEqual(build(point(12, 55), point(12, 55)).aoi, build(point(12, 55)).aoi);
  assert.deepEqual(
    build(
      line([
        [
          [12, 55],
          [12, 56],
        ],
      ])
    ).aoi.rings[0],
    [
      [12 - pad, 55],
      [12 - pad, 56],
      [12 + pad, 56],
      [12 + pad, 55],
      [12 - pad, 55],
    ]
  );
  assert.deepEqual(
    build(
      line([
        [
          [12, 55],
          [13, 55],
        ],
      ])
    ).aoi.rings[0],
    [
      [12, 55 - pad],
      [12, 55 + pad],
      [13, 55 + pad],
      [13, 55 - pad],
      [12, 55 - pad],
    ]
  );
});

test("projected vertices determine the fallback rectangle after curve linearization", () => {
  const raw = line(
    [
      [
        [10, 20],
        [30, 40],
      ],
    ],
    mercator
  );
  const straight = line(
    [
      [
        [10, 20],
        [20, 50],
        [30, 40],
      ],
    ],
    mercator
  );
  const projected = line([
    [
      [1, 2],
      [2, 5.1],
      [3, 4],
    ],
  ]);
  const ops = fixture({
    linearize(value) {
      assert.equal(value, raw);
      return straight;
    },
    projectLine(value) {
      assert.equal(value, straight);
      return projected;
    },
    projectPoint: () => point(0, 3),
  });
  const result = ops.combine([ops.prepare(raw), ops.prepare(point(0, 0, mercator))]);
  assert.deepEqual(result.curves.paths, projected.paths);
  assert.deepEqual(result.points.points, [[0, 3]]);
  assert.deepEqual(result.aoi.rings[0], [
    [0, 2],
    [0, 5.1],
    [3, 5.1],
    [3, 2],
    [0, 2],
  ]);
});

test("unsupported dimensions, wrap, empty/degenerate paths and invalid projection are rejected", () => {
  const ops = fixture({ projectPoint: () => point(181, 0) });
  const cases = [
    [{ ...point(0, 0), hasZ: true }, /two-dimensional/],
    [point(Infinity, 0), /finite/],
    [point(20037509, 0, mercator), /visible world/],
    [point(0, 0, mercator), /visible world/],
    [point(0, 0, sr(25832)), /requires a WGS 84 or Web Mercator map/],
    [
      line([
        [
          [12, 55],
          [12, 55],
        ],
      ]),
      /distinct positions/,
    ],
    [
      line([
        [
          [12, 55, 3],
          [13, 56, 3],
        ],
      ]),
      /two-dimensional/,
    ],
    [
      line([
        [
          [-179, 55],
          [179, 56],
        ],
      ]),
      /date line/,
    ],
  ];
  for (const [geometry, reason] of cases) assert.throws(() => ops.prepare(geometry), reason);
  assert.throws(
    () => ops.combine([ops.prepare(point(-179, 55)), ops.prepare(point(179, 55))]),
    /date line/
  );
});

test("installed ArcGIS operators preserve a surface hole and project separate line parts", async (t) => {
  let Polygon;
  try {
    ({ default: Polygon } = await import("@arcgis/core/geometry/Polygon.js"));
  } catch (error) {
    if (error.code !== "ERR_MODULE_NOT_FOUND" || !error.message.includes("'@arcgis/core'")) {
      throw error;
    }
    t.skip("The pinned ArcGIS Core dependency is not installed.");
    return;
  }
  const { loadCreatorGeometry } = await import("./loadAoiGeometry.js");
  const { default: Polyline } = await import("@arcgis/core/geometry/Polyline.js");
  const { default: Point } = await import("@arcgis/core/geometry/Point.js");
  const { execute: intersects } =
    await import("@arcgis/core/geometry/operators/intersectsOperator.js");
  const { geographicToWebMercator } =
    await import("@arcgis/core/geometry/support/webMercatorUtils.js");
  const spatialReference = { wkid: 4326 };
  const { detailed } = await loadCreatorGeometry({ isWebMercator: true });
  const insideHole = new Point({ x: 13, y: 56, spatialReference });
  const overlap = [
    [11, 55],
    [11, 57],
    [12.05, 57],
    [12.05, 55],
    [11, 55],
  ];
  const toMercator = (item) => geographicToWebMercator(item);
  const geometry = [
    new Polygon({ rings: [shell, hole], spatialReference }),
    new Polygon({ rings: [overlap], spatialReference }),
    new Polygon({ rings: [island], spatialReference }),
    new Polyline({
      paths: [
        [
          [12, 55],
          [13, 56],
        ],
        [
          [15, 56],
          [16, 57],
        ],
      ],
      spatialReference,
    }),
    insideHole,
    new Point({ x: 12, y: 55, spatialReference }),
    insideHole,
  ].map(toMercator);
  const result = detailed.combine(geometry.map(detailed.prepare));
  assert.equal(result.surfaces.rings.length, 3);
  assert.equal(result.curves.paths.length, 2);
  assert.deepEqual(result.points.points[0], result.points.points[2]);
  assert.ok(result.points.points[0][0] > result.points.points[1][0]);
  assert.equal(intersects(Polygon.fromJSON(result.surfaces), insideHole), false);
  assert.equal(intersects(Polygon.fromJSON(result.aoi), insideHole), true);
});
