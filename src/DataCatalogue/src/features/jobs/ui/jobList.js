import {
  assignmentPath,
  getApplicationBasePath,
} from "../../../shared/navigation/workflowRoutes.js";
import { historyActorLabel, historyTimeLabel } from "../../../shared/domain/historyPresentation.js";
import { severityChipPresentation } from "../../../shared/domain/severity.js";
import {
  filterJobs,
  getActiveJobFilterSummary,
  hasActiveJobFilters,
  shouldRevealCompletedJobsForFilters,
} from "../domain/jobFilters.js";
import { getJobGeometryTypeLabel } from "../domain/jobModel.js";
import { getJobPriorityLabel } from "../domain/jobPriority.js";
import {
  JOB_STATUS,
  JOB_STATUS_OPTIONS,
  getJobStatusLabel,
  isCompletedJobStatus,
  isActiveJobStatus,
} from "../domain/jobStatus.js";
import {
  showErrorNotice,
  showInfoNotice,
  showSuccessNotice,
} from "../../notices/services/noticeService.js";
import { getJobsForAoiFromJobs } from "../../relations/services/relationService.js";
import { createJobStore } from "../state/jobStore.js";
import { getLiveJobPresentation } from "./liveJobPresentation.js";
import { createPackageHistory } from "./createPackageHistory.js";
import { createMainMapActorProfiles } from "../services/createMainMapActorProfiles.js";
import { createPackageHistoryLoader } from "../services/createPackageHistoryLoader.js";
import { createJobsFocusRecovery } from "./createJobsFocusRecovery.js";
import { createJobActorAvatar } from "./createJobActorAvatar.js";
import { createQcFeedbackViewer } from "./createQcFeedbackViewer.js";
import { createQcRejectionDialog } from "./createQcRejectionDialog.js";
import {
  filterJobsByPackageScope,
  groupJobsByPackage,
  isQcMode,
  matchesPackageStatus,
} from "../domain/packageScopeFilter.js";

const DATE_FORMATTER = new Intl.DateTimeFormat("en-GB", {
  dateStyle: "medium",
});

const JOB_LIST_VIEW_MODE = Object.freeze({
  LIST: "list",
  DETAILS: "details",
});

const LIVE_PAGE_SIZE = 25;

const LIVE_STATUS_OPTIONS = {
  compilation: [
    ["open", "Open"],
    ["completed", "Completed"],
    ["all", "All"],
  ],
  qc: [
    ["pending", "Pending QC"],
    ["approved", "Approved"],
    ["all", "All"],
  ],
};

