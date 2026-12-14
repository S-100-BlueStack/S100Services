import assert from "node:assert/strict";
import test from "node:test";

import {
  packageStatusColorConfig,
  statusColorConfig,
} from "../../../shared/config/colorsConfig.js";
import { readBathymetricSurfaceAoiFeatures } from "../services/bathymetricSurfaceAoi.js";
import {
  BATHYMETRIC_SURFACE_STATUS_OPTIONS,
  readBathymetricSurfaceStatus,
  readBathymetricSurfaceStatusHeaderColor,
} from "./bathymetricSurfaceStatus.js";

const cases = [
  ["Idle", "Idle", statusColorConfig[1].header],
  ["Exporting", "Exporting", statusColorConfig[9].header],
  ["ChangesDetected", "Changes detected", statusColorConfig[9].header],
  ["Hold", "Hold", packageStatusColorConfig[5].header],
  ["Error", "Export failed", statusColorConfig[15].header],
  ["ReadyForDistribution", "Ready for distribution", statusColorConfig[11].header],
  ["Sending", "Sending", statusColorConfig[6].header],
  ["Submitted", "Submitted", statusColorConfig[6].header],
  ["AcceptedForDistribution", "Accepted - awaiting registration", statusColorConfig[6].header],
  ["RegistrationFailed", "Registration needs recovery", statusColorConfig[15].header],
  ["ValidationNeedsReview", "Validation needs review", packageStatusColorConfig[5].header],
  ["DeliveryNeedsReview", "Delivery needs review", packageStatusColorConfig[5].header],
  ["Unknown", "Unknown", null],
];

for (const [status, label, header] of cases) {
  test(`${status} retains its external status and uses the intended shared header tone`, () => {
    assert.deepEqual(readBathymetricSurfaceStatus(status), { status, label });
    assert.equal(readBathymetricSurfaceStatusHeaderColor(status), header);
  });
}

test("matching Package and Product states have identical header tones", () => {
  assert.equal(readBathymetricSurfaceStatusHeaderColor("Idle"), packageStatusColorConfig[0].header);
  assert.equal(
    readBathymetricSurfaceStatusHeaderColor("Error"),
    packageStatusColorConfig[4].header
  );
  assert.equal(
    readBathymetricSurfaceStatusHeaderColor("Submitted"),
    packageStatusColorConfig[3].header
  );
  assert.deepEqual(
    BATHYMETRIC_SURFACE_STATUS_OPTIONS.map(({ Id, Name }) => [Id, Name]),
    cases.map(([status, label]) => [status, label])
  );
});

test("unknown, malformed and foreign status values never acquire a known header tone", () => {
  for (const value of [
    undefined,
    null,
    "",
    "Idle ",
    "idle",
    "Accepted",
    "Ready",
    "constructor",
    "__proto__",
    "toString",
    0,
    1,
    15,
    true,
    {},
    [],
  ]) {
    assert.deepEqual(readBathymetricSurfaceStatus(value), { status: "Unknown", label: "Unknown" });
    assert.equal(readBathymetricSurfaceStatusHeaderColor(value), null);
  }
});

test("AOI normalization preserves the authoritative external state without adding ProductState", () => {
  const datasetName = "102Test.h5";
  const geometry = JSON.stringify({
    rings: [
      [
        [10, 55],
        [10, 56],
        [11, 56],
        [11, 55],
        [10, 55],
      ],
    ],
    spatialReference: { wkid: 4326 },
  });

  for (const [status, label, header] of cases) {
    const [feature] = readBathymetricSurfaceAoiFeatures([
      {
        Geometry: geometry,
        Attributes: {
          DatasetName: datasetName,
          ProductSpecification: "S-102",
          BathymetricSurface: { DatasetName: datasetName, Status: status },
        },
      },
    ]);
    assert.equal(feature.properties.bathymetricSurfaceStatus, status);
    assert.equal(feature.properties.bathymetricSurfaceStatusLabel, label);
    assert.equal(
      readBathymetricSurfaceStatusHeaderColor(feature.properties.bathymetricSurfaceStatus),
      header
    );
    assert.equal(Object.hasOwn(feature.properties, "status"), false);
    assert.equal(Object.hasOwn(feature.properties, "workUnitStatus"), false);
  }
});
