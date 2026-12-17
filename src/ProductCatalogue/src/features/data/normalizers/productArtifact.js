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

// Credentialed reads are limited to the exact artifact and the configured API root.
export function getArtifactDownloadUrl(value, id) {
  if (
    typeof value !== "string" ||
    typeof id !== "string" ||
    !/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id) ||
    id === "00000000-0000-0000-0000-000000000000"
  )
    return null;
  // The refactored API uses the plural route; retain the exact legacy route for existing consumers.
  for (const resource of ["artifacts", "artifact"]) {
    const route = `${resource}/${id}/download`;
    const url = buildUrl(route);
    const apiPath = new URL(url, "https://product-catalogue.invalid/").pathname;
    if ([route, `/${route}`, url, apiPath].includes(value)) return url;
  }
  return null;
}