export function createJobList({
  jobFilterStore,
  store = createJobStore(),
  sourceMode = "mock",
  scrollContainer,
  readPackageHistory,
  readPackageHistoryProfile,
  actorProfiles,
  onStatusChange = () => {},
} = {}) {
  const rootElement = document.createElement("div");
  rootElement.className = "job-list";
  rootElement.tabIndex = -1;
  const focusRecovery = createJobsFocusRecovery(rootElement);
  const live = sourceMode === "live";
  const content = live ? document.createElement("div") : rootElement;
  const listStatuses = { compilation: "open", qc: "pending" };
  const workMode = () => (isQcMode(packageScope) ? "qc" : "compilation");
  let page = 1;
  const liveStatusToolbar = live
    ? createLiveStatusToolbar({
        onStatus(value) {
          const mode = workMode();
          if (
            !LIVE_STATUS_OPTIONS[mode].some(([key]) => key === value) ||
            listStatuses[mode] === value
          )
            return;
          listStatuses[mode] = value;
          page = 1;
          onStatusChange(value);
          render();
        },
        onPage(direction) {
          page += direction;
          if (scrollContainer) scrollContainer.scrollTop = 0;
          render();
        },
      })
    : null;
  if (liveStatusToolbar) rootElement.append(liveStatusToolbar.element, content);

  let alive = true;
  let mainMapVisit = 0;
  let currentState = store.getSnapshot();
  let jobFilters = jobFilterStore?.getSnapshot?.().filters ?? null;
  let packageScope = null;
  let aoiFilter = null;
  let selectedJobId = "";
  let viewMode = JOB_LIST_VIEW_MODE.LIST;
  let shouldNotifySelectionClearedOnBack = false;
  let openInformationOnRender = false;
  const expandedJobIds = new Set();
  const mockVisibleCompletedJobIds = new Set();
  const pendingMutationJobIds = new Set();
  const collapsedPackageIds = new Set();
  let historyView = null;
  let mainMapActive = true;
  let panelOpen = false;
  let compilerRows = [];
  const ownActorProfiles =
    live && !actorProfiles && readPackageHistoryProfile
      ? createMainMapActorProfiles(readPackageHistoryProfile)
      : null;
  const profiles = actorProfiles ?? ownActorProfiles;

  function syncCompilerVisibility() {
    profiles?.setVisibleCompilers(panelOpen && mainMapActive ? compilerRows : []);
  }

  function registerCompiler({ packageId, jobStatus }, { element, showProfile }) {
    compilerRows.push({
      packageId,
      eventId: jobStatus.compilationEventId,
      actor: jobStatus.updatedBy,
      showProfile,
      isVisible: () => content.contains(element) && !element.closest("details:not([open])"),
    });
  }
  let commentViewer = null;
  let currentRefresh = null;
  const history = createPackageHistoryLoader({
    read: readPackageHistory,
    readProfile:
      profiles &&
      ((id, eventId, options) => profiles.read(id, eventId, { ...options, retry: true })),
    onChange(snapshot) {
      if (!historyView || historyView.packageId !== snapshot.packageId) return;
      const scrollTop = scrollContainer?.scrollTop;
      historyView.update(snapshot);
      if (Number.isFinite(scrollTop)) scrollContainer.scrollTop = scrollTop;
    },
  });

  function getKnownProfile(packageId, actor, snapshot = history.getSnapshot()) {
    return (
      profiles?.getProfile(actor) ??
      (snapshot.packageId === packageId
        ? snapshot.entries.find((entry) => entry.actorIdentity === actor && entry.profile)?.profile
        : undefined)
    );
  }

  const feedbackViewer = live
    ? createQcFeedbackViewer({
        list: rootElement,
        host: scrollContainer ?? rootElement,
        getJob: (id) => !isQcMode(packageScope) && getJobById(currentState.jobs, id),
        readProfile: profiles?.read,
        getKnownProfile,
        onOpen: () => commentViewer?.close(),
        restoreFocus(id) {
          if (id) focusRecovery.restore({ jobId: id, action: "qc:feedback" });
          else if (viewMode === JOB_LIST_VIEW_MODE.LIST) liveStatusToolbar.focus();
          else rootElement.focus({ preventScroll: true });
        },
      })
    : null;
  let rejectionDialog = null;
  let qcViewGeneration = 0;

  function getPendingQcJob(id) {
    if (!mainMapActive || !isQcMode(packageScope)) return null;
    return (
      getFilteredScopedJobs(currentState.jobs, aoiFilter, jobFilters, packageScope).find(
        (job) => job.id === id && job.jobStatus.qc.status === "pending"
      ) ?? null
    );
  }

  async function updateQc(jobId, action, revision, reason) {
    if (
      !alive ||
      !mainMapActive ||
      !isQcMode(packageScope) ||
      !filterJobsByPackageScope(currentState.jobs, packageScope).some((job) => job.id === jobId)
    ) {
      return { ok: false, stale: true };
    }
    const generation = qcViewGeneration;
    const result = await store.updateJobQc(jobId, action, revision, reason);
    if (!alive || generation !== qcViewGeneration || result.stale) return result;
    if (!result.ok) {
      showErrorNotice({ title: "QC update failed", message: result.error.message });
    } else if (result.data.changed) {
      const message = {
        approve: "The Package was approved in this Workspace.",
        undoApproval: "The Package is pending QC again.",
        reject: "The Package is open again in this Workspace.",
      };
      showSuccessNotice({ title: "QC updated", message: message[action] });
    }
    return result;
  }

  function retireQcView() {
    qcViewGeneration++;
    rejectionDialog?.close({ focus: false });
    feedbackViewer?.close();
  }

  function openQcRejection(job) {
    rejectionDialog ??= createQcRejectionDialog({
      host: scrollContainer ?? document.body,
      getPendingJob: getPendingQcJob,
      isBlocked: (item) => store.statusBlocked?.(item),
      reject: (id, revision, reason) => updateQc(id, "reject", revision, reason),
      onRetired() {
        showInfoNotice({
          title: "QC rejection closed",
          message: "The Package is no longer pending QC in this Work Scope.",
        });
      },
      restoreFocus(id) {
        queueMicrotask(() => {
          if (alive && mainMapActive) focusRecovery.restore({ jobId: id, action: "qc:reject" });
        });
      },
    });
    rejectionDialog.open(job);
  }

  function runJobsRefresh({ source = "manual", showSuccessNoticeOnSuccess = false } = {}) {
    const cancelOnLeave = sourceMode === "live" && source !== "panel-open";
    if (sourceMode !== "live") {
      return completeJobsRefresh(
        loadJobs(store, mockVisibleCompletedJobIds, { showErrorNoticeOnFailure: false }),
        { source, showSuccessNoticeOnSuccess }
      );
    }

    const load = store.loadJobs({ cancelOnLeave, source });
    if (currentRefresh?.load === load) {
      // Preserve explicit feedback when a user joins a silent or startup read.
      if (source === "manual" || (source === "retry" && currentRefresh.source !== "manual")) {
        currentRefresh.source = source;
        currentRefresh.showSuccessNoticeOnSuccess = showSuccessNoticeOnSuccess;
      }
      return currentRefresh.completion;
    }

    const refresh = { load, source, showSuccessNoticeOnSuccess, visit: mainMapVisit };
    refresh.completion = completeJobsRefresh(load, refresh).finally(() => {
      if (currentRefresh === refresh) currentRefresh = null;
    });
    currentRefresh = refresh;
    return refresh.completion;
  }

  async function completeJobsRefresh(load, refresh) {
    const result = await load;
    const { source, showSuccessNoticeOnSuccess } = refresh;
    if (!alive || (sourceMode === "live" && refresh.visit !== mainMapVisit)) {
      return { ...result, stale: true };
    }
    if (result.stale || result.skipped) return result;
    if (!result.ok && source === "auto") return result;
    if (!result.ok) {
      showErrorNotice({
        title: source === "manual" ? "Refresh failed" : "Packages could not be loaded",
        message: result.error.message,
      });

      return result;
    }

    if (showSuccessNoticeOnSuccess) {
      showSuccessNotice({
        title: "Packages refreshed",
        message: "The current Packages list has been refreshed.",
      });
    }

    rootElement.dispatchEvent(
      createJobsRefreshedEvent({
        source,
        jobs: result.data.jobs,
      })
    );

    return result;
  }

  const clearAoiFilter = () => {
    retireQcView();
    const hadAoiFilter = Boolean(aoiFilter);
    if (hadAoiFilter) page = 1;

    aoiFilter = null;
    selectedJobId = "";
    viewMode = JOB_LIST_VIEW_MODE.LIST;
    shouldNotifySelectionClearedOnBack = false;
    expandedJobIds.clear();
    render();

    if (hadAoiFilter) {
      rootElement.dispatchEvent(createAoiFilterClearedEvent());
    }
  };

  const clearSelectedJob = () => {
    retireQcView();
    if (!selectedJobId && viewMode === JOB_LIST_VIEW_MODE.LIST) {
      return;
    }

    selectedJobId = "";
    viewMode = JOB_LIST_VIEW_MODE.LIST;
    shouldNotifySelectionClearedOnBack = false;
    render();
  };

  const clearJobFilters = () => {
    jobFilterStore?.clearFilters?.();
  };

  const requestJobMapFocus = (job) => {
    shouldNotifySelectionClearedOnBack = true;
    rootElement.dispatchEvent(createJobMapFocusRequestedEvent(job));
  };

  const clearJobMapFocus = () => {
    shouldNotifySelectionClearedOnBack = false;
    rootElement.dispatchEvent(createJobMapFocusClearedEvent());
  };

  const showJobListFromDetails = () => {
    retireQcView();
    const shouldDispatchSelectionCleared = shouldNotifySelectionClearedOnBack;

    selectedJobId = "";
    viewMode = JOB_LIST_VIEW_MODE.LIST;
    shouldNotifySelectionClearedOnBack = false;
    render();

    if (shouldDispatchSelectionCleared) {
      rootElement.dispatchEvent(createJobSelectionClearedEvent());
    }
  };

  const openJobDetailsFromList = (jobId) => {
    const normalizedJobId = normalizeOptionalString(jobId);

    if (!normalizedJobId) {
      return;
    }

    retireQcView();
    selectedJobId = normalizedJobId;
    viewMode = JOB_LIST_VIEW_MODE.DETAILS;
    openInformationOnRender = true;
    shouldNotifySelectionClearedOnBack = false;
    revealSelectedMockJob();
    render();
    focusJobDetails(rootElement, selectedJobId);
  };

  function selectVisiblePage(groups, hasData) {
    const total = hasData ? groups.length : null;
    const pages = Math.ceil((total ?? 0) / LIVE_PAGE_SIZE);
    if (total !== null) page = Math.min(page, Math.max(1, pages));
    const offset = (page - 1) * LIVE_PAGE_SIZE;
    liveStatusToolbar.update(workMode(), listStatuses[workMode()], { total, page, pages, offset });
    return groups.slice(offset, offset + LIVE_PAGE_SIZE);
  }

  const render = () => {
    if (!alive) return false;
    const retiredQcDetails =
      isQcMode(packageScope) &&
      selectedJobId &&
      currentState.lastSuccessfulLoadAt != null &&
      !filterJobsByPackageScope(currentState.jobs, packageScope).some(
        (job) => job.id === selectedJobId
      );
    const focusedRetiredDetails = retiredQcDetails && rootElement.contains(document.activeElement);
    if (retiredQcDetails) {
      viewMode = JOB_LIST_VIEW_MODE.LIST;
      selectedJobId = "";
      shouldNotifySelectionClearedOnBack = false;
    }
    rootElement.classList.toggle("job-list--details", viewMode === JOB_LIST_VIEW_MODE.DETAILS);

    const focusTarget = focusRecovery.capture();
    if (liveStatusToolbar) {
      liveStatusToolbar.element.hidden = viewMode === JOB_LIST_VIEW_MODE.DETAILS;
    }
    const scrollTop = scrollContainer?.scrollTop;
    const selectedJob =
      viewMode === JOB_LIST_VIEW_MODE.DETAILS ? getJobById(currentState.jobs, selectedJobId) : null;
    const packageId =
      mainMapActive && selectedJob?.source === "live" ? selectedJob.packageId : null;
    const historyPosition =
      historyView && historyView.jobId === selectedJob?.id && historyView.packageId === packageId
        ? historyView.captureReadingPosition()
        : undefined;
    historyView = null;
    history.select(packageId || null);
    compilerRows = [];
    historyView = renderJobList({
      rootElement: content,
      liveStatusToolbar,
      listStatus: listStatuses[workMode()],
      selectVisiblePage,
      feedbackViewer: isQcMode(packageScope) ? null : feedbackViewer,
      history,
      historyPosition,
      commentViewer,
      state: currentState,
      store,
      sourceMode,
      jobFilters,
      aoiFilter,
      packageScope,
      qcActions: isQcMode(packageScope)
        ? {
            updateQc,
            openQcRejection,
            getKnownProfile,
            ...(profiles &&
              viewMode === JOB_LIST_VIEW_MODE.LIST && { registerCompiler, syncCompilerVisibility }),
          }
        : null,
      selectedJobId,
      viewMode,
      expandedJobIds,
      mockVisibleCompletedJobIds,
      pendingMutationJobIds,
      collapsedPackageIds,
      clearAoiFilter,
      clearJobFilters,
      runJobsRefresh,
      render,
      openJobDetailsFromList,
      showJobListFromDetails,
      requestJobMapFocus,
      clearJobMapFocus,
    });

    syncCompilerVisibility();
    historyView?.restoreScroll(historyPosition);
    if (sourceMode === "live" && Number.isFinite(scrollTop)) {
      scrollContainer.scrollTop = scrollTop;
    }
    focusRecovery.restore(focusTarget);
    if (focusedRetiredDetails && !content.contains(document.activeElement)) {
      liveStatusToolbar?.focus();
    }
    rejectionDialog?.sync();
    feedbackViewer?.sync();
    commentViewer?.syncList();
    const openInformation = openInformationOnRender;
    openInformationOnRender = false;
    rootElement.dispatchEvent(
      createJobDetailsModeChangedEvent({
        isDetailsMode: viewMode === JOB_LIST_VIEW_MODE.DETAILS,
        selectedJobId,
        openInformation,
      })
    );
  };

  function revealSelectedMockJob() {
    if (!live) {
      makeSelectedCompletedJobVisible(mockVisibleCompletedJobIds, currentState.jobs, selectedJobId);
    }
  }

  function pruneExpandedMockJobs() {
    if (!live) {
      removeInvisibleExpandedJobs(
        expandedJobIds,
        getFilteredScopedJobs(currentState.jobs, aoiFilter, jobFilters, packageScope),
        mockVisibleCompletedJobIds,
        jobFilters
      );
    }
  }

  const unsubscribeJobs = store.subscribe((state, workspaceCatalogue) => {
    currentState = state;
    if (
      (workspaceCatalogue || state.lastChange?.membershipChanged) &&
      selectedJobId &&
      !getJobById(state.jobs, selectedJobId)
    ) {
      selectedJobId = "";
      viewMode = JOB_LIST_VIEW_MODE.LIST;
      shouldNotifySelectionClearedOnBack = false;
    }
    revealSelectedMockJob();
    pruneExpandedMockJobs();
    if (!live) removeMissingVisibleCompletedJobs(mockVisibleCompletedJobIds, state.jobs);
    render();
  });

  const unsubscribeFilters =
    jobFilterStore?.subscribe?.((snapshot) => {
      if (
        live &&
        JSON.stringify(filtersForLiveList(jobFilters)) !==
          JSON.stringify(filtersForLiveList(snapshot.filters))
      )
        page = 1;
      jobFilters = snapshot.filters;
      pruneExpandedMockJobs();
      render();
    }) ?? (() => {});

  return {
    element: rootElement,
    setPanelOpen(open) {
      panelOpen = open;
      syncCompilerVisibility();
    },
    setMainMapActive(active) {
      if (mainMapActive === active) return;
      mainMapActive = active;
      syncCompilerVisibility();
      if (!active) {
        retireQcView();
        mainMapVisit++;
        currentRefresh = null;
        history.select(null);
        historyView = null;
      } else if (viewMode === JOB_LIST_VIEW_MODE.DETAILS) render();
    },
    setCommentViewer(viewer) {
      commentViewer = viewer;
      render();
    },
    getStatusForMode: (mode) => listStatuses[mode] ?? listStatuses.compilation,
    setPackageScope(nextScope) {
      if (sourceMode !== "live" || !alive) return;
      const next = nextScope ?? { pipelineIds: [], workspaceKeys: null };
      if (JSON.stringify(next) === JSON.stringify(packageScope)) return;
      const modeChanged = isQcMode(next) !== isQcMode(packageScope);
      if (
        modeChanged ||
        JSON.stringify(selectedScopes(next)) !== JSON.stringify(selectedScopes(packageScope))
      ) {
        page = 1;
      }
      packageScope = next;
      if (modeChanged) retireQcView();
      if (!modeChanged) pruneExpandedMockJobs();
      render();
    },
    invalidatePackageHistory(id) {
      if (history.getSnapshot().packageId === id) void history.invalidate();
    },
    refreshJobs({
      manual = false,
      afterAssignment = false,
      automatic = false,
      afterMetadata = false,
    } = {}) {
      return runJobsRefresh({
        source: automatic
          ? "auto"
          : afterAssignment
            ? "assignment-return"
            : afterMetadata
              ? "metadata-return"
              : manual
                ? "manual"
                : "panel-open",
        showSuccessNoticeOnSuccess: manual,
      });
    },
    showJobsForAoi(selectedAoi) {
      retireQcView();
      selectedJobId = "";
      viewMode = JOB_LIST_VIEW_MODE.LIST;
      shouldNotifySelectionClearedOnBack = false;
      const nextAoi = normalizeAoiFilter(selectedAoi);
      if (nextAoi.aoiId !== aoiFilter?.aoiId) page = 1;
      aoiFilter = nextAoi;
      expandedJobIds.clear();

      if (currentState.jobs.length === 0 && !currentState.isLoading) {
        return sourceMode === "live"
          ? runJobsRefresh({ source: "selection" })
          : loadJobs(store, mockVisibleCompletedJobIds);
      }

      render();

      return Promise.resolve({
        ok: true,
      });
    },
    async showJobDetails(selectedJob) {
      retireQcView();
      const normalizedSelectedJob = normalizeSelectedJob(selectedJob);

      if (!normalizedSelectedJob.jobId) {
        return {
          ok: false,
        };
      }

      selectedJobId = normalizedSelectedJob.jobId;
      viewMode = JOB_LIST_VIEW_MODE.DETAILS;
      openInformationOnRender = true;
      shouldNotifySelectionClearedOnBack = true;
      aoiFilter = null;
      expandedJobIds.add(selectedJobId);

      if (currentState.jobs.length === 0 && !currentState.isLoading) {
        const result = await (sourceMode === "live"
          ? runJobsRefresh({ source: "selection" })
          : loadJobs(store, mockVisibleCompletedJobIds));

        if (sourceMode === "live" && (!alive || result.stale)) return result;
        revealSelectedMockJob();
        render();
        focusJobDetails(rootElement, selectedJobId);

        return result;
      }

      revealSelectedMockJob();
      render();
      focusJobDetails(rootElement, selectedJobId);

      return Promise.resolve({
        ok: true,
      });
    },
    showJobListFromDetails,
    clearAoiFilter,
    clearSelectedJob,
    hideCompletedJobs() {
      if (live) return;
      mockVisibleCompletedJobIds.clear();
      revealSelectedMockJob();
      pruneExpandedMockJobs();
      render();
    },
    closeQcConfirmation() {
      retireQcView();
    },
    destroy() {
      alive = false;
      rejectionDialog?.destroy();
      feedbackViewer?.destroy();
      history.destroy();
      compilerRows = [];
      profiles?.setVisibleCompilers([]);
      ownActorProfiles?.destroy();
      historyView = null;
      focusRecovery.destroy();
      unsubscribeJobs();
      unsubscribeFilters();
      rootElement.replaceChildren();
    },
  };
}

