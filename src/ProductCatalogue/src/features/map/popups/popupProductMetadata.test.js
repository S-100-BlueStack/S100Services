import assert from "node:assert/strict";
import test from "node:test";

import { createPopupProductMetadataColumns } from "./popupProductMetadata.js";
import { normalizeElectronicProductResponse } from "../../data/normalizers/productResponse.js";
import { mergePopupProductRefreshAttributes } from "./popupBackendSync.js";

function exportMetadata(items) {
  const byStandard = Object.fromEntries(items.map((item) => [item.standard, item]));
  return { standards: items.map((item) => item.standard), byStandard };
}

test("S-101 popup keeps one source-local column and folds matching export metadata into it", () => {
  const columns = createPopupProductMetadataColumns({
    sourceId: "s101",
    sourceLabel: "S-101",
    edition: 4,
    update: 2,
    status: 1,
    exportMetadata: exportMetadata([
      { standard: "S100", label: "S-101", edition: 5, update: 0, status: 11 },
    ]),
  });

  assert.equal(columns.length, 1);
  assert.equal(columns[0].label, "S-101");
  assert.deepEqual(columns[0].item, {
    edition: 5,
    update: 0,
    status: 11,
    date: undefined,
    errorMessage: undefined,
    validationArtifacts: [],
  });
});

test("S-57 popup ignores related S-101 tracks and shows only the selected source metadata", () => {
  const columns = createPopupProductMetadataColumns({
    sourceId: "s57",
    sourceLabel: "S-57",
    edition: 3,
    update: 7,
    status: 1,
    exportMetadata: exportMetadata([
      { standard: "S100", label: "S-101", edition: 12, update: 4, status: 11 },
    ]),
  });

  assert.equal(columns.length, 1);
  assert.equal(columns[0].label, "S-57");
  assert.equal(columns[0].item.edition, 3);
  assert.equal(columns[0].item.update, 7);
  assert.equal(columns[0].item.status, 1);
});

test("failed S-57 export enriches the S-57 column instead of adding another column", () => {
  const artifact = { fileName: "validation.txt", url: "/api/validation.txt" };
  const columns = createPopupProductMetadataColumns({
    sourceId: "s57",
    sourceLabel: "S-57",
    edition: 3,
    update: 7,
    status: 1,
    exportMetadata: exportMetadata([
      { standard: "S100", label: "S-101", edition: 12, update: 4, status: 11 },
      {
        standard: "S57",
        label: "S-57",
        edition: 4,
        update: 0,
        status: 15,
        errorMessage: "Validation failed",
        validationArtifacts: [artifact],
      },
    ]),
  });

  assert.equal(columns.length, 1);
  assert.equal(columns[0].label, "S-57");
  assert.equal(columns[0].item.edition, 4);
  assert.equal(columns[0].item.update, 0);
  assert.equal(columns[0].item.status, 15);
  assert.equal(columns[0].item.errorMessage, "Validation failed");
  assert.deepEqual(columns[0].item.validationArtifacts, [artifact]);
});

const packageContext = {
  workUnit: {
    kind: "package",
    primaryMemberKey: "s101",
    members: [
      { key: "s101", label: "S-101", exportStandard: "S100" },
      { key: "s57", label: "S-57", exportStandard: "S57" },
    ],
  },
};
const packageAttributes = {
  status: 1,
  workUnitMetadata: {
    members: {
      s101: { datasetName: "PRIMARY", edition: 2, update: 4, issueDate: "A" },
      s57: { datasetName: "OTHER", edition: 7, update: 0, issueDate: "B" },
    },
  },
  workUnitStatus: {
    workflowStatus: 1,
    members: [
      { key: "s101", datasetName: "PRIMARY", status: 11 },
      { key: "s57", datasetName: "OTHER", status: 15 },
    ],
  },
};
test("package current members render without exports and never borrow workflow status", () => {
  const columns = createPopupProductMetadataColumns(packageAttributes, packageContext);
  assert.deepEqual(
    columns.map(({ item }) => [item.datasetName, item.edition, item.update, item.status]),
    [
      ["PRIMARY", 2, 4, 11],
      ["OTHER", 7, 0, 15],
    ]
  );
  assert.ok(
    columns.every(
      ({ presentation }) =>
        presentation.productIdentity && presentation.statusCell && presentation.compactError
    )
  );
});
for (const [standard, key, index] of [
  ["S100", "s101", 0],
  ["S57", "s57", 1],
]) {
  test(`candidate overlay remains local to ${key}`, () => {
    const current = createPopupProductMetadataColumns(packageAttributes, packageContext);
    const attributes = {
      ...packageAttributes,
      exportMetadata: exportMetadata([
        {
          standard,
          datasetName: packageAttributes.workUnitMetadata.members[key].datasetName,
          edition: 9,
          update: 1,
          date: "Candidate date",
          status: 1,
          errorMessage: "Old failure",
          validationArtifacts: [{ url: "/validation", fileName: "candidate.vld" }],
        },
      ]),
    };
    const columns = createPopupProductMetadataColumns(attributes, packageContext);
    assert.equal(columns[index].item.edition, 9);
    assert.equal(columns[index].item.date, "Candidate date");
    assert.equal(columns[index].item.status, current[index].item.status);
    assert.equal(columns[index].item.errorMessage, current[index].item.errorMessage);
    assert.deepEqual(columns[index].item.validationArtifacts, [
      { url: "/validation", fileName: "candidate.vld" },
    ]);
    assert.deepEqual(columns[1 - index], current[1 - index]);
    assert.equal(columns[index].item.datasetName, current[index].item.datasetName);
  });
}
test("contradictory candidate identity cannot override current package member", () => {
  const value = createPopupProductMetadataColumns(
    {
      ...packageAttributes,
      exportMetadata: exportMetadata([{ standard: "S57", datasetName: "WRONG", edition: 9 }]),
    },
    packageContext
  );
  assert.equal(value[1].item.edition, 7);
});

