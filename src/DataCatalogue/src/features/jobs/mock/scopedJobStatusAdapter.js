import { JOB_STATUS, JOB_STATUS_OPTIONS } from "../domain/jobStatus.js";
import { scopedJobId } from "../domain/scopedJobId.js";

export function createScopedJobStatusAdapter() {
  const values = new Map();
  return {
    get(context) {
      return values.get(scopedJobId(context)) ?? JOB_STATUS.TODO;
    },
    set(context, status) {
      if (
        status !== JOB_STATUS.TODO &&
        !JOB_STATUS_OPTIONS.some((option) => option.value === status)
      )
        throw new Error("Unknown mock Job status.");
      values.set(scopedJobId(context), status);
      return status;
    },
    reset() {
      values.clear();
    },
  };
}
