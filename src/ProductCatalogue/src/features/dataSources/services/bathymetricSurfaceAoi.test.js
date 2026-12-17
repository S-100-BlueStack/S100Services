import assert from "node:assert/strict";
import test from "node:test";

import { createDataSourceRegistry } from "../config/dataSourceRegistry.js";
import { normalizeDataSourcePayload } from "./dataSourceNormalizer.js";

const registry = createDataSourceRegistry({ env: { VITE_ENABLE_S102: "true" } });
const source = { ...registry.byId.get("s102"), normalizer: { type: "bathymetric-surface-aoi" } };
const rectangle = {
  rings: [
    [
      [10, 55],
      [10, 56],
      [11, 56],
      [11, 55],
      [10, 55],
    ],
  ],
  spatialReference: { wkid: 4326, latestWkid: 4326 },
};

function aoi(name, externalExport = { DatasetName: name }) {
  return {
    Geometry: JSON.stringify(rectangle),
    Attributes: {
      DatasetName: name,
      ProductSpecification: "S-102",
      BathymetricSurface: externalExport,
    },
  };
}

test("external export states remain independent of legacy Product status", () => {
  const cases = [
    ["Idle", "Idle"],
    ["Exporting", "Exporting"],
    ["Error", "Export failed"],
    ["ReadyForDistribution", "Ready for distribution"],
    ["Sending", "Sending"],
    ["Submitted", "Submitted"],
    ["DeliveryNeedsReview", "Delivery needs review"],
    ["Accepted", "Unknown"],
    [null, "Unknown"],
    [undefined, "Unknown"],
    [0, "Unknown"],
    ["toString", "Unknown"],
  ];
  const normalized = normalizeDataSourcePayload(
    cases.map(([Status], index) => {
      const name = `102Test-${index}.h5`;
      return aoi(name, {
        DatasetName: name.toUpperCase(),
        Status,
        Edition: index === 1 ? 7 : null,
        ExportId: "synthetic-export-id",
        ValidationArtifactId: "synthetic-validation-id",
        DeliveryId: "synthetic-delivery-id",
        DeliveryMode: 1,
      });
    }),
    source
  );

  for (const [index, [status, label]] of cases.entries()) {
    const product = normalized.products[index];
    assert.equal(product.bathymetricSurfaceStatus, label === "Unknown" ? "Unknown" : status);
    assert.equal(product.bathymetricSurfaceStatusLabel, label);
    assert.equal(product.candidateEdition, index === 1 ? 7 : undefined);
    assert.equal(product.status, undefined);
    assert.equal(product.edition, undefined);
    assert.equal(product.update, undefined);
    assert.equal(product.workUnitStatus, undefined);
    assert.equal(product.deliveryMode, undefined);
  }
  assert.doesNotMatch(JSON.stringify(normalized.products), /synthetic-/);
  assert.deepEqual(normalized.layers[0].data.features[0].geometry, rectangle);
  assert.deepEqual(normalized.identities[0], { sourceId: "s102", productKey: "102TEST-0.H5" });
  assert.equal(normalized.products[0].datasetName, "102Test-0.h5");
});

test("missing external state is Unknown and a successful bare empty array is valid", () => {
  const missing = aoi("  MixedCase.h5  ");
  delete missing.Attributes.BathymetricSurface;
  const nullable = aoi("MixedCase", null);
  const invalidEdition = aoi("Third", { DatasetName: "Third", Edition: "2" });
  const normalized = normalizeDataSourcePayload([missing, nullable, invalidEdition], source);
  assert.deepEqual(
    normalized.products.map(({ datasetName, bathymetricSurfaceStatus, candidateEdition }) => [
      datasetName,
      bathymetricSurfaceStatus,
      candidateEdition,
    ]),
    [
      ["MixedCase.h5", "Unknown", undefined],
      ["MixedCase", "Unknown", undefined],
      ["Third", "Unknown", undefined],
    ]
  );
  assert.deepEqual(normalizeDataSourcePayload([], source), {
    sourceId: "s102",
    identities: [],
    products: [],
    layers: [{ layerId: "s102-products", data: { features: [] } }],
  });
});

test("malformed payloads and contradictory dataset owners fail the complete source", () => {
  const wrongSpec = aoi("WRONG");
  wrongSpec.Attributes.ProductSpecification = "S101";
  const good = aoi("MixedCase.h5");
  const malformedGeometry = [
    { rings: [] },
    { ...rectangle, spatialReference: { wkid: 3857 } },
    { ...rectangle, spatialReference: { wkid: 4326, latestWkid: 3857 } },
    {
      ...rectangle,
      rings: [
        [
          [10, 55],
          [10, 56],
          [11, 56],
          [11, 55],
          [10, 56],
        ],
      ],
    },
    {
      ...rectangle,
      rings: [
        [
          [10, 55],
          [11, 56],
          [11, 55],
          [10, 56],
          [10, 55],
        ],
      ],
    },
    {
      ...rectangle,
      rings: [
        [
          [10, 55],
          [10, 55],
          [11, 55],
          [11, 55],
          [10, 55],
        ],
      ],
    },
    {
      ...rectangle,
      rings: [
        [
          [10, 55],
          [10, 95],
          [11, 95],
          [11, 55],
          [10, 55],
        ],
      ],
    },
    {
      ...rectangle,
      rings: [
        [
          [10, 55],
          [10, null],
          [11, 56],
          [11, 55],
          [10, 55],
        ],
      ],
    },
  ];

  assert.throws(() => normalizeDataSourcePayload({ Data: [] }, source), /invalid AOI response/);
  for (const row of [wrongSpec, aoi(42), aoi(" "), { ...good, Attributes: null }]) {
    assert.throws(() => normalizeDataSourcePayload([row], source), /identity or specification/);
  }
  for (const externalExport of [{}, "Idle", { DatasetName: "MixedCase" }]) {
    assert.throws(
      () => normalizeDataSourcePayload([aoi("MixedCase.h5", externalExport)], source),
      /contradictory external export owner/
    );
  }
  assert.throws(
    () => normalizeDataSourcePayload([good, aoi(" MIXEDCASE.H5 ")], source),
    /duplicate product identity/
  );
  for (const Geometry of [rectangle, "", "{", ...malformedGeometry.map((g) => JSON.stringify(g))]) {
    assert.throws(
      () => normalizeDataSourcePayload([good, { ...aoi("invalid"), Geometry }], source),
      /invalid WGS84 AOI rectangle/
    );
  }
});
