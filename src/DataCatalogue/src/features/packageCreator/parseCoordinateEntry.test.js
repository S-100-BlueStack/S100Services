import assert from "node:assert/strict";
import test from "node:test";
import { COORDINATE_LIMITS, parseCoordinateEntry } from "./parseCoordinateEntry.js";

function parse(text, options = {}) {
  return parseCoordinateEntry({ text, type: "point", format: "dd", order: "lat-lon", ...options });
}

function valid(text, options) {
  const result = parse(text, options);
  assert.deepEqual(result.errors, []);
  return result.batch;
}

function invalid(text, reason, options) {
  const result = parse(text, options);
  assert.equal(result.batch, undefined);
  assert.match(result.errors.join("\n"), reason);
}

const xy = (batch) => batch.rows.map(({ position }) => position);

test("DD accepts explicit axis order, supported separators and decimal commas without rounding", () => {
  const batch = valid(
    " 55.724616712345, 12.633383312345\n\n-55.5; +12.25\r\n55\t-12\n55 12\n55,25;12,75\n55,25\t12,75\n"
  );
  assert.deepEqual(xy(batch), [
    [12.633383312345, 55.724616712345],
    [12.25, -55.5],
    [-12, 55],
    [12, 55],
    [12.75, 55.25],
    [12.75, 55.25],
  ]);
  assert.deepEqual(
    batch.rows.map(({ line }) => line),
    [1, 3, 4, 5, 6, 7]
  );
  assert.deepEqual(xy(valid("-12.5, 55.25\n180 90\n-180 -90", { order: "lon-lat" })), [
    [-12.5, 55.25],
    [180, 90],
    [-180, -90],
  ]);
  invalid("120, 55", /Line 1: Latitude/, { order: "lat-lon" });
  assert.deepEqual(xy(valid("120, 55", { order: "lon-lat" })), [[120, 55]]);
});

test("DDM uses hemisphere order, both prime forms, decimal commas and signed conversion", () => {
  const options = { format: "ddm", order: "ignored" };
  const batch = valid(
    "55° 43.477'N - 012° 38.003'E\n012° 38,450′w; 55° 43,820′s\n0° 0'N 180° 0'E\n90° 0′S - 0° 0′W",
    options
  );
  assert.deepEqual(xy(batch).slice(0, 3), [
    [12 + 38.003 / 60, 55 + 43.477 / 60],
    [-(12 + 38.45 / 60), -(55 + 43.82 / 60)],
    [180, 0],
  ]);
  assert.equal(batch.rows[3].position[0], -0);
  assert.equal(batch.rows[3].position[1], -90);
  for (const [text, reason] of [
    ["55° 60'N - 12° 0'E", /Minutes/],
    ["90° 0.1'N - 12° 0'E", /Latitude/],
    ["55° 0'N - 180° 1'E", /Longitude/],
    ["55° 0'N - 12° 0'N", /one N\/S and one E\/W/],
    ["-55° 0'N - 12° 0'E", /Use degrees/],
    ["55° -1'N - 12° 0'E", /Use degrees/],
    ["55° 1' 2\"N - 12° 0'E", /Use degrees/],
    ["55° 1'N12° 0'E", /separated/],
    ["55° 1'N - 12° 0'", /hemisphere-tagged/],
    ["55° 1'N - 12° 0'E extra", /hemisphere-tagged/],
  ])
    invalid(text, reason, options);
});

test("invalid DD rows preserve physical line errors and cannot produce a partial batch", () => {
  for (const text of [
    "55,7246167,12,6333833",
    "55, 12, 3",
    "55;;12",
    "55,",
    "55 12 3",
    "latitude,longitude",
    "1: 55,12",
    "55e0,12",
    "Infinity,12",
    "NaN,12",
    "55N,12E",
    "55..1,12",
    "55 12; 13",
  ])
    invalid(text, /Line 1: Enter exactly two/);
  const result = parse("55,12\r\n\r\n91,12\r\n55,181\r\n\n55,12junk");
  assert.deepEqual(result.errors, [
    "Line 3: Latitude must be between -90 and 90 degrees.",
    "Line 4: Longitude must be between -180 and 180 degrees.",
    "Line 6: Enter exactly two decimal degrees. Use a semicolon or tab for decimal commas.",
  ]);
  assert.equal(result.batch, undefined);
  invalid("", /one coordinate pair/);
  invalid("55,12", /Select a geometry/, { order: "auto" });
});

test("input limits reject entire batches, including excessive whitespace", () => {
  const repeated = Array.from({ length: COORDINATE_LIMITS.positions }, () => "55,12").join("\n");
  assert.equal(valid(repeated).rows.length, 1000);
  invalid(`${repeated}\n55,12`, /1,000 positions/);
  invalid(" ".repeat(COORDINATE_LIMITS.characters + 1), /131,072 characters/);
  assert.equal(valid("55,12".padEnd(COORDINATE_LIMITS.characters)).rows.length, 1);
});

test("points preserve duplicates and line batches retain a single ordered path", () => {
  const values = [
    [12, 55],
    [13, 56],
    [12, 55],
  ];
  assert.deepEqual(xy(valid("55,12\n56,13\n55,12")), values);
  assert.deepEqual(xy(valid("55,12\n\n56,13\n55,12", { type: "polyline" })), values);
  invalid("55,12", /two distinct/, { type: "polyline" });
  invalid("55,12\n55,12", /two distinct/, { type: "polyline" });
  invalid("55,-179\n55,179", /date line/, { type: "polyline" });
});

test("polygon closure and winding normalization preserve source rows", () => {
  const options = { type: "polygon", order: "lon-lat" };
  const open = valid("12,55\n13,55\n13,56\n12,56", options);
  const clockwise = [
    [12, 55],
    [12, 56],
    [13, 56],
    [13, 55],
    [12, 55],
  ];
  assert.deepEqual(open.ring, clockwise);
  assert.deepEqual(xy(open), [
    [12, 55],
    [13, 55],
    [13, 56],
    [12, 56],
  ]);
  assert.deepEqual(open.notes, [
    "Exterior ring closed.",
    "Exterior winding normalized to clockwise.",
  ]);
  const closed = valid(clockwise.map((position) => position.join(",")).join("\n"), options);
  assert.deepEqual(closed.ring, clockwise);
  assert.equal(closed.rows.length, 5);
  assert.deepEqual(closed.notes, []);
  const closedReverse = valid("12,55\n13,55\n13,56\n12,56\n12,55", options);
  assert.deepEqual(closedReverse.ring, clockwise);
  assert.deepEqual(closedReverse.notes, ["Exterior winding normalized to clockwise."]);
  for (const [text, reason] of [
    ["12,55\n13,55", /three distinct/],
    ["12,55\n13,55\n14,55", /overlap|noncollinear/],
    ["12,55\n13,56\n12,56\n13,55", /intersect/],
    ["12,55\n13,55\n13,56\n13,55\n12,56", /repeated|overlap/],
    ["12,55\n13,55\n13,55\n12,56", /repeated|overlap/],
    ["-179,55\n179,55\n179,56", /date line/],
    ["12,55\n14,55\n13,55\n13,56", /overlap/],
  ])
    invalid(text, reason, options);
});
