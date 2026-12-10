import { compareLiveJobs } from "../domain/compareLiveJobs.js";
import { packageWorkspaceKey } from "../domain/packageScopeFilter.js";
import { mergeJobPackageMetadata } from "../../../shared/domain/packageMetadataProjection.js";
import * as jobService from "../services/jobService.js";

export const JOB_STORE_CHANGE_TYPE = Object.freeze({
  INITIAL: "initial",
  JOBS_LOADED: "jobsLoaded",
  JOBS_LOAD_FAILED: "jobsLoadFailed",
  WORKSPACE_RECONCILED: "workspaceReconciled",
  JOB_STATUS_UPDATED: "jobStatusUpdated",
  JOB_STATUS_UPDATE_FAILED: "jobStatusUpdateFailed",
});

export function createJobStore({
  service = jobService,
  coordinateLiveRefresh = false,
  onPackageHistoryInvalidated = () => {},
} = {}) {
  let changeSequence = 0;
  let loadGeneration = 0;
  let loadAbort = null;
  let cancelOnNavigation = false;
  let errorBeforeLoad = null;
  let alive = true;
  let membershipRevision = 0;
  let loadedMembershipRevision = 0;
  let metadataRevision = 0;
  let loadedMetadataRevision = 0;
  const pendingMetadata = new Map();
  let pendingLoad = null;
  let deferredLoad = null;
  let navigationRevision = 0;
  const pendingStatuses = new Map();
  const unverifiedStatuses = new Map();
  const reconciliations = new Map();
  let active = true;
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
    for (const { controller } of reconciliations.values()) controller.abort();
    // The active read may have started before the binding write.
    cancelLoad();
  }

  function invalidateMetadata(item) {
    if (!alive) return;
    metadataRevision++;
    pendingMetadata.set(item.id, item);
    cancelLoad();
    setState({
      jobs: state.jobs.map((job) =>
        job.packageId === item.id ? mergeJobPackageMetadata(job, item) : job
      ),
    });
  }

  function loadJobs({ clear = false, cancelOnLeave = false, source = null } = {}) {
    if (!alive) return Promise.resolve({ ok: false, stale: true });
    const freshWorkspaceCatalogue = hasPendingMembershipRefresh();
    const metadata = metadataRevision;
    if (!clear && pendingLoad && (coordinateLiveRefresh || freshWorkspaceCatalogue)) {
      return pendingLoad;
    }
    if (coordinateLiveRefresh && pendingStatuses.size) {
      if (source === "auto") return Promise.resolve({ ok: false, skipped: true });
      const visit = navigationRevision;
      const revision = membershipRevision;
      if (
        deferredLoad?.visit === visit &&
        deferredLoad.revision === revision &&
        deferredLoad.metadata === metadata
      ) {
        return deferredLoad.operation;
      }
      const settling = [...pendingStatuses.values()].map(({ operation }) => operation);
      const operation = Promise.allSettled(settling).then(() => {
        if (deferredLoad?.operation === operation) deferredLoad = null;
        return alive &&
          visit === navigationRevision &&
          revision === membershipRevision &&
          metadata === metadataRevision
          ? loadJobs({ clear, cancelOnLeave, source })
          : { ok: false, stale: true };
      });
      deferredLoad = { visit, revision, metadata, operation };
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
      completeLoad(request, current, revision, freshWorkspaceCatalogue, source, metadata);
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

  async function completeLoad(
    request,
    current,
    revision,
    freshWorkspaceCatalogue,
    source,
    metadata
  ) {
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
      loadedMetadataRevision = metadata;
      pendingMetadata.clear();
      const membershipChanged =
        freshWorkspaceCatalogue ||
        (source === "metadata-return" && membershipDiffers(state.jobs, result.data.jobs));
      const historyIds = changedHistoryPackages(state.jobs, result.data.jobs);
      for (const job of unverifiedStatuses.values()) historyIds.add(job.packageId);
      unverifiedStatuses.clear();
      setState(
        {
          jobs: result.data.jobs,
          lastSuccessfulLoadAt: Date.now(),
          isLoading: false,
          error: null,
          lastChange: createJobStoreChange(JOB_STORE_CHANGE_TYPE.JOBS_LOADED, {
            jobCount: result.data.jobs.length,
            ...(source ? { source } : {}),
            ...(membershipChanged && coordinateLiveRefresh ? { membershipChanged: true } : {}),
          }),
        },
        result.data.workspaceCatalogue
      );
      invalidateHistory(historyIds);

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

  function statusBlocked(job) {
    if (!coordinateLiveRefresh) return false;
    return (
      !active ||
      hasPendingMembershipRefresh() ||
      pendingStatuses.has(job.id) ||
      unverifiedStatuses.has(job.id) ||
      reconciliations.has(packageWorkspaceKey(job))
    );
  }

  function updateJobStatus(jobId, status, observedRevision) {
    if (!coordinateLiveRefresh) return completeStatusUpdate(jobId, status);
    return updateLiveWorkflow(jobId, observedRevision, (job) =>
      service.updateJobStatus(job, status)
    );
  }

  function updateJobQc(jobId, action, observedRevision, reason) {
    if (!coordinateLiveRefresh || !service.updateJobQc) {
      return Promise.resolve({ ok: false, stale: true });
    }
    return updateLiveWorkflow(jobId, observedRevision, (job) =>
      service.updateJobQc(job, action, reason)
    );
  }

  function updateLiveWorkflow(jobId, observedRevision, write) {
    const job = state.jobs.find(({ id }) => id === jobId);
    if (
      !alive ||
      !job?.jobStatus ||
      statusBlocked(job) ||
      job.jobStatus.revision !== observedRevision
    ) {
      return Promise.resolve({ ok: false, stale: true });
    }

    const record = {
      job,
      key: packageWorkspaceKey(job),
      visit: navigationRevision,
      membership: membershipRevision,
    };
    // Reserve the guard before notifying subscribers, and retain the revision
    // from the clicked row even if metadata changes before dispatch.
    record.write = Promise.resolve().then(() => {
      if (!isCurrentStatusContext(record)) return null;
      record.dispatched = true;
      return write(job);
    });
    record.operation = completeLiveStatus(record).finally(() => {
      pendingStatuses.delete(jobId);
      if (alive && active) emit();
    });
    pendingStatuses.set(jobId, record);
    if (loadAbort) cancelLoad();
    else emit();
    return record.operation;
  }

  function isCurrentStatusContext({ job, visit, membership }) {
    return (
      alive &&
      active &&
      visit === navigationRevision &&
      membership === membershipRevision &&
      state.jobs.some(
        (row) => row.id === job.id && row.jobStatus?.revision === job.jobStatus?.revision
      )
    );
  }

  async function completeLiveStatus(record) {
    const { job } = record;
    let result;
    try {
      result = await record.write;
    } catch {
      result = { ok: false, error: {} };
    }
    if (!alive || !result) return { ok: false, stale: true };
    const outcome = result.ok ? null : classifyStatusFailure(result.error);
    if (!isCurrentStatusContext(record)) {
      if (result.data?.changed || outcome === "uncertain" || outcome === "conflict") {
        unverifiedStatuses.set(job.id, job);
        invalidateHistory([job.packageId]);
      } else {
        unverifiedStatuses.delete(job.id);
      }
      return { ok: false, stale: true };
    }

    if (result.ok) {
      const current = state.jobs.find(({ id }) => id === job.id);
      const { jobStatus, changed } = result.data;
      const next = { ...current, jobStatus, status: jobStatus.status };
      if (changed) {
        setState({
          jobs: state.jobs.map((row) => (row === current ? next : row)),
          lastChange: createJobStoreChange(JOB_STORE_CHANGE_TYPE.JOB_STATUS_UPDATED, {
            jobId: job.id,
            status: next.status,
          }),
        });
        invalidateHistory([job.packageId]);
      } else if (jobStatus.compilationEventId && !current.jobStatus.compilationEventId) {
        // The existing write-completion emission carries newly available optional evidence.
        state = { ...state, jobs: state.jobs.map((row) => (row === current ? next : row)) };
      }
      return {
        ...result,
        data: { ...result.data, job: cloneJob(next), jobStatus: structuredClone(jobStatus) },
      };
    }

    if (outcome === "rejected") {
      return statusFailure(result, "The status could not be saved.");
    }

    unverifiedStatuses.set(job.id, job);
    const checked = await reconcileWorkspace(record);
    if (!alive || !active || record.visit !== navigationRevision) return { ok: false, stale: true };
    if (!checked) {
      invalidateHistory([job.packageId]);
      const message =
        outcome === "uncertain"
          ? "The status change could not be confirmed. Refresh Packages before trying again."
          : "The status could not be saved or verified. Refresh Packages before trying again.";
      return statusFailure(result, message);
    }
    if (!state.jobs.some(({ id }) => id === job.id)) {
      return statusFailure(
        result,
        outcome === "conflict"
          ? "The status could not be saved. This Package is no longer assigned in this Workspace."
          : "The write result is unknown. This Package is no longer assigned in this Workspace."
      );
    }
    return statusFailure(
      result,
      outcome === "conflict"
        ? "The work item changed. The write was rejected and the latest status has been loaded."
        : "The write result could not be confirmed. The current Workspace status has been loaded."
    );
  }

  function reconcileWorkspace(record) {
    const { job, key, visit, membership } = record;
    const pending = reconciliations.get(key);
    if (pending) return pending.operation;
    const controller = new AbortController();
    const isCurrent = () =>
      alive &&
      active &&
      !controller.signal.aborted &&
      visit === navigationRevision &&
      membership === membershipRevision;
    const operation = verify().finally(() => {
      if (reconciliations.get(key)?.operation === operation) reconciliations.delete(key);
    });
    reconciliations.set(key, { operation, controller });
    emit();
    return operation;

    async function verify() {
      // Wait for wire results only. Other writes in this scope may themselves
      // need this same reconciliation before their user actions can finish.
      await Promise.allSettled(
        [...pendingStatuses.values()].filter((item) => item.key === key).map(({ write }) => write)
      );
      if (!isCurrent()) return false;
      const current = state.jobs.filter((row) => packageWorkspaceKey(row) === key);
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(30_000)]);
      let stopWaiting;
      const canceled = new Promise((resolve) => {
        stopWaiting = () => resolve(null);
        signal.addEventListener("abort", stopWaiting, { once: true });
      });
      // Return navigation promptly even if a retired transport ignores its signal.
      const result = await Promise.race([
        canceled,
        service.readWorkspaceJobs(job, current, { signal }),
      ]).finally(() => signal.removeEventListener("abort", stopWaiting));
      if (!isCurrent() || !result?.ok || signal.aborted) return false;
      const updated = result.data.map((row) => {
        const metadata = pendingMetadata.get(row.packageId);
        return metadata ? mergeJobPackageMetadata(row, metadata) : row;
      });
      const historyIds = changedHistoryPackages(current, updated);
      for (const [id, row] of unverifiedStatuses) {
        if (packageWorkspaceKey(row) !== key) continue;
        unverifiedStatuses.delete(id);
        historyIds.add(row.packageId);
      }
      const jobs = [...state.jobs.filter((row) => packageWorkspaceKey(row) !== key), ...updated];
      jobs.sort(compareLiveJobs);
      setState({
        jobs,
        lastChange: createJobStoreChange(JOB_STORE_CHANGE_TYPE.WORKSPACE_RECONCILED, {
          membershipChanged: membershipDiffers(current, updated),
        }),
      });
      invalidateHistory(historyIds);
      return true;
    }
  }

  function invalidateHistory(packageIds) {
    for (const id of packageIds) onPackageHistoryInvalidated(id);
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
        jobs: applyJobMutationResult(state.jobs, result.data).map((job) => {
          const metadata = pendingMetadata.get(job.packageId);
          return metadata ? mergeJobPackageMetadata(job, metadata) : job;
        }),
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
    active = false;
    for (const { controller } of reconciliations.values()) controller.abort();
    for (const { job, dispatched } of pendingStatuses.values()) {
      if (dispatched) unverifiedStatuses.set(job.id, job);
    }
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
      for (const { controller } of reconciliations.values()) controller.abort();
      pendingLoad = null;
      listeners.clear();
    },
    subscribe,
    loadJobs,
    invalidateMembership,
    invalidateMetadata,
    hasPendingMetadataRefresh: () => metadataRevision !== loadedMetadataRevision,
    hasPendingMembershipRefresh,
    hasPendingStatusUpdate: () => pendingStatuses.size > 0,
    hasUnverifiedStatus: () => unverifiedStatuses.size > 0,
    statusBlocked,
    resumeNavigation: () => {
      active = true;
    },
    cancelNavigationLoad,
    updateJobStatus,
    updateJobQc,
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
    ...(job.jobStatus && { jobStatus: structuredClone(job.jobStatus) }),
    relatedAoiIds: Array.isArray(job.relatedAoiIds) ? [...job.relatedAoiIds] : [],
  };
}

function applyJobMutationResult(currentJobs, mutationResult) {
  return currentJobs.map((job) => (job.id === mutationResult.job.id ? mutationResult.job : job));
}

function membershipDiffers(current, next) {
  if (current.length !== next.length) return true;
  const ids = new Set(current.map(({ id }) => id));
  return next.some(({ id }) => !ids.has(id));
}

function classifyStatusFailure({ status, kind, reason } = {}) {
  if (
    status === 409 &&
    ["jobStatusRevisionConflict", "jobMembershipChanged", "jobQcTransitionConflict"].includes(
      reason
    )
  ) {
    return "conflict";
  }
  return kind === "http" && [400, 401, 403, 404, 413].includes(status) ? "rejected" : "uncertain";
}

function statusFailure(result, message) {
  return { ...result, error: { ...result.error, message } };
}

function changedHistoryPackages(current, next) {
  const prior = new Map(current.map((job) => [job.id, job]));
  const ids = new Set();
  for (const job of next) {
    const previous = prior.get(job.id);
    if (previous?.jobStatus && job.jobStatus?.revision !== previous.jobStatus.revision) {
      ids.add(job.packageId);
    }
  }
  return ids;
}
