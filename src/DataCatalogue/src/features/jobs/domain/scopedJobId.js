import { requiredId } from "../../../shared/api/catalogueService.js";

export function scopedJobId({ packageId, pipelineId, workspaceId }) {
  return JSON.stringify([requiredId(packageId), requiredId(pipelineId), requiredId(workspaceId)]);
}
