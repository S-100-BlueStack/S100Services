import {
  assignmentPath,
  getApplicationBasePath,
} from "../../../shared/navigation/workflowRoutes.js";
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
import { createPackageHistoryLoader } from "../services/createPackageHistoryLoader.js";
import { createJobsFocusRecovery } from "./createJobsFocusRecovery.js";
import { filterJobsByPackageScope, groupJobsByPackage } from "../domain/packageScopeFilter.js";

const DATE_FORMATTER = new Intl.DateTimeFormat("en-GB", {
  dateStyle: "medium",
});

const JOB_LIST_VIEW_MODE = Object.freeze({
  LIST: "list",
  DETAILS: "details",
});

export function createJobList({
  jobFilterStore,
  store = createJobStore(),
  sourceMode = "mock",
  scrollContainer,
  readPackageHistory,
  readPackageHistoryProfile,
} = {}) {
  const rootElement = document.createElement("div");
  rootElement.className = "job-list";
  rootElement.tabIndex = -1;
  const focusRecovery = createJobsFocusRecovery(rootElement);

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
  const visibleCompletedJobIds = new Set();
  const pendingMutationJobIds = new Set();
  const collapsedPackageIds = new Set();
  let historyView = null;
  let mainMapActive = true;
  let commentViewer = null;
  let currentRefresh = null;
  const history = createPackageHistoryLoader({
    read: readPackageHistory,
    readProfile: readPackageHistoryProfile,
    onChange(snapshot) {
      if (historyView?.packageId === snapshot.packageId) historyView.update(snapshot);
    },
  });

  function runJobsRefresh({ source = "manual", showSuccessNoticeOnSuccess = false } = {}) {
    const cancelOnLeave = sourceMode === "live" && source !== "panel-open";
    if (sourceMode !== "live") {
      return completeJobsRefresh(
        loadJobs(store, visibleCompletedJobIds, { showErrorNoticeOnFailure: false }),
        { source, showSuccessNoticeOnSuccess }
      );
    }

    if (
      source !== "auto" &&
      source !== "metadata-return" &&
      !currentState.isLoading &&
      !store.hasPendingMembershipRefresh?.()
    ) {
      visibleCompletedJobIds.clear();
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
    const hadAoiFilter = Boolean(aoiFilter);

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

    selectedJobId = normalizedJobId;
    viewMode = JOB_LIST_VIEW_MODE.DETAILS;
    openInformationOnRender = true;
    shouldNotifySelectionClearedOnBack = false;
    makeSelectedCompletedJobVisible(visibleCompletedJobIds, currentState.jobs, selectedJobId);
    render();
    focusJobDetails(rootElement, selectedJobId);
  };

  const render = () => {
    if (!alive) return false;
    rootElement.classList.toggle("job-list--details", viewMode === JOB_LIST_VIEW_MODE.DETAILS);

    const focusTarget = focusRecovery.capture();
    const scrollTop = scrollContainer?.scrollTop;
    const selectedJob =
      viewMode === JOB_LIST_VIEW_MODE.DETAILS ? getJobById(currentState.jobs, selectedJobId) : null;
    historyView = null;
    history.select(
      mainMapActive && selectedJob?.source === "live" && selectedJob.packageId
        ? selectedJob.packageId
        : null
    );
    historyView = renderJobList({
      rootElement,
      history,
      commentViewer,
      state: currentState,
      store,
      sourceMode,
      jobFilters,
      aoiFilter,
      packageScope,
      selectedJobId,
      viewMode,
      expandedJobIds,
      visibleCompletedJobIds,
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

    if (sourceMode === "live" && Number.isFinite(scrollTop)) {
      scrollContainer.scrollTop = scrollTop;
    }
    focusRecovery.restore(focusTarget);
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

  const unsubscribeJobs = store.subscribe((state, workspaceCatalogue) => {
    currentState = state;
    if (workspaceCatalogue && selectedJobId && !getJobById(state.jobs, selectedJobId)) {
      selectedJobId = "";
      viewMode = JOB_LIST_VIEW_MODE.LIST;
      shouldNotifySelectionClearedOnBack = false;
    }
    makeSelectedCompletedJobVisible(visibleCompletedJobIds, state.jobs, selectedJobId);
    removeInvisibleExpandedJobs(
      expandedJobIds,
      getFilteredScopedJobs(state.jobs, aoiFilter, jobFilters, packageScope),
      visibleCompletedJobIds,
      jobFilters
    );
    removeMissingVisibleCompletedJobs(visibleCompletedJobIds, state.jobs);
    render();
  });

  const unsubscribeFilters =
    jobFilterStore?.subscribe?.((snapshot) => {
      jobFilters = snapshot.filters;
      removeInvisibleExpandedJobs(
        expandedJobIds,
        getFilteredScopedJobs(currentState.jobs, aoiFilter, jobFilters, packageScope),
        visibleCompletedJobIds,
        jobFilters
      );
      render();
    }) ?? (() => {});

  return {
    element: rootElement,
    setMainMapActive(active) {
      if (mainMapActive === active) return;
      mainMapActive = active;
      if (!active) {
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
    setPackageScope(nextScope) {
      if (sourceMode !== "live" || !alive) return;
      const next = nextScope ?? { pipelineIds: [], workspaceKeys: null };
      if (JSON.stringify(next) === JSON.stringify(packageScope)) return;
      packageScope = next;
      removeInvisibleExpandedJobs(
        expandedJobIds,
        getFilteredScopedJobs(currentState.jobs, aoiFilter, jobFilters, packageScope),
        visibleCompletedJobIds,
        jobFilters
      );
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
      selectedJobId = "";
      viewMode = JOB_LIST_VIEW_MODE.LIST;
      shouldNotifySelectionClearedOnBack = false;
      aoiFilter = normalizeAoiFilter(selectedAoi);
      expandedJobIds.clear();

      if (currentState.jobs.length === 0 && !currentState.isLoading) {
        return sourceMode === "live"
          ? runJobsRefresh({ source: "selection" })
          : loadJobs(store, visibleCompletedJobIds);
      }

      render();

      return Promise.resolve({
        ok: true,
      });
    },
    async showJobDetails(selectedJob) {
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
          : loadJobs(store, visibleCompletedJobIds));

        if (sourceMode === "live" && (!alive || result.stale)) return result;
        makeSelectedCompletedJobVisible(visibleCompletedJobIds, currentState.jobs, selectedJobId);
        render();
        focusJobDetails(rootElement, selectedJobId);

        return result;
      }

      makeSelectedCompletedJobVisible(visibleCompletedJobIds, currentState.jobs, selectedJobId);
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
      visibleCompletedJobIds.clear();
      makeSelectedCompletedJobVisible(visibleCompletedJobIds, currentState.jobs, selectedJobId);
      removeInvisibleExpandedJobs(
        expandedJobIds,
        getFilteredScopedJobs(currentState.jobs, aoiFilter, jobFilters, packageScope),
        visibleCompletedJobIds,
        jobFilters
      );
      render();
    },
    destroy() {
      alive = false;
      history.destroy();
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
  visibleCompletedJobIds,
  { showErrorNoticeOnFailure = true, cancelOnLeave = false } = {}
) {
  visibleCompletedJobIds.clear();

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
  history,
  commentViewer,
  state,
  store,
  sourceMode,
  jobFilters,
  aoiFilter,
  packageScope,
  selectedJobId,
  viewMode,
  expandedJobIds,
  visibleCompletedJobIds,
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
      history,
      state,
      store,
      selectedJobId,
      visibleCompletedJobIds,
      pendingMutationJobIds,
      runJobsRefresh,
      render,
      showJobListFromDetails,
      requestJobMapFocus,
      clearJobMapFocus,
    });
  }

  const scopedJobs = getScopedJobs(state.jobs, aoiFilter, packageScope);
  const filteredScopedJobs = filterJobs(scopedJobs, jobFilters);
  const visibleJobs = getVisibleJobs(filteredScopedJobs, visibleCompletedJobIds, jobFilters);
  const hiddenCompletedCount = getHiddenCompletedCount(
    filteredScopedJobs,
    visibleCompletedJobIds,
    jobFilters
  );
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

  const toolbarElement = createListToolbar({
    visibleJobs,
    hiddenCompletedCount,
    expandedJobIds,
    sourceMode,
    render,
  });

  contentElements.push(toolbarElement);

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
    contentElements.push(createEmptyState({ hiddenCompletedCount, aoiFilter, jobFilters }));
    rootElement.replaceChildren(...contentElements);
    return;
  }

  const listElement = document.createElement("div");
  listElement.className = "job-list__items";

  const groups =
    sourceMode === "live"
      ? groupJobsByPackage(visibleJobs)
      : visibleJobs.map((job) => ({ key: job.id, jobs: [job] }));
  for (const group of groups) {
    if (sourceMode === "live" && group.jobs.length > 1) {
      listElement.appendChild(
        createPackageGroup({
          group,
          collapsedPackageIds,
          cardOptions: {
            commentViewer,
            selectedJobId,
            store,
            expandedJobIds,
            visibleCompletedJobIds,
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
        selectedJobId,
        store,
        expandedJobIds,
        visibleCompletedJobIds,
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
  history,
  state,
  store,
  selectedJobId,
  visibleCompletedJobIds,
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

  detailsElement.append(
    createJobDetailsStatusSection({
      job: selectedJob,
      store,
      visibleCompletedJobIds,
      pendingMutationJobIds,
      render,
    }),
    ...(selectedJob.source === "live" ? [] : [createJobDetailsSummary(selectedJob)]),
    createJobDetailsFactSection(selectedJob),
    ...(selectedJob.source === "live" ? [] : [createJobDetailsAoiSection(selectedJob)])
  );
  const historySection =
    selectedJob.source === "live" && history.getSnapshot().packageId
      ? createPackageHistory({
          snapshot: history.getSnapshot(),
          onRefresh: history.refresh,
          onLoadOlder: history.loadOlder,
          onRetry: history.retry,
        })
      : null;
  let historyScrollTop = 0;
  if (historySection) {
    // Reuse the existing contextual focus identity and restore scroll only for the
    // same Details selection when a store emission replaces the DOM.
    const previousDetails = [...rootElement.querySelectorAll("[data-job-details-id]")].find(
      (element) => element.dataset.jobDetailsId === selectedJob.id
    );
    const previousHistory = previousDetails
      ? [...previousDetails.querySelectorAll("[data-job-focus]")].find(
          (element) => element.dataset.jobFocus === "history"
        )
      : null;
    historyScrollTop = previousHistory?.scrollTop ?? 0;
    detailsElement.append(historySection.element);
  }

  contentElements.push(detailsElement);
  rootElement.replaceChildren(...contentElements);
  if (historySection) historySection.scrollElement.scrollTop = historyScrollTop;
  return historySection;
}

function createJobDetailsHeader({ job, requestJobMapFocus, clearJobMapFocus }) {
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
      factGridElement.append(createJobDetailFact("Created", formatDate(job.createdAt)));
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
  store,
  visibleCompletedJobIds,
  pendingMutationJobIds,
  render,
}) {
  const sectionElement = createJobDetailsSection(job.source === "live" ? null : "Update status");

  const hintElement = document.createElement("p");
  hintElement.className = "job-details__hint";
  hintElement.textContent =
    job.source === "live"
      ? "Temporary status · not saved to the API."
      : "Status changes are saved through the current Packages service.";

  const actionsElement = createStatusActions({
    job,
    visibleCompletedJobIds,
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
  return filterJobs(getScopedJobs(jobs, aoiFilter, packageScope), jobFilters);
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

function getVisibleJobs(jobs, visibleCompletedJobIds, jobFilters) {
  const revealCompletedJobs = shouldRevealCompletedJobsForFilters(jobFilters);

  return jobs.filter(
    (job) =>
      revealCompletedJobs || isActiveJobStatus(job.status) || visibleCompletedJobIds.has(job.id)
  );
}

function getHiddenCompletedCount(jobs, visibleCompletedJobIds, jobFilters) {
  if (shouldRevealCompletedJobsForFilters(jobFilters)) {
    return 0;
  }

  return jobs.filter(
    (job) => isCompletedJobStatus(job.status) && !visibleCompletedJobIds.has(job.id)
  ).length;
}

function getJobById(jobs, jobId) {
  const normalizedJobId = normalizeOptionalString(jobId);

  if (!normalizedJobId) {
    return null;
  }

  return jobs.find((job) => job.id === normalizedJobId) ?? null;
}

function makeSelectedCompletedJobVisible(visibleCompletedJobIds, jobs, selectedJobId) {
  if (!selectedJobId) {
    return;
  }

  const selectedJob = jobs.find((job) => job.id === selectedJobId);

  if (isCompletedJobStatus(selectedJob?.status)) {
    visibleCompletedJobIds.add(selectedJobId);
  }
}

function removeInvisibleExpandedJobs(expandedJobIds, jobs, visibleCompletedJobIds, jobFilters) {
  const visibleJobIds = new Set(
    getVisibleJobs(jobs, visibleCompletedJobIds, jobFilters).map((job) => job.id)
  );

  for (const jobId of expandedJobIds) {
    if (!visibleJobIds.has(jobId)) {
      expandedJobIds.delete(jobId);
    }
  }
}

function removeMissingVisibleCompletedJobs(visibleCompletedJobIds, jobs) {
  const jobIds = new Set(jobs.map((job) => job.id));

  for (const jobId of visibleCompletedJobIds) {
    if (!jobIds.has(jobId)) {
      visibleCompletedJobIds.delete(jobId);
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

function createListToolbar({
  visibleJobs,
  hiddenCompletedCount,
  expandedJobIds,
  sourceMode,
  render,
}) {
  const toolbarElement = document.createElement("div");
  toolbarElement.className = "job-list__toolbar";

  const countGroupElement = document.createElement("div");
  countGroupElement.className = "job-list__count-group";

  const countElement = document.createElement("p");
  countElement.className = "job-list__count";
  const packageCount =
    sourceMode === "live" ? groupJobsByPackage(visibleJobs).length : visibleJobs.length;
  countElement.textContent =
    sourceMode === "live" ? `${packageCount} Packages` : `${packageCount} visible Packages`;

  countGroupElement.append(countElement);
  if (hiddenCompletedCount > 0) {
    const hiddenCount = document.createElement("p");
    hiddenCount.className = "job-list__hidden-done-count";
    hiddenCount.textContent = `${hiddenCompletedCount} completed hidden`;
    countGroupElement.append(hiddenCount);
  }

  const toolbarActionsElement = document.createElement("div");
  toolbarActionsElement.className = "job-list__toolbar-actions";

  if (sourceMode !== "live") {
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
  }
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
  });
  return container;
}

function createJobCard({
  job,
  commentViewer,
  selectedJobId,
  store,
  expandedJobIds,
  visibleCompletedJobIds,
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
      isExpanded,
      expandedJobIds,
      visibleCompletedJobIds,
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
  isExpanded,
  expandedJobIds,
  visibleCompletedJobIds,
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
    createBadgeColumn(job, commentViewer)
  );

  const bottomRowElement = document.createElement("div");
  bottomRowElement.className = "job-card__bottom-row";
  if (job.source !== "live") bottomRowElement.append(createDateChips(job));
  bottomRowElement.append(
    createStatusActions({
      job,
      visibleCompletedJobIds,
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

function createBadgeColumn(job, commentViewer) {
  const badgeColumnElement = document.createElement("div");
  badgeColumnElement.className = "job-card__badge-column";
  badgeColumnElement.append(createPriorityBadge(job));
  if (job.source !== "live") badgeColumnElement.append(createAffectedAoiBadge(job));
  else if (job.packageId && job.pipelineId && commentViewer) {
    badgeColumnElement.append(commentViewer.createButton(job));
  }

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

function createStatusActions({
  job,
  visibleCompletedJobIds,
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
        visibleCompletedJobIds,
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
  visibleCompletedJobIds,
  pendingMutationJobIds,
  store,
  render,
}) {
  const isActive = job.status === statusOption.value;
  const isPending = pendingMutationJobIds.has(job.id);
  const buttonElement = document.createElement("calcite-button");

  buttonElement.className = "job-status-button";
  buttonElement.dataset.jobFocus = `status:${statusOption.value}`;
  buttonElement.scale = "s";
  buttonElement.kind = isActive ? "brand" : "neutral";
  buttonElement.appearance = isActive ? "solid" : "outline";
  buttonElement.disabled = isPending;
  buttonElement.textContent = statusOption.label;
  buttonElement.setAttribute("aria-pressed", String(isActive));

  installPointerFocusSuppression(buttonElement);

  if (isActive) {
    buttonElement.classList.add("job-status-button--active");
  }

  buttonElement.addEventListener("click", async () => {
    if (pendingMutationJobIds.has(job.id)) {
      return;
    }

    pendingMutationJobIds.add(job.id);
    const wasVisible = visibleCompletedJobIds.has(job.id);

    if (isCompletedJobStatus(statusOption.value)) {
      visibleCompletedJobIds.add(job.id);
    }

    const nextStatus = isActive ? JOB_STATUS.TODO : statusOption.value;
    const result = await store.updateJobStatus(job.id, nextStatus);

    pendingMutationJobIds.delete(job.id);
    if (render() === false) return;

    if (result.stale) return;
    if (!result.ok) {
      if (!wasVisible) visibleCompletedJobIds.delete(job.id);

      showErrorNotice({
        title: "Package update failed",
        message: result.error.message,
      });

      return;
    }

    showSuccessNotice({
      title: job.source === "live" ? "Temporary Package status changed" : "Package status changed",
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

  const date = new Date(value);

  if (Number.isNaN(date.getTime())) {
    return "-";
  }

  return DATE_FORMATTER.format(date);
}
