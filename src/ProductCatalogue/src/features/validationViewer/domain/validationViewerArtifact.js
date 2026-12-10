import { getArtifactDownloadUrl } from "../../data/normalizers/productArtifact.js";

const internalKinds = new Set(["ValidationReport", "ValidationDiagnostic"]);

// The caller supplies an existing authorized download, not a guessed report URL.
// Recheck its identity and API origin before permitting a credentialed body read.
export function getValidationViewerArtifact(artifact, expectedDatasetName) {
  if (!artifact || typeof artifact.fileName !== "string" || !/\.vld$/i.test(artifact.fileName)) {
    return null;
  }
  if (artifact.kind != null && !internalKinds.has(artifact.kind)) return null;
  const url = getArtifactDownloadUrl(artifact.url, artifact.id);
  const datasetName = artifact.datasetName;
  if (
    !url ||
    typeof datasetName !== "string" ||
    !datasetName.trim() ||
    (expectedDatasetName != null &&
      (typeof expectedDatasetName !== "string" ||
        expectedDatasetName.trim().toUpperCase() !== datasetName.trim().toUpperCase()))
  )
    return null;
  return Object.freeze({
    id: artifact.id,
    fileName: artifact.fileName,
    url,
    datasetName,
    revisionId: artifact.revisionId ?? null,
    createdAtUtc: artifact.createdAtUtc ?? null,
    kind: artifact.kind ?? null,
  });
}