async function loadJobs(
  store,
  mockVisibleCompletedJobIds,
  { showErrorNoticeOnFailure = true, cancelOnLeave = false } = {}
) {
  mockVisibleCompletedJobIds.clear();

  const result = await store.loadJobs(cancelOnLeave ? { cancelOnLeave } : undefined);

  if (!result.stale && !result.ok && showErrorNoticeOnFailure) {
    showErrorNotice({
      title: "Packages could not be loaded",
      message: result.error.message,
    });
  }

  return result;
}

function renderJobList({
  rootElement,
  liveStatusToolbar,
  listStatus,
  selectVisiblePage,
  feedbackViewer,
  history,
  historyPosition,
  commentViewer,
  state,
  store,
  sourceMode,
  jobFilters,
  aoiFilter,
  packageScope,
  qcActions,
  selectedJobId,
  viewMode,
  expandedJobIds,
  mockVisibleCompletedJobIds,
  pendingMutationJobIds,
  collapsedPackageIds,
  clearAoiFilter,
  clearJobFilters,
  runJobsRefresh,
  render,
  openJobDetailsFromList,
  showJobListFromDetails,
  requestJobMapFocus,
  clearJobMapFocus,
}) {
  if (viewMode === JOB_LIST_VIEW_MODE.DETAILS) {
    return renderJobDetailsView({
      rootElement,
      feedbackViewer,
      history,
      historyPosition,
      qcActions,
      state,
      store,
      selectedJobId,
      mockVisibleCompletedJobIds,
      pendingMutationJobIds,
      runJobsRefresh,
      render,
      showJobListFromDetails,
      requestJobMapFocus,
      clearJobMapFocus,
    });
  }

  const qc = isQcMode(packageScope);
  if (liveStatusToolbar) jobFilters = filtersForLiveList(jobFilters);
  const scopedJobs = getScopedJobs(state.jobs, aoiFilter, packageScope);
  const filteredScopedJobs = filterJobs(scopedJobs, jobFilters);
  const visibleJobs = liveStatusToolbar
    ? filteredScopedJobs.filter((job) => matchesPackageStatus(job, packageScope?.mode, listStatus))
    : getVisibleJobs(filteredScopedJobs, mockVisibleCompletedJobIds, jobFilters);
  const hiddenCompletedCount = liveStatusToolbar
    ? 0
    : getHiddenCompletedCount(filteredScopedJobs, mockVisibleCompletedJobIds, jobFilters);
  const groups = liveStatusToolbar
    ? groupJobsByPackage(visibleJobs)
    : visibleJobs.map((job) => ({ key: job.id, jobs: [job] }));
  const visibleGroups = liveStatusToolbar
    ? selectVisiblePage(groups, state.jobs.length > 0 || (!state.isLoading && !state.error))
    : groups;
  const contentElements = [];

  if (aoiFilter) {
    contentElements.push(createAoiFilterScope({ aoiFilter, clearAoiFilter }));
  }

  if (hasActiveJobFilters(jobFilters)) {
    contentElements.push(createJobFilterScope({ jobFilters, clearJobFilters }));
  }

  if (state.isLoading && state.jobs.length === 0) {
    rootElement.replaceChildren(...contentElements, createLoadingState());
    return;
  }

  if (state.error && state.jobs.length === 0) {
    rootElement.replaceChildren(
      ...contentElements,
      createErrorState({
        title: "Packages are unavailable",
        message: state.error.message,
        isLoading: state.isLoading,
        onRetry() {
          void runJobsRefresh({ source: "retry", showSuccessNoticeOnSuccess: true });
        },
      })
    );
    return;
  }

  if (!liveStatusToolbar) {
    contentElements.push(
      createMockListToolbar({ visibleJobs, hiddenCompletedCount, expandedJobIds, render })
    );
  }

  if (state.error) {
    contentElements.push(
      createInlineErrorState({
        title: "Latest Packages operation failed",
        message: state.error.message,
        isLoading: state.isLoading,
        onRetry() {
          void runJobsRefresh({
            source: "retry",
            showSuccessNoticeOnSuccess: true,
          });
        },
      })
    );
  }

  if (visibleJobs.length === 0) {
    contentElements.push(
      liveStatusToolbar
        ? createLiveEmptyState(qc, listStatus)
        : createEmptyState({ hiddenCompletedCount, aoiFilter, jobFilters })
    );
    rootElement.replaceChildren(...contentElements);
    return;
  }

  const listElement = document.createElement("div");
  listElement.className = "job-list__items";

  for (const group of visibleGroups) {
    if (sourceMode === "live" && group.jobs.length > 1) {
      listElement.appendChild(
        createPackageGroup({
          group,
          collapsedPackageIds,
          cardOptions: {
            commentViewer,
            feedbackViewer,
            qcActions,
            selectedJobId,
            store,
            expandedJobIds,
            mockVisibleCompletedJobIds,
            pendingMutationJobIds,
            render,
            openJobDetailsFromList,
          },
        })
      );
      continue;
    }
    listElement.appendChild(
      createJobCard({
        job: group.jobs[0],
        commentViewer,
        feedbackViewer,
        qcActions,
        selectedJobId,
        store,
        expandedJobIds,
        mockVisibleCompletedJobIds,
        pendingMutationJobIds,
        render,
        openJobDetailsFromList,
      })
    );
  }

  contentElements.push(listElement);
  rootElement.replaceChildren(...contentElements);
}

