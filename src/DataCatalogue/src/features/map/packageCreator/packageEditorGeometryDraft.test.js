import assert from "node:assert/strict";
import test from "node:test";
import {
  editorGroupChanges,
  editorGroupForShape,
  editorTools,
  editorWorkingGroups,
  editorWritableGroups,
} from "./packageEditorGeometryDraft.js";

const sr = { spatialReference: { wkid: 4326 } };
const aoi = {
  rings: [
    [
      [0, 0],
      [0, 8],
      [8, 8],
      [8, 0],
      [0, 0],
    ],
  ],
  ...sr,
};
const point = { x: 2, y: 1, ...sr };
const curve = {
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
  ...sr,
};
const surface = {
  rings: [
    aoi.rings[0],
    [
      [1, 1],
      [2, 1],
      [2, 2],
      [1, 2],
      [1, 1],
    ],
  ],
  ...sr,
};
const points = "detailedGeometry.points";
const curves = "detailedGeometry.curves";
const surfaces = "detailedGeometry.surfaces";

function context(modes) {
  return {
    groups: [aoi, [point, point], curve, surface],
    context: { fields: modes.map((allowedModes) => ({ allowedModes })) },
  };
}

test("all permitted Detailed drawing tools and permissions are derived without changing the map scope", () => {
  const base = context([["replace"], ["replace"], ["clear"], ["replace", "restoreOriginal"]]);
  assert.deepEqual(editorTools(editorWritableGroups(base, {}, "aoi")), [
    "rectangle",
    "polygon",
    "circle",
  ]);
  assert.deepEqual(editorTools(editorWritableGroups(base, {}, "detailed")), [
    "point",
    "polygon",
    "rectangle",
    "circle",
  ]);
  assert.deepEqual(
    editorTools(
      editorWritableGroups(base, { [surfaces]: { mode: "restoreOriginal" } }, "detailed")
    ),
    ["point"]
  );
  assert.equal(editorGroupForShape("aoi", "polygon"), 0);
  assert.equal(editorGroupForShape("detailed", "polygon"), 3);
  assert.equal(editorGroupForShape("detailed", "multipoint"), 1);
  assert.equal(editorGroupForShape("detailed", "polyline"), 2);
});

test("mixed edits stage only changed backend groups and preserve ordered duplicates, paths and rings", () => {
  const base = context([
    ["replace"],
    ["replace", "clear"],
    ["replace", "clear"],
    ["replace", "clear"],
  ]);
  const before = structuredClone(base.groups);
  const added = { x: 5, y: 6, ...sr };
  const working = [aoi, [point, point, added], curve, surface];
  assert.deepEqual(editorGroupChanges(base, before, working, "detailed"), {
    [points]: { mode: "replace", geometries: [point, point, added] },
  });
  const changedCurve = {
    ...curve,
    paths: [
      curve.paths[0],
      [
        [3, 3],
        [4, 3],
      ],
    ],
  };
  const next = [aoi, working[1], changedCurve, surface];
  assert.deepEqual(editorGroupChanges(base, working, next, "detailed"), {
    [curves]: { mode: "replace", geometry: changedCurve },
  });
  assert.deepEqual(
    editorGroupChanges(base, next, [aoi, working[1], changedCurve, null], "detailed"),
    { [surfaces]: { mode: "clear" } }
  );
  assert.deepEqual(editorGroupChanges(base, working, before, "detailed"), { [points]: null });
  assert.deepEqual(editorWorkingGroups(base, { [points]: { mode: "clear" } }), [
    aoi,
    [],
    curve,
    surface,
  ]);
  assert.deepEqual(base.groups, before);
});

test("a missing Clear capability blocks deletion of the last stored feature only", () => {
  const base = context([["replace"], ["replace"], [], []]);
  assert.throws(
    () => editorGroupChanges(base, base.groups, [aoi, [], curve, surface], "detailed"),
    /must retain/
  );
  assert.deepEqual(
    editorGroupChanges(base, base.groups, [aoi, [point], curve, surface], "detailed"),
    { [points]: { mode: "replace", geometries: [point] } }
  );
});