test("package status columns retain authoritative member error messages without export metadata", () => {
  const columns = createPopupProductMetadataColumns(
    {
      ...packageAttributes,
      workUnitStatus: {
        packageStatus: 4,
        members: [
          { key: "s101", datasetName: "PRIMARY", status: 11, errorMessage: null },
          { key: "s57", datasetName: "OTHER", status: 15, errorMessage: "S-57 compilation failed" },
        ],
      },
    },
    packageContext
  );
  assert.equal(columns[0].item.errorMessage, null);
  assert.equal(columns[1].item.errorMessage, "S-57 compilation failed");
  assert.deepEqual(
    columns.map(({ item }) => item.status),
    [11, 15]
  );
});

test("package display never borrows status or diagnostics without a unique exact AOI member", () => {
  const attributes = structuredClone(packageAttributes);
  attributes.workUnitStatus.members = [
    { key: "s101", datasetName: "OTHER", status: 15, errorMessage: "Wrong product" },
    { key: "s57", datasetName: "OTHER", status: 99, errorMessage: null },
  ];
  attributes.exportMetadata = exportMetadata([
    { standard: "S100", datasetName: "PRIMARY", edition: 9, status: 15, errorMessage: "Old error" },
  ]);
  const [primary, secondary] = createPopupProductMetadataColumns(attributes, packageContext);
  assert.equal(primary.item.edition, 9);
  assert.equal(primary.item.status, undefined);
  assert.equal(primary.item.errorMessage, undefined);
  assert.equal(secondary.item.status, undefined);
  assert.equal(secondary.item.errorMessage, null);
});

test("live hyphenated detail enriches the package table without replacing source status", () => {
  const diagnostic = "The validator reported critical findings.";
  const artifactId = "12345678-1234-1234-1234-123456789abc";
  const attributes = {
    ...packageAttributes,
    workUnitStatus: {
      packageStatus: 4,
      members: [
        { key: "s101", datasetName: "PRIMARY", status: 15, errorMessage: diagnostic },
        { key: "s57", datasetName: "OTHER", status: 11, errorMessage: null },
      ],
    },
  };
  const detail = normalizeElectronicProductResponse({
    Data: {
      Name: "PRIMARY",
      Status: 15,
      ErrorMessage: diagnostic,
      Members: [
        {
          DatasetName: "PRIMARY",
          ProductSpecification: "S-101",
          CurrentEdition: 0,
          CurrentUpdate: 0,
          CandidateEdition: 1,
          CandidateUpdate: 0,
          Status: 15,
          ErrorMessage: diagnostic,
          ValidationArtifacts: [
            { Id: artifactId, FileName: "PRIMARY.vld", Url: `/artifact/${artifactId}/download` },
          ],
        },
        {
          DatasetName: "OTHER",
          ProductSpecification: "S-57",
          CurrentEdition: 1,
          CurrentUpdate: 0,
          CandidateEdition: 2,
          CandidateUpdate: 0,
          Status: 11,
          ErrorMessage: null,
          ValidationArtifacts: [],
        },
      ],
    },
  });
  const refreshed = {
    ...attributes,
    ...mergePopupProductRefreshAttributes(packageContext, detail),
  };
  assert.equal(refreshed.workUnitStatus, attributes.workUnitStatus);
  const columns = createPopupProductMetadataColumns(refreshed, packageContext);
  assert.deepEqual(
    columns.map(({ item }) => [item.datasetName, item.edition, item.update, item.status]),
    [
      ["PRIMARY", 1, 0, 15],
      ["OTHER", 2, 0, 11],
    ]
  );
  assert.equal(columns[0].item.errorMessage, diagnostic);
  assert.deepEqual(
    columns[0].item.validationArtifacts.map(({ id }) => id),
    [artifactId]
  );
  assert.deepEqual(columns[1].item.validationArtifacts, []);
});
