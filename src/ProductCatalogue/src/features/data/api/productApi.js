import { apiRequest } from "../../../shared/api/apiClient.js";
import { getApiResultErrorMessage } from "../../../shared/api/apiResult.js";
import { PRODUCT_JOB_OPERATION } from "../../products/domain/productJob.js";
import { runProductJob } from "../../products/services/productJobService.js";
import { normalizeElectronicProductResponse } from "../normalizers/productResponse.js";

const PRODUCT_MUTATION_TIMEOUT_MS = 30 * 1000;
const SELECTED_PRODUCT_REFRESH_TIMEOUT_MS = 15 * 1000;

export async function uploadProduct(datasetName, { onAccepted } = {}) {
  return runProductJob({
    datasetName,
    operationType: PRODUCT_JOB_OPERATION.SEND_TO_ICENC,
    label: "Simulating IC-ENC send",
    onAccepted,
    startJob: async () => {
      const result = await apiRequest(`publication/${encodeURIComponent(datasetName)}`, {
        method: "PUT",
      });
      return result.success
        ? { ...result, data: { ...result.data, jobType: "PublishDataset" } }
        : result;
    },
  });
}

export async function changeFreezeState(datasetName, state) {
  return apiRequest(`products/${encodeURIComponent(datasetName)}/hold`, {
    method: state === true ? "PUT" : "DELETE",
    timeoutMs: PRODUCT_MUTATION_TIMEOUT_MS,
    headers: {
      "Content-Type": "application/json",
    },
  });
}

export async function fetchProductPropertiesByDatasetName(datasetName) {
  if (!datasetName) {
    return {
      success: false,
      errorMessage: "Cannot refresh selected product without a datasetName.",
    };
  }

  const result = await apiRequest(`products/${encodeURIComponent(datasetName)}`, {
    method: "GET",
    timeoutMs: SELECTED_PRODUCT_REFRESH_TIMEOUT_MS,
    cache: "no-store",
    headers: {
      "Cache-Control": "no-cache",
      Pragma: "no-cache",
    },
  });
  if (!result.success) {
    return {
      ...result,
      errorMessage: getApiResultErrorMessage(result, "Selected product refresh failed"),
    };
  }
  return {
    ...result,
    data: normalizeElectronicProductResponse(result.data, datasetName),
  };
}
