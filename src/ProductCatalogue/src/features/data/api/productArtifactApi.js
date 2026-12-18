import { apiGet } from "../../../shared/api/apiClient.js";
import {
  normalizeArtifactHistory,
  normalizeCandidateArtifacts,
} from "../normalizers/productArtifact.js";

export async function fetchProductArtifacts(datasetName, { productContext, get = apiGet } = {}) {
  const content = productContext?.contentConfiguration;
  if (
    content?.internalValidation?.loaderId !== "electronic-artifacts" &&
    content?.icEncReports?.loaderId !== "electronic-artifacts"
  ) {
    return [];
  }
  if (String(datasetName).toLowerCase() !== productContext.datasetName.toLowerCase()) {
    throw new Error("Product artifact identity mismatch.");
  }
  return normalizeArtifactHistory(
    await get(
      `artifact/${encodeURIComponent(datasetName)}/history`,
      `Validation artifact history could not be loaded for ${datasetName}`
    )
  );
}

// Called with the exact member of a verified canonical Package detail.
export async function fetchCandidateArtifacts(datasetName, { get = apiGet, signal } = {}) {
  if (typeof datasetName !== "string" || !datasetName.trim()) {
    throw new Error("Product artifact identity is required.");
  }
  return normalizeCandidateArtifacts(
    await get(
      `products/${encodeURIComponent(datasetName)}/artifacts`,
      `Artifacts could not be loaded for ${datasetName}`,
      { signal, timeoutMs: 15000, cache: "no-store" }
    ),
    datasetName
  );
}
