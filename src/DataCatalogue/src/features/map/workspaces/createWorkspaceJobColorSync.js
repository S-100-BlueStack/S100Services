import { JOB_STORE_CHANGE_TYPE } from "../../jobs/state/jobStore.js";
import { workspaceSelectionKey } from "./pipelineVisibility.js";
import { countOpenJobsByWorkspace } from "./workspaceJobColors.js";

// A pending Jobs read must not erase the last verified colors from existing graphics.
export function createWorkspaceJobColorSync({ publishCounts }) {
  let catalogueKey = null;

  return {
    setCatalogue(workspaces, { hasCurrentJobs = false } = {}) {
      const key = JSON.stringify([...new Set(workspaces.map(workspaceSelectionKey))].sort());
      if (key === catalogueKey) return;
      catalogueKey = key;
      // When the catalogue and Jobs arrive together, publish the new counts
      // directly. A transient unknown count would rewrite healthy popup graphics.
      if (!hasCurrentJobs) publishCounts(null);
    },
    onJobsChanged(snapshot) {
      if (snapshot.isLoading) return;
      if (
        snapshot.lastChange?.type !== JOB_STORE_CHANGE_TYPE.JOBS_LOADED &&
        snapshot.lastChange?.type !== JOB_STORE_CHANGE_TYPE.JOB_STATUS_UPDATED &&
        snapshot.lastChange?.type !== JOB_STORE_CHANGE_TYPE.WORKSPACE_RECONCILED
      )
        return;

      publishCounts(countOpenJobsByWorkspace(snapshot.jobs));
    },
  };
}
