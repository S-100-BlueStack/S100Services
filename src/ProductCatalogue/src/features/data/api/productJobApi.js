import { PRODUCT_JOB_OPERATION } from "../../products/domain/productJob.js";
import { apiRequest } from "../../../shared/api/apiClient.js";

const JOB_REQUEST_TIMEOUT_MS = 0;
const JOB_STATUS_TIMEOUT_MS = 15_000;

export function startProductJob(path) {
  return apiRequest(path, {
    method: "POST",
    timeoutMs: JOB_REQUEST_TIMEOUT_MS,
  });
}

export async function getProductJobStatus(jobId) {
  if (!jobId) {
    return Promise.resolve({
      success: false,
      errorMessage: "Cannot get product job status without a jobId.",
    });
  }

  const result = await apiRequest(buildProductJobStatusPath(jobId), {
    timeoutMs: JOB_STATUS_TIMEOUT_MS,
  });
  return result.success ? { ...result, data: normalizeScheduledJob(result.data) } : result;
}

export async function getActiveProductJobs(datasetName) {
  if (!datasetName) {
    return Promise.resolve({
      success: false,
      errorMessage: "Cannot get active product jobs without a datasetName.",
    });
  }

  const result = await apiRequest(buildActiveProductJobsPath(datasetName), { timeoutMs: JOB_STATUS_TIMEOUT_MS });
  return result.success && Array.isArray(result.data)
    ? {
        ...result,
        data: result.data
          .map(normalizeScheduledJob)
          .filter((job) => !job?.jobType || job.operationType)
          .map((job) => !job?.datasetName && job?.packageName?.toUpperCase() === datasetName.toUpperCase()
            ? { ...job, datasetName: job.packageName }
            : job),
      }
    : result;
}

export function buildProductJobStatusPath(jobId) {
  return `jobs/${encodeURIComponent(jobId)}`;
}

export function buildActiveProductJobsPath(datasetName) {
  const query = new URLSearchParams({ active: "true", datasetName, includePackageJobs: "true" });
  return `jobs?${query.toString()}`;
}

// Normalize the shared queue right at the HTTP boundary so local activity tracking has one model.
export function normalizeScheduledJob(job) {
  if (!job || !(job.JobType ?? job.jobType)) return job;
  const jobType = job.JobType ?? job.jobType;
  const status = job.State ?? job.state;
  const operationType = {
    ExportDataset: PRODUCT_JOB_OPERATION.EXPORT,
    ExportBathymetricSurface: PRODUCT_JOB_OPERATION.EXPORT,
    PublishDataset: PRODUCT_JOB_OPERATION.SEND_TO_ICENC,
    PublishBathymetricSurface: PRODUCT_JOB_OPERATION.SEND_TO_ICENC,
  }[jobType];
  return {
    jobId: job.JobId ?? job.jobId,
    datasetName: job.DatasetName ?? job.datasetName,
    packageName: job.PackageName ?? job.packageName,
    packageId: job.PackageId ?? job.packageId,
    revisionId: job.RevisionId ?? job.revisionId,
    jobType,
    operationType,
    status: status === "Pending" ? "Queued" : status,
    createdAt: job.CreatedAtUtc ?? job.createdAtUtc,
    code: job.LastFailure ?? job.lastFailure,
  };
}
