import * as jobService from "../services/jobService.js";

export const JOB_STORE_CHANGE_TYPE = Object.freeze({
  INITIAL: "initial",
  JOBS_LOADED: "jobsLoaded",
  JOBS_LOAD_FAILED: "jobsLoadFailed",
  JOB_STATUS_UPDATED: "jobStatusUpdated",
  JOB_STATUS_UPDATE_FAILED: "jobStatusUpdateFailed",
});

export function createJobStore({ service = jobService, coordinateLiveRefresh = false } = {}) {
  let changeSequence = 0;
  let loadGeneration = 0;
  let loadAbort = null;
  let cancelOnNavigation = false;
  let errorBeforeLoad = null;
  let alive = true;
  let membershipRevision = 0;
  let loadedMembershipRevision = 0;
  let pendingLoad = null;
  let deferredLoad = null;
  let navigationRevision = 0;
  const pendingStatuses = new Set();
  let state = {
    jobs: [],
    isLoading: false,
    error: null,
    lastSuccessfulLoadAt: null,
    lastChange: createInitialJobStoreChange(),
  };

  const listeners = new Set();

  function subscribe(listener) {
    listeners.add(listener);
    listener(getSnapshot());

    return () => {
      listeners.delete(listener);
    };
  }

  function getSnapshot() {
    return {
      jobs: state.jobs.map(cloneJob),
      isLoading: state.isLoading,
      ...(state.isLoading && state.loadingSource ? { loadingSource: state.loadingSource } : {}),
      error: state.error,
      lastSuccessfulLoadAt: state.lastSuccessfulLoadAt,
      lastChange: {
        ...state.lastChange,
      },
    };
  }

  function hasPendingMembershipRefresh() {
    return loadedMembershipRevision !== membershipRevision;
  }

  function invalidateMembership() {
    if (!alive) return;
    membershipRevision++;
    // The active read may have started before the binding write.
    cancelLoad();
  }

  function loadJobs({ clear = false, cancelOnLeave = false, source = null } = {}) {
    if (!alive) return Promise.resolve({ ok: false, stale: true });
    const freshWorkspaceCatalogue = hasPendingMembershipRefresh();
    if (!clear && pendingLoad && (coordinateLiveRefresh || freshWorkspaceCatalogue)) {
      return pendingLoad;
    }
    if (coordinateLiveRefresh && pendingStatuses.size) {
      if (source === "auto") return Promise.resolve({ ok: false, skipped: true });
      const visit = navigationRevision;
      const revision = membershipRevision;
      if (deferredLoad?.visit === visit && deferredLoad.revision === revision) {
        return deferredLoad.operation;
      }
      const operation = Promise.allSettled([...pendingStatuses]).then(() => {
        if (deferredLoad?.operation === operation) deferredLoad = null;
        return alive && visit === navigationRevision && revision === membershipRevision
          ? loadJobs({ clear, cancelOnLeave, source })
          : { ok: false, stale: true };
      });
      deferredLoad = { visit, revision, operation };
      return operation;
    }

    const revision = membershipRevision;
    const current = ++loadGeneration;
    if (!loadAbort) errorBeforeLoad = state.error;
    loadAbort?.abort();
    const request = new AbortController();
    loadAbort = request;
    cancelOnNavigation =
      freshWorkspaceCatalogue || cancelOnLeave || state.lastSuccessfulLoadAt !== null;
    const complete = () =>
      completeLoad(request, current, revision, freshWorkspaceCatalogue, source);
    // Reserve the shared operation before notifying synchronous subscribers.
    const sharedLoad = coordinateLiveRefresh ? Promise.resolve().then(complete) : null;
    if (sharedLoad) pendingLoad = sharedLoad;
    setState({
      ...(clear ? { jobs: [], lastSuccessfulLoadAt: null } : {}),
      isLoading: true,
      loadingSource: source,
      error: null,
    });

    if (sharedLoad) return sharedLoad;
    pendingLoad = complete();
    return pendingLoad;
  }

  async function completeLoad(request, current, revision, freshWorkspaceCatalogue, source) {
    if (!alive || request.signal.aborted) return { ok: false, stale: true };
    const result = await service.loadJobs({
      signal: request.signal,
      ...(freshWorkspaceCatalogue ? { freshWorkspaceCatalogue } : {}),
    });
    if (!alive || current !== loadGeneration || request.signal.aborted)
      return { ...result, stale: true };

    loadAbort = null;
    pendingLoad = null;
    if (result.ok) {
      loadedMembershipRevision = revision;
      setState(
        {
          jobs: result.data.jobs,
          lastSuccessfulLoadAt: Date.now(),
          isLoading: false,
          error: null,
          lastChange: createJobStoreChange(JOB_STORE_CHANGE_TYPE.JOBS_LOADED, {
            jobCount: result.data.jobs.length,
            ...(source ? { source } : {}),
            ...(freshWorkspaceCatalogue && coordinateLiveRefresh
              ? { membershipChanged: true }
              : {}),
          }),
        },
        result.data.workspaceCatalogue
      );

      return result;
    }

    request.abort();
    setState({
      isLoading: false,
      error: result.error,
      lastChange: createJobStoreChange(JOB_STORE_CHANGE_TYPE.JOBS_LOAD_FAILED),
    });

    return result;
  }

  function updateJobStatus(jobId, status) {
    if (!coordinateLiveRefresh) return completeStatusUpdate(jobId, status);
    const operation = Promise.resolve().then(() => completeStatusUpdate(jobId, status));
    pendingStatuses.add(operation);
    // Retire any pre-mutation catalogue result while the simulated status is written.
    cancelLoad();
    return operation.finally(() => pendingStatuses.delete(operation));
  }

  async function completeStatusUpdate(jobId, status) {
    if (!alive) return { ok: false, stale: true };
    const current = loadGeneration;
    const result = await service.updateJobStatus(jobId, status);
    if (!alive || current !== loadGeneration) return { ...result, stale: true };

    if (result.ok) {
      // A read started before this mutation must not restore the previous status.
      loadAbort?.abort();
      loadAbort = null;
      pendingLoad = null;
      setState({
        isLoading: false,
        jobs: applyJobMutationResult(state.jobs, result.data),
        error: null,
        lastChange: createJobStoreChange(JOB_STORE_CHANGE_TYPE.JOB_STATUS_UPDATED, {
          jobId: result.data.job.id,
          status: result.data.job.status,
          createdJobCount: Array.isArray(result.data.createdJobs)
            ? result.data.createdJobs.length
            : 0,
        }),
      });
    } else {
      setState({
        error: result.error,
        lastChange: createJobStoreChange(JOB_STORE_CHANGE_TYPE.JOB_STATUS_UPDATE_FAILED, {
          jobId,
          status,
        }),
      });
    }

    return result;
  }

  function createJobStoreChange(type, data = {}) {
    changeSequence += 1;

    return {
      type,
      sequence: changeSequence,
      ...data,
    };
  }

  function cancelNavigationLoad() {
    navigationRevision++;
    // The initial catalogue/list may finish in the background, as on a direct
    // Assignment URL. A refresh started in Main Map belongs to that visit.
    if (cancelOnNavigation) cancelLoad();
  }

  function cancelLoad() {
    if (!loadAbort) return;
    loadGeneration++;
    loadAbort.abort();
    loadAbort = null;
    pendingLoad = null;
    setState({ isLoading: false, error: errorBeforeLoad });
  }

  function setState(partialState, workspaceCatalogue) {
    state = {
      ...state,
      ...partialState,
    };

    emit(workspaceCatalogue);
  }

  function emit(workspaceCatalogue) {
    const snapshot = getSnapshot();

    for (const listener of listeners) {
      listener(snapshot, workspaceCatalogue);
    }
  }

  return {
    destroy() {
      alive = false;
      loadGeneration++;
      loadAbort?.abort();
      pendingLoad = null;
      listeners.clear();
    },
    subscribe,
    loadJobs,
    invalidateMembership,
    hasPendingMembershipRefresh,
    hasPendingStatusUpdate: () => pendingStatuses.size > 0,
    cancelNavigationLoad,
    updateJobStatus,
    getSnapshot,
  };
}

function createInitialJobStoreChange() {
  return {
    type: JOB_STORE_CHANGE_TYPE.INITIAL,
    sequence: 0,
  };
}

function cloneJob(job) {
  return {
    ...job,
    relatedAoiIds: Array.isArray(job.relatedAoiIds) ? [...job.relatedAoiIds] : [],
  };
}

function applyJobMutationResult(currentJobs, mutationResult) {
  return currentJobs.map((job) => (job.id === mutationResult.job.id ? mutationResult.job : job));
}
