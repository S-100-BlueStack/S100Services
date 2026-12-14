import assert from "node:assert/strict";
import test from "node:test";
import { normalizeElectronicProductResponse } from "./productResponse.js";

test("refactored detail retains both members and selects the requested member's version", () => {
  const part = "12345678-1234-1234-1234-123456789abc";
  const data = {
    Data: {
      Name: "SOURCE",
      Status: 11,
      Members: [
        {
          DatasetName: "SOURCE",
          ProductSpecification: "S101",
          CurrentEdition: 2,
          CurrentUpdate: 1,
          CandidateEdition: 2,
          CandidateUpdate: 2,
          Status: 11,
          ValidationArtifacts: [{ Id: part, Url: `/artifact/${part}/download` }],
        },
        {
          DatasetName: "MAPPED",
          ProductSpecification: "S57",
          CurrentEdition: 5,
          CurrentUpdate: 3,
          Status: 11,
        },
      ],
    },
  };
  const mapped = normalizeElectronicProductResponse(data, "mapped");
  assert.equal(mapped.datasetName, "MAPPED");
  assert.equal(mapped.edition, 5);
  assert.equal(mapped.update, 3);
  assert.equal(mapped.packageStatus, 2);
  assert.equal(mapped.workUnitMetadata.members.s101.datasetName, "SOURCE");
  assert.equal(mapped.exportMetadata.items[0].validationArtifacts[0].id, part);
  assert.deepEqual(normalizeElectronicProductResponse(data, "OTHER"), {});
});

for (const [memberStatus, aggregateStatus, expectedPackageStatus] of [
  [10, 1, 0],
  [15, 15, 4],
]) {
  test(`hyphenated ENC member specifications retain the complete detail at state ${memberStatus}`, () => {
    const failed = memberStatus === 15;
    const diagnostic = failed ? "The validator reported critical findings." : null;
    const artifactId = "12345678-1234-1234-1234-123456789abc";
    const source = {
      DatasetName: "SOURCE",
      ProductSpecification: "S-101",
      CurrentEdition: 0,
      CurrentUpdate: 0,
      IssueDate: null,
      CandidateEdition: 1,
      CandidateUpdate: 0,
      Status: memberStatus,
      Held: false,
      Discarded: false,
      ErrorMessage: diagnostic,
      UpdatedAtUtc: "2026-12-14T11:44:54.4894354",
      ValidationArtifacts: failed
        ? [{ Id: artifactId, FileName: "SOURCE.vld", Url: `/artifact/${artifactId}/download` }]
        : [],
    };
    const mapped = {
      DatasetName: "MAPPED",
      ProductSpecification: "S-57",
      CurrentEdition: 1,
      CurrentUpdate: 0,
      IssueDate: "2026-11-21",
      CandidateEdition: 2,
      CandidateUpdate: 0,
      Status: 11,
      Held: false,
      Discarded: false,
      ErrorMessage: null,
      UpdatedAtUtc: "2026-12-14T11:44:47.3805005",
      ValidationArtifacts: [],
    };
    for (const members of [
      [source, mapped],
      [mapped, source],
    ]) {
      const payload = {
        Data: {
          Name: "SOURCE",
          Status: aggregateStatus,
          ErrorMessage: diagnostic,
          Members: members,
        },
        Success: true,
      };
      const result = normalizeElectronicProductResponse(payload, "SOURCE");
      assert.equal(result.datasetName, "SOURCE");
      assert.equal(result.edition, 0);
      assert.equal(result.update, 0);
      assert.equal(result.packageStatus, expectedPackageStatus);
      assert.deepEqual(result.workUnitMetadata.members, {
        s101: { datasetName: "SOURCE", edition: 0, update: 0, issueDate: undefined },
        s57: { datasetName: "MAPPED", edition: 1, update: 0, issueDate: "2026-11-21" },
      });
      assert.deepEqual(result.packageStatusObservation, {
        sourceDatasetName: "SOURCE",
        status: expectedPackageStatus,
        errorMessage: diagnostic,
        members: {
          s101: { datasetName: "SOURCE", status: memberStatus, errorMessage: diagnostic },
          s57: { datasetName: "MAPPED", status: 11, errorMessage: null },
        },
      });
      assert.equal(result.exportMetadata.byStandard.S100.edition, 1);
      assert.equal(result.exportMetadata.byStandard.S100.update, 0);
      assert.equal(result.exportMetadata.byStandard.S100.status, memberStatus);
      assert.equal(result.exportMetadata.byStandard.S57.datasetName, "MAPPED");
      assert.equal(result.exportMetadata.byStandard.S57.edition, 2);
      assert.equal(result.exportMetadata.byStandard.S57.update, 0);
      assert.equal(result.exportMetadata.byStandard.S57.validationArtifacts.length, 0);
      assert.deepEqual(
        result.exportMetadata.byStandard.S100.validationArtifacts.map(({ id }) => id),
        failed ? [artifactId] : []
      );
      const secondary = normalizeElectronicProductResponse(payload, "mapped");
      assert.equal(secondary.datasetName, "MAPPED");
      assert.equal(secondary.edition, 1);
      assert.equal(secondary.status, 11);
      assert.deepEqual(secondary.workUnitMetadata, result.workUnitMetadata);
      assert.deepEqual(normalizeElectronicProductResponse(payload, "FOREIGN"), {});
    }
  });
}

test("other product specifications do not become ENC members through detail adaptation", () => {
  for (const specification of ["S-102", "S100", "S-100", "constructor"]) {
    const result = normalizeElectronicProductResponse({
      Name: "STANDALONE",
      Status: 1,
      Members: [
        {
          DatasetName: "STANDALONE",
          ProductSpecification: specification,
          CurrentEdition: 1,
          Status: 1,
          CandidateEdition: 2,
        },
      ],
    });
    assert.equal(result.datasetName, "STANDALONE");
    assert.deepEqual(result.workUnitMetadata.members, {});
    assert.equal(result.packageStatusObservation, undefined);
    assert.deepEqual(result.exportMetadata.items, []);
  }
});
