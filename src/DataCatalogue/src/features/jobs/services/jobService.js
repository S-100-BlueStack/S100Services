import { toApiResult } from "../../../shared/api/apiResult.js";
import { createJobServiceAdapter } from "./jobServiceAdapter.js";

const defaultJobService = createJobService();

export function createJobService({ adapter = createJobServiceAdapter() } = {}) {
  validateJobServiceAdapter(adapter);

  return {
    loadJobs(options) {
      return toApiResult(
        async () => {
          const { jobs, workspaceCatalogue } = await adapter.loadJobs(options);
          return workspaceCatalogue ? { jobs, workspaceCatalogue } : { jobs };
        },
        {
          source: adapter.source,
        }
      );
    },

    updateJobStatus(job, status) {
      return toApiResult(() => adapter.updateJobStatus(job, status), {
        source: adapter.source,
        jobId: job?.id ?? job,
      });
    },

    ...(adapter.updateJobQc && {
      updateJobQc(job, action, reason) {
        return toApiResult(() => adapter.updateJobQc(job, action, reason), {
          source: adapter.source,
          jobId: job.id,
        });
      },
    }),

    ...(adapter.readWorkspaceJobs && {
      readWorkspaceJobs(context, currentJobs, options) {
        return toApiResult(() => adapter.readWorkspaceJobs(context, currentJobs, options));
      },
    }),
  };
}

export async function loadJobs() {
  return defaultJobService.loadJobs();
}

export async function updateJobStatus(jobId, status) {
  return defaultJobService.updateJobStatus(jobId, status);
}

function validateJobServiceAdapter(adapter) {
  if (!adapter || typeof adapter !== "object") {
    throw new Error("Job service adapter must be an object.");
  }

  validateAdapterMethod(adapter, "loadJobs");
  validateAdapterMethod(adapter, "updateJobStatus");
}

function validateAdapterMethod(adapter, methodName) {
  if (typeof adapter[methodName] !== "function") {
    throw new Error(`Job service adapter must implement ${methodName}().`);
  }
}