function renderJobDetailsView({
  rootElement,
  feedbackViewer,
  history,
  historyPosition,
  qcActions,
  state,
  store,
  selectedJobId,
  mockVisibleCompletedJobIds,
  pendingMutationJobIds,
  runJobsRefresh,
  render,
  showJobListFromDetails,
  requestJobMapFocus,
  clearJobMapFocus,
}) {
  const selectedJob = getJobById(state.jobs, selectedJobId);
  const contentElements = [];

  if (state.isLoading && state.jobs.length === 0) {
    rootElement.replaceChildren(createLoadingState());
    return;
  }

  if (state.error && state.jobs.length === 0) {
    rootElement.replaceChildren(
      createErrorState({
        title: "Packages are unavailable",
        message: state.error.message,
        isLoading: state.isLoading,
        onRetry() {
          void runJobsRefresh({ source: "retry", showSuccessNoticeOnSuccess: true });
        },
      })
    );
    return;
  }

  if (!selectedJob) {
    rootElement.replaceChildren(
      createSelectedJobMissingState({
        selectedJobId,
        showJobListFromDetails,
      })
    );
    return;
  }

  contentElements.push(
    createJobDetailsHeader({
      job: selectedJob,
      feedbackViewer,
      requestJobMapFocus,
      clearJobMapFocus,
    })
  );

  if (state.error) {
    contentElements.push(
      createInlineErrorState({
        title: "Latest Packages operation failed",
        message: state.error.message,
        isLoading: state.isLoading,
        onRetry() {
          void runJobsRefresh({
            source: "retry",
            showSuccessNoticeOnSuccess: true,
          });
        },
      })
    );
  }

  const detailsElement = document.createElement("article");
  detailsElement.className = "job-details";
  if (selectedJob.source === "live") detailsElement.classList.add("job-details--live");
  detailsElement.dataset.jobDetailsId = selectedJob.id;
  detailsElement.dataset.jobId = selectedJob.id;
  detailsElement.tabIndex = -1;

  const compiler = qcActions
    ? createCompilationAttribution(selectedJob, qcActions.getKnownProfile)
    : null;
  compiler?.update(history.getSnapshot());
  detailsElement.append(
    createJobDetailsStatusSection({
      job: selectedJob,
      qcActions,
      compiler,
      store,
      mockVisibleCompletedJobIds,
      pendingMutationJobIds,
      render,
    }),
    ...(selectedJob.source === "live" ? [] : [createJobDetailsSummary(selectedJob)]),
    createJobDetailsFactSection(selectedJob),
    ...(selectedJob.jobStatus?.qc?.updatedAtUtc && !selectedJob.jobStatus.qc.rejection
      ? [createQcDecisionEvidence(selectedJob)]
      : []),
    ...(selectedJob.source === "live" ? [] : [createJobDetailsAoiSection(selectedJob)])
  );
  const historySection =
    selectedJob.source === "live" && history.getSnapshot().packageId
      ? createPackageHistory({
          snapshot: history.getSnapshot(),
          onRefresh: history.refresh,
          onLoadOlder: history.loadOlder,
          onRetry: history.retry,
          readingPosition: historyPosition,
        })
      : null;
  if (historySection) detailsElement.append(historySection.element);

  contentElements.push(detailsElement);
  rootElement.replaceChildren(...contentElements);
  return (
    historySection && {
      ...historySection,
      jobId: selectedJob.id,
      update(snapshot) {
        historySection.update(snapshot);
        compiler?.update(snapshot);
      },
    }
  );
}

function createJobDetailsHeader({ job, feedbackViewer, requestJobMapFocus, clearJobMapFocus }) {
  const headerElement = document.createElement("div");
  headerElement.className = "job-details__header";
  if (job.source === "live") headerElement.classList.add("job-details__header--live");

  const titleGroupElement = document.createElement("div");
  titleGroupElement.className = "job-details__title-group";

  const eyebrowElement = document.createElement("p");
  eyebrowElement.className = "job-details__eyebrow";
  eyebrowElement.textContent = "Selected Package";

  const livePresentation = getLiveJobPresentation(job);
  const titleElement = document.createElement("h3");
  titleElement.className = "job-details__title";
  titleElement.textContent = livePresentation?.shortId ?? job.title;

  const metaElement = document.createElement("div");
  metaElement.className = "job-details__badge-row";
  metaElement.append(
    createJobStatusBadge(job),
    createPriorityBadge(job),
    ...(job.source === "live" ? [] : [createAffectedAoiBadge(job)])
  );

  if (feedbackViewer && job.jobStatus?.qc?.rejection) {
    metaElement.append(feedbackViewer.createButton(job));
  }
  if (!livePresentation) titleGroupElement.append(eyebrowElement);
  titleGroupElement.append(titleElement);
  if (livePresentation?.packageTitle) {
    const descriptionElement = document.createElement("p");
    descriptionElement.className = "job-details__package-title";
    descriptionElement.textContent = livePresentation.packageTitle;
    titleGroupElement.append(descriptionElement);
  }
  titleGroupElement.append(metaElement);

  const actionsElement = document.createElement("div");
  actionsElement.className = "job-details__header-actions";

  if (!livePresentation) {
    const focusMapButton = createToolbarButton("Focus map");
    focusMapButton.title = "Filter the map to this Package and highlight related AOIs";
    focusMapButton.addEventListener("click", () => requestJobMapFocus?.(job));

    const clearMapFocusButton = createToolbarButton("Clear map focus");
    clearMapFocusButton.title = "Return the map to the normal Package context";
    clearMapFocusButton.addEventListener("click", () => clearJobMapFocus?.());

    actionsElement.append(focusMapButton, clearMapFocusButton);
  }
  headerElement.append(titleGroupElement);
  if (!livePresentation) headerElement.append(actionsElement);

  return headerElement;
}

function createJobDetailsSummary(job) {
  const sectionElement = createJobDetailsSection("Summary");

  const summaryElement = document.createElement("p");
  summaryElement.className = "job-details__summary";
  summaryElement.textContent = job.summary || "No summary provided.";

  sectionElement.append(summaryElement);

  return sectionElement;
}

function createJobDetailsFactSection(job) {
  const sectionElement = createJobDetailsSection(job.source === "live" ? null : "Details");
  const factGridElement = document.createElement("dl");
  factGridElement.className = "job-details__fact-grid";

  if (job.source === "live") {
    sectionElement.classList.add("job-details__section--live-facts");
    const presentation = getLiveJobPresentation(job);
    factGridElement.append(createJobDetailFact("Workstream", presentation.pipeline));
    if (job.createdAt) {
      const label = /^\d{4}-\d{2}-\d{2}$/.test(job.createdAt)
        ? formatDate(job.createdAt)
        : historyTimeLabel(job.createdAt);
      factGridElement.append(createJobDetailFact("Created", label));
    }
  } else {
    factGridElement.append(
      createJobDetailFact("Package ID", job.id),
      createJobDetailFact("Created", formatDate(job.createdAt)),
      createJobDetailFact("Deadline", formatDate(job.deadline)),
      createJobDetailFact("Status", getJobStatusLabel(job.status)),
      createJobDetailFact("Priority", getJobPriorityLabel(job.priority)),
      createJobDetailFact("Geometry", getJobGeometryTypeLabel(job)),
      createJobDetailFact("Affected AOIs", String(job.relatedAoiIds.length))
    );
  }

  sectionElement.append(factGridElement);

  return sectionElement;
}

function createJobDetailsStatusSection({
  job,
  qcActions,
  compiler,
  store,
  mockVisibleCompletedJobIds,
  pendingMutationJobIds,
  render,
}) {
  const sectionElement = createJobDetailsSection(job.source === "live" ? null : "Update status");

  const hintElement = document.createElement("p");
  hintElement.className = "job-details__hint";
  hintElement.textContent = "Status changes are saved through the current Packages service.";

  if (qcActions) {
    sectionElement.classList.add("job-details__section--live-status");
    sectionElement.append(createQcWorkflow({ job, store, qcActions, compiler }));
    return sectionElement;
  }

  const actionsElement = createStatusActions({
    job,
    mockVisibleCompletedJobIds,
    pendingMutationJobIds,
    store,
    render,
  });
  actionsElement.setAttribute("role", "group");
  actionsElement.setAttribute("aria-label", "Update Package status");
  if (job.source === "live") {
    sectionElement.classList.add("job-details__section--live-status");
    sectionElement.append(actionsElement);
  } else {
    sectionElement.append(hintElement, actionsElement);
  }

  return sectionElement;
}

function createJobDetailsAoiSection(job) {
  const sectionElement = createJobDetailsSection("Related AOIs");

  if (job.relatedAoiIds.length === 0) {
    const emptyElement = document.createElement("p");
    emptyElement.className = "job-details__empty";
    emptyElement.textContent = "No related AOIs registered for this Package.";
    sectionElement.append(emptyElement);

    return sectionElement;
  }

  const listElement = document.createElement("ul");
  listElement.className = "job-details__aoi-list";

  for (const aoiId of job.relatedAoiIds) {
    const itemElement = document.createElement("li");
    itemElement.className = "job-details__aoi-item";
    itemElement.textContent = aoiId;
    listElement.appendChild(itemElement);
  }

  sectionElement.append(listElement);

  return sectionElement;
}

function createJobDetailsSection(title) {
  const sectionElement = document.createElement("section");
  sectionElement.className = "job-details__section";

  if (title) {
    const titleElement = document.createElement("h4");
    titleElement.className = "job-details__section-title";
    titleElement.textContent = title;
    sectionElement.append(titleElement);
  }

  return sectionElement;
}

