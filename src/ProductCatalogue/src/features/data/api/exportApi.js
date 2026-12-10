import { apiRequest } from "../../../shared/api/apiClient.js";
import { PRODUCT_JOB_OPERATION } from "../../products/domain/productJob.js";
import { runProductJob } from "../../products/services/productJobService.js";
import { startProductJob } from "./productJobApi.js";

export function exportProduct(datasetName) {
  return runProductJob({
    datasetName,
    operationType: PRODUCT_JOB_OPERATION.EXPORT,
    startJob: () => startProductJob(buildExportRequestPath(datasetName)),
  });
}

export function exportRollback(datasetName) {
  return apiRequest(`products/${encodeURIComponent(datasetName)}/discard`, { method: "PUT" });
}

export function buildExportRequestPath(datasetName) {
  return `export/${encodeURIComponent(datasetName)}`;
}
