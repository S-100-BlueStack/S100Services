import { apiGet } from "../../../shared/api/apiClient.js";
import { getArtifactDownloadUrl } from "../../data/normalizers/productArtifact.js";
import { fetchProductArtifacts } from "../../data/api/productArtifactApi.js";
import { selectPackageValidationArtifacts } from "../../products/domain/packageValidationArtifacts.js";
import { partitionValidationArtifacts } from "../../products/domain/validationArtifactKinds.js";
import {
  PRODUCT_CONTENT_TYPE,
  getProductContentConfiguration,
} from "../../products/domain/productContext.js";
import { getDefaultWorkspaceProductService } from "../../products/services/workspaceProductService.js";

export async function fetchDashboardValidationReports(
  datasetName,
  {
    resolveProduct = (name) => getDefaultWorkspaceProductService().resolveProduct(name),
    fetchArtifacts = fetchProductArtifacts,
    reportType = "internal",
    activity = null,
    get = apiGet,
  } = {}
) {
  const name = String(datasetName ?? "").trim();
  if (!name) throw new Error("The activity does not identify a Product.");

  if (reportType !== "internal" && reportType !== "ic-enc") {
    throw new Error("Unsupported validation report type.");
  }
  if (activity?.packageName) {
    return fetchPackageActivityReports(name, activity, reportType, get);
  }

  const resolution = await resolveProduct(name);
  const productContext = resolution?.product;
  if (
    resolution?.status !== "resolved" ||
    productContext?.datasetName?.trim().toUpperCase() !== name.toUpperCase()
  ) {
    throw new Error("The Product could not be resolved for validation reports.");
  }
  const configuration = getProductContentConfiguration(
    productContext,
    reportType === "ic-enc"
      ? PRODUCT_CONTENT_TYPE.IC_ENC_REPORTS
      : PRODUCT_CONTENT_TYPE.INTERNAL_VALIDATION
  );
  if (configuration?.loaderId !== "electronic-artifacts" || configuration?.implemented !== true) {
    throw new Error("Validation downloads are not available for this Product source.");
  }

  const history = await fetchArtifacts(name, { productContext });
  // Use the same exact Product/specification ownership check as package Analyze.
  // An activity's report ID is not evidence that it owns a downloadable artifact.
  const selection = selectPackageValidationArtifacts(history, productContext);
  return createReportResult(selection.artifacts, reportType, selection.hasUnattributedArtifacts);
}

function createReportResult(artifacts, reportType, hasUnattributedArtifacts) {
  const partition = partitionValidationArtifacts(artifacts);
  const reports = reportType === "ic-enc" ? partition.icEncReports : partition.internalValidation;
  return {
    reports: reports.map((artifact) => ({
      id: artifact.id,
      title: artifact.fileName || "Validation file",
      url: artifact.url,
      generatedAt: artifact.createdAtUtc ?? null,
      artifact,
    })),
    hasUnattributedArtifacts,
    hasUnknownKinds: partition.unknown.length > 0,
  };
}

// The Dashboard row and the authenticated Product-scoped API establish ownership;
// no AOI, current candidate, report filename or activity timestamp is used as a proxy.
async function fetchPackageActivityReports(name, activity, reportType, get) {
  if (
    activity.datasetName !== name ||
    activity.links?.history !== true ||
    !["S-57", "S-101"].includes(activity.productSpecification)
  ) {
    throw new Error("Validation downloads are not available for this Product source.");
  }

  const payload = await get(
    `products/${encodeURIComponent(name)}/artifacts`,
    `Validation artifact history could not be loaded for ${name}`
  );
  if (!Array.isArray(payload)) throw new Error("Invalid validation artifact history response.");

  const artifacts = [];
  let hasUnattributedArtifacts = false;
  const counts = new Map();
  for (const record of payload) {
    const id = record?.artifactId ?? record?.ArtifactId;
    const key = typeof id === "string" ? id.toLowerCase() : null;
    counts.set(key, (counts.get(key) ?? 0) + 1);
  }
  for (const record of payload) {
    const id = record?.artifactId ?? record?.ArtifactId;
    const candidateId = record?.candidateId ?? record?.CandidateId;
    const kind = record?.kind ?? record?.Kind;
    const fileName = record?.fileName ?? record?.FileName;
    const originalReportUrl = `/artifacts/${id}/download`;
    const url = getArtifactDownloadUrl(originalReportUrl, id);
    if (
      !url ||
      typeof candidateId !== "string" ||
      !candidateId.trim() ||
      typeof fileName !== "string" ||
      !fileName.trim() ||
      counts.get(id.toLowerCase()) !== 1
    ) {
      hasUnattributedArtifacts = true;
      continue;
    }
    artifacts.push({
      id,
      candidateId,
      datasetName: name,
      productSpecification: activity.productSpecification,
      kind,
      fileName,
      createdAtUtc: record.createdAtUtc ?? record.CreatedAtUtc,
      url,
      ...(kind === "IcEncReport" ? { originalReportUrl } : {}),
    });
  }
  return createReportResult(artifacts, reportType, hasUnattributedArtifacts);
}