function createJobDetailFact(label, value) {
  const factElement = document.createElement("div");
  factElement.className = "job-details__fact";

  const labelElement = document.createElement("dt");
  labelElement.className = "job-details__fact-label";
  labelElement.textContent = label;

  const valueElement = document.createElement("dd");
  valueElement.className = "job-details__fact-value";
  valueElement.textContent = value || "-";

  factElement.append(labelElement, valueElement);

  return factElement;
}

function createSelectedJobMissingState({ selectedJobId, showJobListFromDetails }) {
  const containerElement = document.createElement("div");
  containerElement.className = "job-list__state job-list__state--error";
  containerElement.setAttribute("role", "alert");

  const contentElement = document.createElement("div");
  contentElement.className = "job-list__state-content";
  contentElement.append(
    createStateTitle("Selected Package is unavailable"),
    createStateMessage(
      selectedJobId
        ? "The selected Package is not present in the current Packages snapshot."
        : "No Package is selected."
    )
  );

  const actionsElement = document.createElement("div");
  actionsElement.className = "job-list__state-actions";

  const backButton = document.createElement("calcite-button");
  backButton.scale = "s";
  backButton.kind = "neutral";
  backButton.appearance = "outline";
  backButton.textContent = "Back to Packages";
  backButton.addEventListener("click", showJobListFromDetails);

  actionsElement.append(backButton);
  containerElement.append(contentElement, actionsElement);

  return containerElement;
}

function getFilteredScopedJobs(jobs, aoiFilter, jobFilters, packageScope) {
  return filterJobs(
    getScopedJobs(jobs, aoiFilter, packageScope),
    isQcMode(packageScope) ? filtersForLiveList(jobFilters) : jobFilters
  );
}

function filtersForLiveList(filters) {
  return { ...filters, activeOnly: false, statusValues: [] };
}

function getScopedJobs(jobs, aoiFilter, packageScope) {
  // AOI popup relation filters narrow the current Work Scope, never replace it.
  if (aoiFilter) {
    if (!aoiFilter.aoiId) return [];
    return filterJobsByPackageScope(
      getJobsForAoiFromJobs({ aoiId: aoiFilter.aoiId, jobs }),
      packageScope
    );
  }
  return filterJobsByPackageScope(jobs, packageScope);
}

function getVisibleJobs(jobs, mockVisibleCompletedJobIds, jobFilters) {
  const revealCompletedJobs = shouldRevealCompletedJobsForFilters(jobFilters);

  return jobs.filter(
    (job) =>
      revealCompletedJobs || isActiveJobStatus(job.status) || mockVisibleCompletedJobIds.has(job.id)
  );
}

function getHiddenCompletedCount(jobs, mockVisibleCompletedJobIds, jobFilters) {
  if (shouldRevealCompletedJobsForFilters(jobFilters)) {
    return 0;
  }

  return jobs.filter(
    (job) => isCompletedJobStatus(job.status) && !mockVisibleCompletedJobIds.has(job.id)
  ).length;
}

function getJobById(jobs, jobId) {
  const normalizedJobId = normalizeOptionalString(jobId);

  if (!normalizedJobId) {
    return null;
  }

  return jobs.find((job) => job.id === normalizedJobId) ?? null;
}

function makeSelectedCompletedJobVisible(mockVisibleCompletedJobIds, jobs, selectedJobId) {
  if (!selectedJobId) {
    return;
  }

  const selectedJob = jobs.find((job) => job.id === selectedJobId);

  if (isCompletedJobStatus(selectedJob?.status)) {
    mockVisibleCompletedJobIds.add(selectedJobId);
  }
}

function removeInvisibleExpandedJobs(expandedJobIds, jobs, mockVisibleCompletedJobIds, jobFilters) {
  const visibleJobIds = new Set(
    getVisibleJobs(jobs, mockVisibleCompletedJobIds, jobFilters).map((job) => job.id)
  );

  for (const jobId of expandedJobIds) {
    if (!visibleJobIds.has(jobId)) {
      expandedJobIds.delete(jobId);
    }
  }
}

function removeMissingVisibleCompletedJobs(mockVisibleCompletedJobIds, jobs) {
  const jobIds = new Set(jobs.map((job) => job.id));

  for (const jobId of mockVisibleCompletedJobIds) {
    if (!jobIds.has(jobId)) {
      mockVisibleCompletedJobIds.delete(jobId);
    }
  }
}

function createAoiFilterScope({ aoiFilter, clearAoiFilter }) {
  const scopeElement = document.createElement("div");
  scopeElement.className = "job-list__scope";
  scopeElement.setAttribute("role", "status");

  const textElement = document.createElement("div");
  textElement.className = "job-list__scope-text";

  const labelElement = document.createElement("p");
  labelElement.className = "job-list__scope-label";
  labelElement.textContent = "Packages for selected AOI";

  const titleElement = document.createElement("p");
  titleElement.className = "job-list__scope-title";
  titleElement.textContent = aoiFilter.aoiName;

  textElement.append(labelElement, titleElement);

  const clearButton = createToolbarButton("Clear AOI filter");
  clearButton.addEventListener("click", clearAoiFilter);

  scopeElement.append(textElement, clearButton);

  return scopeElement;
}

function createJobFilterScope({ jobFilters, clearJobFilters }) {
  const scopeElement = document.createElement("div");
  scopeElement.className = "job-list__scope job-list__scope--filters";
  scopeElement.setAttribute("role", "status");

  const textElement = document.createElement("div");
  textElement.className = "job-list__scope-text";

  const labelElement = document.createElement("p");
  labelElement.className = "job-list__scope-label";
  labelElement.textContent = "Filters active";

  const titleElement = document.createElement("p");
  titleElement.className = "job-list__scope-title";
  titleElement.textContent = getActiveJobFilterSummary(jobFilters);

  textElement.append(labelElement, titleElement);

  const clearButton = createToolbarButton("Clear filters");
  clearButton.addEventListener("click", clearJobFilters);

  scopeElement.append(textElement, clearButton);

  return scopeElement;
}

function selectedScopes(scope) {
  const ids = scope?.pipelineIds ?? [scope?.pipelineId];
  const keys = scope?.workspaceKeys ?? (scope?.workspaceId ? [scope.workspaceId] : null);
  return [[...ids].sort(), keys && [...keys].sort()];
}

function createLiveStatusToolbar({ onStatus, onPage }) {
  const element = document.createElement("div");
  element.className = "job-list__toolbar job-list__toolbar--live";
  const label = document.createElement("label");
  label.className = "job-list__status-filter";
  label.textContent = "Status";
  const select = document.createElement("select");
  select.dataset.jobFocus = "list-status";
  select.addEventListener("change", () => onStatus(select.value));
  label.append(select);
  const pager = document.createElement("div");
  pager.className = "job-list__pager";
  pager.setAttribute("role", "group");
  pager.setAttribute("aria-label", "Package pages");

  function pageButton(direction, name, iconName) {
    const button = document.createElement("button");
    button.type = "button";
    button.title = name;
    button.setAttribute("aria-label", name);
    const icon = document.createElement("calcite-icon");
    icon.icon = iconName;
    icon.scale = "s";
    icon.setAttribute("aria-hidden", "true");
    button.append(icon);
    button.addEventListener("click", () => {
      if (!button.disabled) onPage(direction);
    });
    return button;
  }
  const previous = pageButton(-1, "Previous page", "chevron-left");
  const next = pageButton(1, "Next page", "chevron-right");
  const count = document.createElement("p");
  count.className = "job-list__count";
  count.setAttribute("role", "status");
  pager.append(previous, count, next);
  element.append(label, pager);
  let currentMode = null;
  return {
    element,
    focus: () => select.focus({ preventScroll: true }),
    update(mode, selection, { total, page, pages, offset }) {
      if (currentMode !== mode) {
        currentMode = mode;
        select.replaceChildren(
          ...LIVE_STATUS_OPTIONS[mode].map(([value, name]) => {
            const option = document.createElement("option");
            option.value = value;
            option.textContent = name;
            return option;
          })
        );
      }
      if (select.value !== selection) select.value = selection;
      const active = document.activeElement;
      pager.setAttribute(
        "aria-label",
        pages ? `Package pages · Page ${page} of ${pages}` : "Package pages"
      );
      previous.disabled = !pages || page <= 1;
      next.disabled = !pages || page >= pages;
      if ((active === previous && previous.disabled) || (active === next && next.disabled)) {
        const other = active === previous ? next : previous;
        (other.disabled ? select : other).focus({ preventScroll: true });
      }
      const text =
        total > LIVE_PAGE_SIZE
          ? `${offset + 1}–${Math.min(offset + LIVE_PAGE_SIZE, total)} of ${total} · Page ${page}/${pages}`
          : total === null
            ? ""
            : `${total} Package${total === 1 ? "" : "s"}`;
      if (count.textContent !== text) count.textContent = text;
    },
  };
}

