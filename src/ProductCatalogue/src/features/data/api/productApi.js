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
      const target = await readProductWorkflowTarget(datasetName);
      if (!target.success) return target;
      const { packageName, packageId } = target.data;
      if (!packageName || !packageId) {
        return { success: false, errorMessage: "No active ENC package is available to send." };
      }
      const result = await apiRequest(`datasets/${encodeURIComponent(packageName)}/publications?productSpecification=S-101`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ packageId }),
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

// Use the authoritative detail projection to distinguish a package member from a standalone dataset.
export async function readProductWorkflowTarget(datasetName) {
  const result = await apiRequest(`products/${encodeURIComponent(datasetName)}`, {
    cache: "no-store",
    timeoutMs: SELECTED_PRODUCT_REFRESH_TIMEOUT_MS,
  });
  if (!result.success) return result;
  const detail = result.data?.Data ?? result.data?.data ?? result.data;
  const members = detail?.Members ?? detail?.members;
  const member = Array.isArray(members)
    ? members.find((item) => (item.DatasetName ?? item.datasetName)?.toUpperCase() === datasetName.toUpperCase())
    : null;
  const specification = member?.ProductSpecification ?? member?.productSpecification;
  const enc = specification === "S-101" || specification === "S-57";
  const source = enc && members.find((item) => (item.ProductSpecification ?? item.productSpecification) === "S-101");
  const sourceName = source ? (source.DatasetName ?? source.datasetName) : null;
  const packageName = sourceName === (detail?.Name ?? detail?.name) ? sourceName : null;
  if (!enc && specification !== "S-102") {
    return { success: false, errorMessage: "The dataset has no verified export workflow." };
  }
  return {
    ...result,
    data: {
      datasetName: member.DatasetName ?? member.datasetName,
      specification,
      packageName,
      packageId: packageName ? (detail.PackageId ?? detail.packageId) : null,
    },
  };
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
