import assert from "node:assert/strict";
import test from "node:test";
import { normalizeArtifactHistory } from "./productArtifact.js";

const id = "11111111-1111-4111-8111-111111111111";
const artifact = {
  Id: id,
  TrackId: "track",
  RevisionId: "revision",
  DatasetName: "Exact Product",
  ProductSpecification: "S101",
  Kind: "InternalValidationReport",
  FileName: "diagnostic.xml",
  MediaType: "application/xml",
  Url: `/artifact/${id}/download`,
};

test("artifact history preserves backend Product, track, revision and owner URL metadata", () => {
  const [normalized] = normalizeArtifactHistory({ Data: [artifact] });
  assert.equal(normalized.datasetName, artifact.DatasetName);
  assert.equal(normalized.productSpecification, artifact.ProductSpecification);
  assert.equal(normalized.trackId, artifact.TrackId);
  assert.equal(normalized.revisionId, artifact.RevisionId);
  assert.ok(normalized.url.endsWith(artifact.Url));
  assert.equal(normalized.productSpecificationLabel, "S-101");
});

test("artifact normalization retains missing ownership rather than manufacturing it", () => {
  const [normalized] = normalizeArtifactHistory({ data: [{ id, url: artifact.Url }] });
  assert.equal(normalized.datasetName, undefined);
  assert.equal(normalized.productSpecification, undefined);
});

test("artifact history retains existing URL security and API-relative rebasing", () => {
  assert.deepEqual(
    normalizeArtifactHistory({
      Data: [{ ...artifact, Url: `https://evil.example${artifact.Url}` }],
    }),
    []
  );
  assert.deepEqual(
    normalizeArtifactHistory({ Data: [{ ...artifact, Url: "javascript:alert(1)" }] }),
    []
  );
  assert.deepEqual(
    normalizeArtifactHistory({ Data: [{ ...artifact, Url: "/api" + artifact.Url }] }),
    []
  );
});

test("plural artifact downloads preserve exact ID and configured API origin", () => {
  const url = `/artifacts/${id}/download`;
  assert.ok(normalizeArtifactHistory([{ ...artifact, Url: url }])[0].url.endsWith(url));
  for (const invalid of [`https://evil.example${url}`, `//evil.example${url}`, `${url}?other=1`]) {
    assert.deepEqual(normalizeArtifactHistory([{ ...artifact, Url: invalid }]), []);
  }
});

test("canonical artifact metadata derives an exact plural download and keeps its candidate", async () => {
  const { normalizeCandidateArtifacts } = await import("./productArtifact.js");
  const artifactId = "11111111-1111-1111-1111-111111111111";
  const candidateId = "22222222-2222-2222-2222-222222222222";
  const value = {
    artifactId,
    candidateId,
    kind: "ValidationDiagnostic",
    fileName: "PRIMARY.vld",
    bytes: 42,
    sha256: "a".repeat(64),
    createdAtUtc: "2026-12-17T10:00:00Z",
  };
  const [artifact] = normalizeCandidateArtifacts([value], "PRIMARY");
  assert.equal(artifact.id, artifactId);
  assert.equal(artifact.candidateId, candidateId);
  assert.equal(artifact.datasetName, "PRIMARY");
  assert.ok(artifact.url.endsWith(`/artifacts/${artifactId}/download`));
  assert.throws(() => normalizeCandidateArtifacts([value, value], "PRIMARY"));
  assert.throws(() => normalizeCandidateArtifacts([{ ...value, candidateId: null }], "PRIMARY"));
});
