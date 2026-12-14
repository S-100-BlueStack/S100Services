import { schedulerRecord } from "../../products/domain/schedulerJob.js";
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
  if (!result.success) return result;
  const data = normalizeScheduledJob(result.data);
  if (!data || (data.jobType && data.jobId !== jobId)) {
    return { success: false, errorMessage: "Job status unavailable" };
  }
  return { ...result, data };
}

export async function getActiveProductJobs(datasetName) {
  if (!datasetName) {
    return Promise.resolve({
      success: false,
      errorMessage: "Cannot get active product jobs without a datasetName.",
    });
  }

  const result = await apiRequest(buildActiveProductJobsPath(datasetName), {
    timeoutMs: JOB_STATUS_TIMEOUT_MS,
  });
  if (!result.success || !Array.isArray(result.data)) return result;
  const data = result.data.map(normalizeScheduledJob);
  return data.every(Boolean)
    ? { ...result, data }
    : { success: false, errorMessage: "Job status unavailable" };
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
  if (!job || (job.JobType === undefined && job.jobType === undefined)) return job;
  return schedulerRecord(job);
}
