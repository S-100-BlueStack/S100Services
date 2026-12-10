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
