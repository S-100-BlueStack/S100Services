import { getArtifactDownloadUrl } from "../../data/normalizers/productArtifact.js";

const emptyGuid = "00000000-0000-0000-0000-000000000000";
const rootOrHttpUrl = /^(?:https?:\/\/|\/(?!\/))/i;

function foldOwner(name) {
  // ENC identifiers allow ASCII case-insensitive matching. Keep other code
  // points exact so an uppercase expansion cannot equate two different owners.
  return name.replace(/[a-z]/g, (character) => character.toUpperCase());
}

export function getIcEncReportArtifact(artifact, expectedDatasetName, selectedUrl) {
  if (
    artifact?.kind !== "IcEncReport" ||
    typeof artifact.fileName !== "string" ||
    !artifact.fileName.trim() ||
    typeof artifact.datasetName !== "string" ||
    typeof expectedDatasetName !== "string" ||
    !expectedDatasetName.trim() ||
    typeof artifact.id !== "string" ||
    artifact.id === emptyGuid ||
    typeof selectedUrl !== "string" ||
    selectedUrl !== artifact.url
  ) {
    return null;
  }
  const url = getArtifactDownloadUrl(selectedUrl, artifact.id);
  if (!url || selectedUrl !== url || !rootOrHttpUrl.test(url) || /[\s\\]/u.test(url)) return null;

  // Dataset ownership comes from the authenticated history response, while
  // the generic download route binds the link to the exact artifact ID.
  const originalUrl = artifact.originalReportUrl;
  if (
    getArtifactDownloadUrl(originalUrl, artifact.id) !== url ||
    foldOwner(artifact.datasetName) !== foldOwner(expectedDatasetName)
  )
    return null;
  return Object.freeze({
    id: artifact.id,
    datasetName: artifact.datasetName,
    fileName: artifact.fileName,
    kind: artifact.kind,
    originalReportUrl: originalUrl,
    url,
  });
}