function createMockListToolbar({ visibleJobs, hiddenCompletedCount, expandedJobIds, render }) {
  const toolbarElement = document.createElement("div");
  toolbarElement.className = "job-list__toolbar";

  const countGroupElement = document.createElement("div");
  countGroupElement.className = "job-list__count-group";

  const countElement = document.createElement("p");
  countElement.className = "job-list__count";
  countElement.textContent = `${visibleJobs.length} visible Packages`;

  countGroupElement.append(countElement);
  if (hiddenCompletedCount > 0) {
    const hiddenCount = document.createElement("p");
    hiddenCount.className = "job-list__hidden-done-count";
    hiddenCount.textContent = `${hiddenCompletedCount} completed hidden`;
    countGroupElement.append(hiddenCount);
  }

  const toolbarActionsElement = document.createElement("div");
  toolbarActionsElement.className = "job-list__toolbar-actions";

  const expandActionsElement = document.createElement("div");
  expandActionsElement.className = "job-list__toolbar-action-row";

  const expandAllButton = createToolbarButton("Expand all");
  expandAllButton.disabled =
    visibleJobs.length === 0 || areAllVisibleJobsExpanded(visibleJobs, expandedJobIds);
  expandAllButton.addEventListener("click", () => {
    for (const job of visibleJobs) {
      expandedJobIds.add(job.id);
    }

    render();
  });

  const collapseAllButton = createToolbarButton("Collapse all");
  collapseAllButton.disabled = !hasExpandedVisibleJobs(visibleJobs, expandedJobIds);
  collapseAllButton.addEventListener("click", () => {
    expandedJobIds.clear();
    render();
  });

  expandActionsElement.append(expandAllButton, collapseAllButton);
  toolbarActionsElement.append(expandActionsElement);
  toolbarElement.append(countGroupElement, toolbarActionsElement);

  return toolbarElement;
}

function areAllVisibleJobsExpanded(visibleJobs, expandedJobIds) {
  return visibleJobs.length > 0 && visibleJobs.every((job) => expandedJobIds.has(job.id));
}

function hasExpandedVisibleJobs(visibleJobs, expandedJobIds) {
  return visibleJobs.some((job) => expandedJobIds.has(job.id));
}

function createToolbarButton(label) {
  const buttonElement = document.createElement("calcite-button");
  buttonElement.appearance = "outline";
  buttonElement.kind = "neutral";
  buttonElement.scale = "s";
  buttonElement.textContent = label;
  buttonElement.dataset.jobFocus = label;

  return buttonElement;
}

function createPackageGroup({ group, collapsedPackageIds, cardOptions }) {
  const first = group.jobs[0];
  const container = document.createElement("details");
  container.className = "job-list__package-group";
  container.dataset.packageId = first.packageId;
  container.open = !collapsedPackageIds.has(group.key);

  const summary = document.createElement("summary");
  summary.className = "job-list__package-summary";
  const title = document.createElement("span");
  title.className = "job-list__package-title";
  title.textContent = getLiveJobPresentation(first)?.shortId ?? first.title;
  const meta = document.createElement("span");
  meta.className = "job-list__package-meta";
  const pipelineCount = new Set(
    group.jobs
      .map(
        (job) =>
          normalizeOptionalString(job.pipelineId) || normalizeOptionalString(job.pipelineName)
      )
      .filter(Boolean)
  ).size;
  const workspaceCount = new Set(
    group.jobs
      .map(
        (job) =>
          normalizeOptionalString(job.workspaceId) || normalizeOptionalString(job.workspaceName)
      )
      .filter(Boolean)
  ).size;
  meta.textContent =
    pipelineCount > 1
      ? `${pipelineCount} workstreams`
      : workspaceCount > 1
        ? `${workspaceCount} workspaces`
        : `${group.jobs.length} Jobs`;
  summary.append(title, meta);

  const entries = document.createElement("div");
  entries.className = "job-list__package-entries";
  for (const job of group.jobs) {
    entries.append(createJobCard({ job, nested: true, ...cardOptions }));
  }
  container.append(summary, entries);
  container.addEventListener("toggle", () => {
    if (!container.isConnected) return;
    if (container.open) collapsedPackageIds.delete(group.key);
    else collapsedPackageIds.add(group.key);
    cardOptions.commentViewer?.syncList();
    cardOptions.feedbackViewer?.sync();
    cardOptions.qcActions?.syncCompilerVisibility?.();
  });
  return container;
}

function createJobCard({
  job,
  commentViewer,
  feedbackViewer,
  qcActions,
  selectedJobId,
  store,
  expandedJobIds,
  mockVisibleCompletedJobIds,
  pendingMutationJobIds,
  render,
  openJobDetailsFromList,
  nested = false,
}) {
  const isExpanded = expandedJobIds.has(job.id);
  const isSelected = job.id === selectedJobId;
  const cardElement = document.createElement("article");

  cardElement.className = job.source === "live" ? "job-card job-card--live" : "job-card";
  cardElement.dataset.jobId = job.id;
  cardElement.dataset.jobStatus = job.status;
  cardElement.dataset.jobPriority = job.priority;
  cardElement.tabIndex = -1;

  if (isSelected) {
    cardElement.classList.add("job-card--selected");
    cardElement.setAttribute("aria-label", `Selected Package: ${job.title}`);
  }

  cardElement.appendChild(
    createJobCardSummary({
      job,
      commentViewer,
      feedbackViewer,
      qcActions,
      isExpanded,
      expandedJobIds,
      mockVisibleCompletedJobIds,
      pendingMutationJobIds,
      store,
      render,
      openJobDetailsFromList,
      nested,
    })
  );

  if (isExpanded && job.source !== "live") {
    cardElement.appendChild(createJobCardDetails(job));
  }

  return cardElement;
}

function createJobCardSummary({
  job,
  commentViewer,
  feedbackViewer,
  qcActions,
  isExpanded,
  expandedJobIds,
  mockVisibleCompletedJobIds,
  pendingMutationJobIds,
  store,
  render,
  openJobDetailsFromList,
  nested = false,
}) {
  const summaryElement = document.createElement("div");
  summaryElement.className = "job-card__summary-layout";

  const topRowElement = document.createElement("div");
  topRowElement.className = "job-card__top-row";
  topRowElement.append(
    createJobTitleRow({ job, isExpanded, expandedJobIds, render, openJobDetailsFromList, nested }),
    createBadgeColumn(job, commentViewer, feedbackViewer)
  );

  const bottomRowElement = document.createElement("div");
  bottomRowElement.className = "job-card__bottom-row";
  if (job.source !== "live") bottomRowElement.append(createDateChips(job));
  bottomRowElement.append(
    qcActions
      ? createQcWorkflow({ job, store, qcActions })
      : createStatusActions({
          job,
          mockVisibleCompletedJobIds,
          pendingMutationJobIds,
          store,
          render,
        })
  );

  summaryElement.append(topRowElement, bottomRowElement);

  return summaryElement;
}

function createJobTitleRow({
  job,
  isExpanded,
  expandedJobIds,
  render,
  openJobDetailsFromList,
  nested = false,
}) {
  const titleRowElement = document.createElement("div");
  titleRowElement.className = "job-card__title-row";

  const detailsButton = document.createElement("calcite-action");
  detailsButton.className = "job-card__details-action";
  detailsButton.dataset.jobFocus = "details";
  detailsButton.icon = "information";
  detailsButton.text = "Open Package details";
  detailsButton.title = "Open Package details";
  detailsButton.addEventListener("click", () => {
    openJobDetailsFromList(job.id);
  });

  const titleElement = document.createElement("h3");
  titleElement.className = "job-card__title";
  const livePresentation = getLiveJobPresentation(job);
  titleElement.textContent =
    nested && livePresentation
      ? livePresentation.context || livePresentation.shortId
      : (livePresentation?.shortId ?? job.title);

  if (livePresentation) {
    titleRowElement.append(detailsButton);
    const textElement = document.createElement("div");
    textElement.className = "job-card__identity";
    const headingElement = document.createElement("div");
    headingElement.className = "job-card__identity-heading";
    headingElement.append(titleElement);
    // Package IDs are canonical API/deep-link identities; the visible short ID is not.
    if (typeof job.packageId === "string" && job.packageId.trim()) {
      try {
        const link = document.createElement("a");
        link.className = "job-card__assignment-link";
        link.href = assignmentPath(
          job.packageId,
          getApplicationBasePath(globalThis.location?.pathname ?? "/")
        );
        link.target = "_blank";
        link.rel = "noopener noreferrer";
        link.title = `Open Package assignment for ${livePresentation.shortId} in new tab`;
        link.setAttribute("aria-label", link.title);

        const icon = document.createElement("calcite-icon");
        icon.icon = "launch";
        icon.scale = "s";
        icon.setAttribute("aria-hidden", "true");
        link.append(icon);
        headingElement.append(link);
      } catch {
        // An unencodable external identifier must not break the Packages list.
      }
    }
    textElement.append(headingElement);
    if (livePresentation.context && !nested) {
      const contextElement = document.createElement("p");
      contextElement.className = "job-card__context";
      contextElement.textContent = livePresentation.context;
      textElement.append(contextElement);
    }
    titleRowElement.append(textElement);
  } else {
    const expandButton = document.createElement("calcite-action");
    expandButton.className = "job-card__expand-action";
    expandButton.dataset.jobFocus = "expand";
    expandButton.icon = isExpanded ? "chevron-up" : "chevron-down";
    expandButton.text = isExpanded ? "Collapse Package card" : "Expand Package card";
    expandButton.title = isExpanded ? "Collapse Package card" : "Expand Package card";
    expandButton.addEventListener("click", () => {
      if (isExpanded) {
        expandedJobIds.delete(job.id);
      } else {
        expandedJobIds.add(job.id);
      }

      render();
    });

    titleRowElement.append(expandButton, detailsButton, titleElement);
  }

  return titleRowElement;
}

