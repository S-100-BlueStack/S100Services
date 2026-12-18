import { buildUrl } from "../../../shared/api/apiClient.js";

export function normalizeProductArtifact(value) {
  if (!value || typeof value !== "object") return null;
  const read = (name) => value[name] ?? value[name[0].toUpperCase() + name.slice(1)];
  const id = read("id");
  const url = getArtifactDownloadUrl(read("url"), id);
  if (!url) return null;
  return {
    id,
    fileName: read("fileName"),
    mediaType: read("mediaType"),
    createdAtUtc: read("createdAtUtc"),
    url,
    ...Object.fromEntries(
      ["datasetName", "revisionId", "kind"]
        .map((key) => [key, read(key)])
        .filter(([, field]) => field != null)
    ),
  };
}

export function normalizeArtifactHistory(payload) {
  const values = payload?.Data ?? payload?.data ?? payload;
  if (!Array.isArray(values)) throw new Error("Invalid validation artifact history response.");
  return values
    .map((value) => {
      const artifact = normalizeProductArtifact(value);
      if (!artifact) return null;
      const specification = value.ProductSpecification ?? value.productSpecification;
      const kind = value.Kind ?? value.kind;
      return {
        ...artifact,
        trackId: value.TrackId ?? value.trackId,
        revisionId: value.RevisionId ?? value.revisionId,
        datasetName: value.DatasetName ?? value.datasetName,
        productSpecification: specification,
        productSpecificationLabel: { S57: "S-57", S101: "S-101" }[specification] ?? specification,
        kind,
        // Keep the server route for preview verification without changing existing downloads.
        ...(kind === "IcEncReport" ? { originalReportUrl: value.url ?? value.Url } : {}),
      };
    })
    .filter(Boolean);
}

function validArtifactGuid(id) {
  return (
    typeof id === "string" &&
    /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id) &&
    id !== "00000000-0000-0000-0000-000000000000"
  );
}

// Credentialed reads are limited to the exact artifact and the configured API root.
export function getArtifactDownloadUrl(value, id) {
  if (typeof value !== "string" || !validArtifactGuid(id)) return null;
  // The refactored API uses the plural route; retain the exact legacy route for existing consumers.
  for (const resource of ["artifacts", "artifact"]) {
    const route = `${resource}/${id}/download`;
    const url = buildUrl(route);
    const apiPath = new URL(url, "https://product-catalogue.invalid/").pathname;
    if ([route, `/${route}`, url, apiPath].includes(value)) return url;
  }
  return null;
}

// The canonical list is scoped to the requested Product by the backend. Candidate
// association stays explicit; edition/update and filenames are never join keys.
export function normalizeCandidateArtifacts(payload, datasetName) {
  if (!Array.isArray(payload) || typeof datasetName !== "string" || !datasetName.trim()) {
    throw new Error("Invalid candidate artifact response.");
  }
  const seen = new Set();
  return payload.map((value) => {
    const { artifactId, candidateId, kind, fileName, bytes, sha256, createdAtUtc } = value ?? {};
    const route = `artifacts/${artifactId}/download`;
    const url = getArtifactDownloadUrl(route, artifactId);
    if (
      !url ||
      !validArtifactGuid(candidateId) ||
      seen.has(artifactId.toLowerCase()) ||
      typeof kind !== "string" ||
      !kind.trim() ||
      typeof fileName !== "string" ||
      !fileName.trim() ||
      /[/\\]/.test(fileName) ||
      [...fileName].some((char) => char.charCodeAt(0) < 32) ||
      !Number.isSafeInteger(bytes) ||
      bytes < 0 ||
      typeof sha256 !== "string" ||
      !/^[0-9a-f]{64}$/i.test(sha256) ||
      typeof createdAtUtc !== "string" ||
      !Number.isFinite(Date.parse(createdAtUtc))
    ) {
      throw new Error("Invalid or ambiguous candidate artifact metadata.");
    }
    seen.add(artifactId.toLowerCase());
    return {
      id: artifactId,
      candidateId,
      datasetName,
      kind,
      fileName,
      bytes,
      sha256,
      createdAtUtc,
      url,
      ...(kind === "IcEncReport" ? { originalReportUrl: route } : {}),
    };
  });
}
