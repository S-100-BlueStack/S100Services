import { apiRequest } from "../../../shared/api/apiClient.js";
import { PRODUCT_JOB_OPERATION } from "../../products/domain/productJob.js";
import { runProductJob } from "../../products/services/productJobService.js";
import { readProductWorkflowTarget } from "./productApi.js";
import { startProductJob } from "./productJobApi.js";

export function exportProduct(datasetName) {
  return runProductJob({
    datasetName,
    operationType: PRODUCT_JOB_OPERATION.EXPORT,
    startJob: async () => {
      const target = await readProductWorkflowTarget(datasetName);
      if (!target.success) return target;
      const { packageName, datasetName: canonicalName, specification } = target.data;
      if (packageName) return startProductJob(buildExportRequestPath(packageName));
      if (specification !== "S-102") {
        return { success: false, errorMessage: "No mapped ENC package is available to export." };
      }
      return startProductJob(
        `datasets/${encodeURIComponent(canonicalName)}/exports?productSpecification=${encodeURIComponent(specification)}`
      );
    },
  });
}

export async function exportRollback(datasetName) {
  const target = await readProductWorkflowTarget(datasetName);
  if (!target.success) return target;
  const { packageName, packageId, datasetName: canonicalName, specification } = target.data;
  if (packageName && packageId) {
    return apiRequest(`packages/${encodeURIComponent(packageName)}/discard`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ packageId }),
    });
  }
  return apiRequest(
    `products/${encodeURIComponent(canonicalName)}/discard?productSpecification=${encodeURIComponent(specification)}`,
    { method: "PUT" }
  );
}

export function buildExportRequestPath(packageName) {
  return `datasets/${encodeURIComponent(packageName)}/exports?productSpecification=S-101`;
}