function createBadgeColumn(job, commentViewer, feedbackViewer) {
  const badgeColumnElement = document.createElement("div");
  badgeColumnElement.className = "job-card__badge-column";
  badgeColumnElement.append(createPriorityBadge(job));
  if (job.source !== "live") {
    badgeColumnElement.append(createAffectedAoiBadge(job));
    return badgeColumnElement;
  }
  const actions = document.createElement("div");
  actions.className = "job-card__evidence-actions";
  if (job.packageId && job.pipelineId && commentViewer) {
    actions.append(commentViewer.createButton(job));
  }
  if (feedbackViewer && job.jobStatus?.qc?.rejection) {
    actions.append(feedbackViewer.createButton(job));
  }
  if (actions.children.length) badgeColumnElement.append(actions);
  return badgeColumnElement;
}

function createDateChips(job) {
  const containerElement = document.createElement("div");
  containerElement.className = "job-card__date-chips";
  if (job.source === "live") {
    containerElement.append(
      createDateChip({ icon: "calendar", label: "Created", value: formatDate(job.createdAt) })
    );
    return containerElement;
  }
  containerElement.append(
    createDateChip({
      icon: "calendar",
      label: "Created",
      value: formatDate(job.createdAt),
    }),
    createDateChip({
      icon: "date-time",
      label: "Deadline",
      value: formatDate(job.deadline),
    })
  );

  return containerElement;
}

function createDateChip({ icon, label, value }) {
  const chipElement = document.createElement("span");
  chipElement.className = "job-card__date-chip";
  chipElement.title = `${label}: ${value}`;
  chipElement.setAttribute("aria-label", `${label}: ${value}`);

  const iconElement = document.createElement("calcite-icon");
  iconElement.icon = icon;
  iconElement.scale = "s";
  iconElement.setAttribute("aria-hidden", "true");

  const valueElement = document.createElement("span");
  valueElement.className = "job-card__date-chip-text";
  valueElement.textContent = value;

  chipElement.append(iconElement, valueElement);

  return chipElement;
}

function createPriorityBadge(job) {
  const priorityElement = document.createElement("span");
  priorityElement.className = `job-card__priority job-card__priority--${job.source === "live" ? "severity" : job.priority}`;
  if (job.source !== "live") {
    priorityElement.textContent = getPriorityBadgeLabel(job.priority);
    return priorityElement;
  }
  const { label, exactLabel } = severityChipPresentation(job.severity);
  priorityElement.textContent = label;
  if (exactLabel) {
    priorityElement.title = exactLabel;
    const exact = document.createElement("span");
    exact.className = "visually-hidden";
    exact.textContent = ` (${exactLabel})`;
    priorityElement.append(exact);
  }
  return priorityElement;
}

function getPriorityBadgeLabel(priority) {
  switch (priority) {
    case "low":
      return "LOW";
    case "medium":
      return "MED";
    case "high":
      return "HIGH";
    default:
      return "MED";
  }
}

function createAffectedAoiBadge(job) {
  const aoiCount = job.relatedAoiIds.length;
  const impact = getAffectedAoiImpact(aoiCount);
  const badgeElement = document.createElement("span");

  badgeElement.className = `job-card__aoi-count job-card__aoi-count--${impact}`;
  badgeElement.textContent = String(aoiCount);
  badgeElement.title = `${aoiCount} affected AOI${aoiCount === 1 ? "" : "s"}`;
  badgeElement.setAttribute("aria-label", `${aoiCount} affected AOI${aoiCount === 1 ? "" : "s"}`);

  return badgeElement;
}

function createJobStatusBadge(job) {
  const statusElement = document.createElement("span");
  statusElement.className = `job-details__status job-details__status--${toCssModifier(job.status)}`;
  statusElement.textContent = getJobStatusLabel(job.status);

  return statusElement;
}

function getAffectedAoiImpact(aoiCount) {
  if (aoiCount <= 0) {
    return "none";
  }

  if (aoiCount === 1) {
    return "low";
  }

  if (aoiCount <= 3) {
    return "medium";
  }

  return "high";
}

function createQcDecisionEvidence(job) {
  const qc = job.jobStatus.qc;
  const evidence = document.createElement("p");
  evidence.className = "job-qc-decision";
  const decision = qc.status === "approved" ? "QC approved" : "QC approval undone";
  evidence.textContent = `${decision} · ${historyActorLabel(qc.updatedBy)} · ${historyTimeLabel(qc.updatedAtUtc)}`;
  return evidence;
}

function createCompilationAttribution(job, getKnownProfile) {
  const { updatedBy, updatedAtUtc } = job.jobStatus;
  const label = job.status === JOB_STATUS.NO_UPDATE ? "No update by" : "Compiled by";
  const element = document.createElement("p");
  element.className = "job-qc-compiler";
  const actor = document.createElement("span");
  actor.title = updatedBy ?? "";
  const time = document.createElement("time");
  time.dateTime = updatedAtUtc ?? "";
  time.textContent = updatedAtUtc ? ` · ${historyTimeLabel(updatedAtUtc)}` : "";
  const avatar = createJobActorAvatar();
  element.append(avatar.element, actor, time);
  function showProfile(profile) {
    const displayName = profile?.displayName;
    const account = historyActorLabel(updatedBy);
    actor.textContent = `${label} ${displayName ? `${displayName} (${account})` : account}`;
    avatar.update(profile);
  }
  function update(snapshot) {
    showProfile(getKnownProfile(job.packageId, updatedBy, snapshot));
  }
  update();
  return { element, update, showProfile };
}

function createQcWorkflow({
  job,
  store,
  qcActions,
  compiler = createCompilationAttribution(job, qcActions.getKnownProfile),
}) {
  const workflow = document.createElement("div");
  workflow.className = "job-qc-workflow";
  const actions = document.createElement("div");
  actions.className = "job-card__actions";
  actions.setAttribute("role", "group");
  actions.setAttribute("aria-label", "Quality control");
  const approved = job.jobStatus.qc.status === "approved";
  const evidence = document.createElement("p");
  evidence.className = "job-qc-status";
  evidence.textContent = `${getJobStatusLabel(job.status)} · ${approved ? "Approved" : "Pending QC"}`;
  workflow.append(evidence, compiler.element, actions);
  qcActions.registerCompiler?.(job, compiler);
  const options = approved
    ? [["undoApproval", "Undo approval"]]
    : [
        ["approve", "Approve"],
        ["reject", "Reject"],
      ];
  for (const [action, label] of options) {
    const control = document.createElement("calcite-button");
    control.className = "job-status-button";
    control.scale = "s";
    control.kind = { approve: "brand", reject: "danger", undoApproval: "neutral" }[action];
    control.width = "full";
    control.appearance = action === "approve" ? "solid" : "outline";
    control.disabled = Boolean(store.statusBlocked?.(job));
    control.dataset.jobFocus = `qc:${action}`;
    control.textContent = label;
    installPointerFocusSuppression(control);
    control.addEventListener("click", () => {
      if (control.isConnected === false || store.statusBlocked?.(job)) return;
      if (action === "reject") qcActions.openQcRejection(job);
      else void qcActions.updateQc(job.id, action, job.jobStatus.revision);
    });
    actions.append(control);
  }
  return workflow;
}

function createStatusActions({
  job,
  mockVisibleCompletedJobIds,
  pendingMutationJobIds,
  store,
  render,
}) {
  const actionsElement = document.createElement("div");
  actionsElement.className = "job-card__actions";
  if (job.source === "live") {
    actionsElement.setAttribute("role", "group");
    actionsElement.setAttribute("aria-label", "Update Package status");
  }

  for (const statusOption of JOB_STATUS_OPTIONS) {
    actionsElement.appendChild(
      createStatusButton({
        job,
        statusOption,
        mockVisibleCompletedJobIds,
        pendingMutationJobIds,
        store,
        render,
      })
    );
  }

  return actionsElement;
}

function createJobCardDetails(job) {
  const detailsElement = document.createElement("div");
  detailsElement.className = "job-card__details";

  const summaryElement = document.createElement("p");
  summaryElement.className = "job-card__description";
  summaryElement.textContent = job.summary || "No summary provided.";

  detailsElement.append(summaryElement);

  return detailsElement;
}

function createStatusButton({
  job,
  statusOption,
  mockVisibleCompletedJobIds,
  pendingMutationJobIds,
  store,
  render,
}) {
  const isActive = job.status === statusOption.value;
  const isPending = () => pendingMutationJobIds.has(job.id) || store.statusBlocked?.(job);
  const buttonElement = document.createElement("calcite-button");

  buttonElement.className = "job-status-button";
  buttonElement.dataset.jobFocus = `status:${statusOption.value}`;
  buttonElement.scale = "s";
  buttonElement.kind = isActive ? "brand" : "neutral";
  buttonElement.appearance = isActive ? "solid" : "outline";
  buttonElement.disabled = Boolean(isPending());
  buttonElement.textContent = statusOption.label;
  buttonElement.setAttribute("aria-pressed", String(isActive));

  installPointerFocusSuppression(buttonElement);

  if (isActive) {
    buttonElement.classList.add("job-status-button--active");
  }

  buttonElement.addEventListener("click", async () => {
    if (isPending()) {
      return;
    }

    pendingMutationJobIds.add(job.id);
    const wasVisible = mockVisibleCompletedJobIds.has(job.id);

    if (job.source !== "live" && isCompletedJobStatus(statusOption.value)) {
      mockVisibleCompletedJobIds.add(job.id);
    }

    const nextStatus = isActive ? JOB_STATUS.TODO : statusOption.value;
    const result = await store.updateJobStatus(job.id, nextStatus, job.jobStatus?.revision);

    pendingMutationJobIds.delete(job.id);
    if (!result.ok && !wasVisible) mockVisibleCompletedJobIds.delete(job.id);
    if (render() === false || result.stale) return;

    if (!result.ok) {
      showErrorNotice({
        title: "Package update failed",
        message: result.error.message,
      });

      return;
    }

    if (result.data.changed === false) return;
    showSuccessNotice({
      title: "Package status changed",
      message: isActive
        ? `${result.data.job.title} is open again.`
        : `${result.data.job.title} is now ${statusOption.label}.`,
    });

    if (Array.isArray(result.data.createdJobs) && result.data.createdJobs.length > 0) {
      showInfoNotice({
        title: "New Package queued",
        message:
          "The mock backend created new work. It will appear after refresh or when the Packages panel is reopened.",
      });
    }
  });

  return buttonElement;
}

function createLoadingState() {
  const containerElement = document.createElement("div");
  containerElement.className = "job-list__state job-list__state--loading";
  containerElement.setAttribute("role", "status");

  const titleElement = createStateTitle("Loading Packages...");
  const messageElement = createStateMessage("Loading the current Packages list.");

  containerElement.append(titleElement, messageElement);

  return containerElement;
}

function createErrorState({ title, message, isLoading = false, onRetry = null }) {
  const containerElement = document.createElement("div");
  containerElement.className = "job-list__state job-list__state--error";
  containerElement.setAttribute("role", "alert");

  const contentElement = document.createElement("div");
  contentElement.className = "job-list__state-content";
  contentElement.append(createStateTitle(title), createStateMessage(message));

  containerElement.append(contentElement);

  if (typeof onRetry !== "function") {
    return containerElement;
  }

  const actionsElement = document.createElement("div");
  actionsElement.className = "job-list__state-actions";

  const retryButton = document.createElement("calcite-button");
  retryButton.scale = "s";
  retryButton.dataset.jobFocus = "retry";
  retryButton.kind = "neutral";
  retryButton.appearance = "outline";
  retryButton.disabled = isLoading;
  retryButton.textContent = isLoading ? "Retrying..." : "Retry";
  retryButton.addEventListener("click", () => {
    onRetry();
  });

  actionsElement.append(retryButton);
  containerElement.append(actionsElement);

  return containerElement;
}

function createInlineErrorState({ title, message, isLoading, onRetry }) {
  const containerElement = document.createElement("div");
  containerElement.className = "job-list__inline-error";
  containerElement.setAttribute("role", "status");

  const contentElement = document.createElement("div");
  contentElement.className = "job-list__state-content";
  contentElement.append(createStateTitle(title), createStateMessage(message));

  const retryButton = document.createElement("calcite-button");
  retryButton.scale = "s";
  retryButton.dataset.jobFocus = "retry";
  retryButton.kind = "neutral";
  retryButton.appearance = "outline";
  retryButton.disabled = isLoading;
  retryButton.textContent = isLoading ? "Retrying..." : "Retry";
  retryButton.addEventListener("click", () => {
    onRetry?.();
  });

  containerElement.append(contentElement, retryButton);

  return containerElement;
}

function createStateTitle(text) {
  const titleElement = document.createElement("p");
  titleElement.className = "job-list__state-title";
  titleElement.textContent = text;

  return titleElement;
}

function createStateMessage(text) {
  const messageElement = document.createElement("p");
  messageElement.className = "job-list__state-message";
  messageElement.textContent = text;

  return messageElement;
}

function createLiveEmptyState(qc, listStatus) {
  const element = document.createElement("p");
  element.className = "job-list__state";
  const label = LIVE_STATUS_OPTIONS[qc ? "qc" : "compilation"].find(
    ([value]) => value === listStatus
  )[1];
  element.textContent =
    listStatus === "all"
      ? "No Packages match this Work Scope and its filters."
      : `No Packages match ${label}. Choose All to check other statuses in this scope.`;
  return element;
}

function createEmptyState({ hiddenCompletedCount, aoiFilter, jobFilters }) {
  const element = document.createElement("p");
  element.className = "job-list__state";

  if (aoiFilter && hasActiveJobFilters(jobFilters)) {
    element.textContent = "No related Packages match the active filters for this AOI.";
    return element;
  }

  if (hasActiveJobFilters(jobFilters)) {
    element.textContent = "No Packages match the active filters.";
    return element;
  }

  if (aoiFilter && hiddenCompletedCount > 0) {
    element.textContent =
      "Only completed related Packages were found. Use a status filter to show them.";
    return element;
  }

  if (aoiFilter) {
    element.textContent = "No related open Packages found for this AOI.";
    return element;
  }

  element.textContent =
    hiddenCompletedCount > 0
      ? "No open Packages found. Use a status filter to show completed entries."
      : "No Packages found.";

  return element;
}

function createJobsRefreshedEvent({ source, jobs } = {}) {
  return new CustomEvent("data-catalogue:jobs-refreshed", {
    bubbles: true,
    detail: {
      source: normalizeOptionalString(source) || "manual",
      jobs: cloneJobsForRefreshEvent(jobs),
    },
  });
}

function cloneJobsForRefreshEvent(jobs = []) {
  if (!Array.isArray(jobs)) {
    return [];
  }

  return jobs.map((job) => ({
    ...job,
    relatedAoiIds: Array.isArray(job.relatedAoiIds) ? [...job.relatedAoiIds] : [],
  }));
}

function createAoiFilterClearedEvent() {
  return new CustomEvent("data-catalogue:aoi-filter-cleared", {
    bubbles: true,
  });
}

function createJobSelectionClearedEvent() {
  return new CustomEvent("data-catalogue:job-selection-cleared", {
    bubbles: true,
  });
}

function createJobMapFocusRequestedEvent(job) {
  return new CustomEvent("data-catalogue:job-map-focus-requested", {
    bubbles: true,
    detail: {
      job: createJobMapFocusPayload(job),
    },
  });
}

function createJobMapFocusClearedEvent() {
  return new CustomEvent("data-catalogue:job-map-focus-cleared", {
    bubbles: true,
  });
}

function createJobMapFocusPayload(job = {}) {
  return {
    jobId: normalizeOptionalString(job.jobId ?? job.id),
    jobTitle: normalizeOptionalString(job.jobTitle ?? job.title) || "Selected Package",
    geometryType: normalizeOptionalString(job.geometryType ?? job.geometry?.type),
    priority: normalizeOptionalString(job.priority),
    relatedAoiIds: normalizeRelatedAoiIdsForEvent(job.relatedAoiIds),
  };
}

function normalizeRelatedAoiIdsForEvent(value) {
  if (!Array.isArray(value)) {
    return [];
  }

  return [...new Set(value.map(normalizeOptionalString).filter(Boolean))];
}

function createJobDetailsModeChangedEvent({ isDetailsMode, selectedJobId, openInformation } = {}) {
  return new CustomEvent("data-catalogue:job-details-mode-changed", {
    bubbles: true,
    detail: {
      isDetailsMode: Boolean(isDetailsMode),
      selectedJobId: normalizeOptionalString(selectedJobId),
      openInformation: Boolean(openInformation),
    },
  });
}

function normalizeAoiFilter(selectedAoi = {}) {
  return {
    aoiId: normalizeOptionalString(selectedAoi.aoiId ?? selectedAoi.id),
    aoiName: normalizeOptionalString(selectedAoi.aoiName ?? selectedAoi.name) || "Selected AOI",
  };
}

function normalizeSelectedJob(selectedJob = {}) {
  return {
    jobId: normalizeOptionalString(selectedJob.jobId ?? selectedJob.id),
  };
}

function focusJobDetails(rootElement, jobId) {
  window.requestAnimationFrame(() => {
    const detailsElement = [...rootElement.querySelectorAll("[data-job-details-id]")].find(
      (element) => element.dataset.jobDetailsId === jobId
    );

    if (!detailsElement) {
      return;
    }

    detailsElement.scrollIntoView({
      block: "nearest",
    });

    detailsElement.focus({
      preventScroll: true,
    });
  });
}

function toCssModifier(value) {
  return normalizeOptionalString(value).replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`);
}

function installPointerFocusSuppression(buttonElement) {
  buttonElement.addEventListener(
    "pointerdown",
    () => {
      buttonElement.classList.add("job-status-button--pointer-focus");
    },
    {
      passive: true,
    }
  );

  buttonElement.addEventListener("keydown", () => {
    buttonElement.classList.remove("job-status-button--pointer-focus");
  });

  buttonElement.addEventListener("click", () => {
    if (!buttonElement.classList.contains("job-status-button--pointer-focus")) {
      return;
    }

    window.requestAnimationFrame(() => {
      buttonElement.blur?.();
    });
  });

  buttonElement.addEventListener("blur", () => {
    buttonElement.classList.remove("job-status-button--pointer-focus");
  });
}

function normalizeOptionalString(value) {
  if (value === null || value === undefined) {
    return "";
  }

  return String(value).trim();
}

function formatDate(value) {
  if (!value) {
    return "-";
  }

  const date = new Date(/^\d{4}-\d{2}-\d{2}$/.test(value) ? `${value}T00:00:00` : value);

  if (Number.isNaN(date.getTime())) {
    return "-";
  }

  return DATE_FORMATTER.format(date);
}
