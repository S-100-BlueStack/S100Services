import { createArchivePackageService } from "../shared/api/archivePackageCreation.js";
import { createPackageGeometryReceipts } from "../features/map/packages/createPackageGeometryReceipts.js";
import { createCatalogueClient } from "../shared/api/catalogueClient.js";
import { createManualPackageService } from "../shared/api/manualPackageCreation.js";
import { createPackageCreatorPage } from "../features/packageCreator/createPackageCreatorPage.js";
import { createPackageCreatorMap } from "../features/map/packageCreator/createPackageCreatorMap.js";
import { createCatalogueService } from "../shared/api/catalogueService.js";
import { loadWorkspaceOverview } from "../shared/api/loadWorkspaceOverview.js";
import { createLiveJobServiceAdapter } from "../features/jobs/services/liveJobServiceAdapter.js";
import {
  countOutstandingJobsByWorkspace,
  filterJobsByPackageScope,
  isQcMode,
  filterJobsBySelectedStatus,
  projectPackageOverview,
  filterWorkspacesByPackageScope,
} from "../features/jobs/domain/packageScopeFilter.js";
import { createJobService } from "../features/jobs/services/jobService.js";
import { createPipelineVisibility } from "../features/map/workspaces/createPipelineVisibility.js";
import { createBasemapSettings } from "../features/map/basemaps/basemapSettings.js";
import { createBasemapSelector } from "../features/map/basemaps/createBasemapSelector.js";
import { createPreferencesSettings } from "../features/preferences/state/createPreferencesSettings.js";
import { createPreferencesPanel } from "../features/preferences/ui/createPreferencesPanel.js";
import { createWorkspaceJobColorSync } from "../features/map/workspaces/createWorkspaceJobColorSync.js";
import { createPackageAoiOverview } from "../features/map/packages/createPackageAoiOverview.js";
import { createAssignmentWorkflow } from "../features/assignmentPage/createAssignmentWorkflow.js";
import { createWorkflowNavigation } from "./ui/createWorkflowNavigation.js";
import { getApplicationBasePath, parseWorkflowPath } from "../shared/navigation/workflowRoutes.js";
import { createSelectedAoiStore } from "../features/aoi/state/selectedAoiStore.js";
import { createJobFilterStore } from "../features/jobs/state/jobFilterStore.js";
import { createJobStore, JOB_STORE_CHANGE_TYPE } from "../features/jobs/state/jobStore.js";
import { createSelectedJobStore } from "../features/jobs/state/selectedJobStore.js";
import { createMapController } from "../features/map/core/mapController.js";
import { createAoiMapFilterStore } from "../features/map/state/aoiMapFilterStore.js";
import { createJobClusterSettingsStore } from "../features/map/state/jobClusterSettingsStore.js";
import { showErrorNotice, showSuccessNotice } from "../features/notices/services/noticeService.js";
import { createNoticeRegion } from "../features/notices/ui/noticeContainer.js";
import { createThemeStore } from "../features/theme/state/themeStore.js";
import { getRuntimeConfig } from "../shared/config/runtimeConfig.js";
import { createStartupController } from "./startup/createStartupController.js";
import { createMainMapRefreshCoordinator } from "./coordination/createMainMapRefreshCoordinator.js";
import { createMapSyncCoordinator } from "./coordination/createMapSyncCoordinator.js";
import { createStartupLoader } from "../shared/ui/startupLoader.js";
import { createJobsOverlay } from "./ui/createJobsOverlay.js";
import { createJobsPanelActions } from "./ui/createJobsPanelActions.js";
import { createMapWorkspace } from "./ui/createMapWorkspace.js";
import { createNavbarController } from "./ui/createNavbarController.js";
import { applyAppBranding } from "./ui/appBranding.js";

import { localClockLabel } from "../shared/domain/historyPresentation.js";

export async function createApp(rootElement) {
  const runtimeConfig = getRuntimeConfig();
  const live = runtimeConfig.sourceMode === "live";
  const initialPath = globalThis.location?.pathname ?? "/";
  const initialRoute = parseWorkflowPath(initialPath, getApplicationBasePath(initialPath));
  const preferences = createPreferencesSettings();
  const themeStore = createThemeStore({ storage: preferences.themeStorage });
  let packageAoiOverview = null;
  const packageGeometryReceipts = createPackageGeometryReceipts();
  const unsubscribeGeometryDenial = packageGeometryReceipts.onDenied((id) => {
    packageAoiOverview?.revokeGeometryReceipt(id);
  });
  let mainMapActive = true;
  let currentWorkScope = {
    pipelineIds: [],
    workspaceKeys: null,
    showEmptyWorkspaces: false,
    mode: "compilation",
  };
  let scopeWorkspaces = [];
  let applyingWorkspaceCatalogue = false;
  const basemapSettings = createBasemapSettings({
    apiKey: runtimeConfig.arcgisBasemapApiKey,
    preferences,
    themeMode: themeStore.getSnapshot().themeMode,
    onUnavailable({ message }) {
      showErrorNotice({ title: "Basemap unavailable", message });
    },
  });
  const unsubscribeThemeBasemap = themeStore.subscribe(({ themeMode }) => {
    basemapSettings.setThemeMode(themeMode);
  });
  const catalogueClient = live
    ? createCatalogueClient({
        baseUrl: runtimeConfig.catalogueApiBaseUrl,
        credentials: runtimeConfig.catalogueApiCredentials,
      })
    : null;
  const catalogue = live ? createCatalogueService(catalogueClient) : null;
  let packageListRevision = 0;
  let pipelineVisibility = null;
  let hasLoadedJobCatalogue = false;
  const liveJobs = live
    ? createLiveJobServiceAdapter({
        catalogue,
        ensureWorkspaces: () => pipelineVisibility.ensureLoaded(),
        readWorkspaceCatalogue: (options) => loadWorkspaceOverview(catalogue, options),
      })
    : null;
  const selectedAoiStore = createSelectedAoiStore();
  const selectedJobStore = createSelectedJobStore();
  const jobFilterStore = createJobFilterStore();
  const jobStore = createJobStore(
    live
      ? {
          service: createJobService({ adapter: liveJobs }),
          coordinateLiveRefresh: true,
          onPackageHistoryInvalidated(id) {
            jobsPanel.invalidatePackageHistory(id);
            workflowNavigation.invalidatePackageHistory(id);
          },
        }
      : {}
  );
  const aoiMapFilterStore = createAoiMapFilterStore();
  const jobClusterSettingsStore = createJobClusterSettingsStore();
  const noticeRegion = createNoticeRegion();
  const startupLoader = createStartupLoader();
  const appEventAbortController = new AbortController();

  let isStartupComplete = false;
  let isSelectedJobMapScopeActive = false;
  let mapSyncCoordinator = null;

  const navbar = await createNavbarController({
    sourceMode: runtimeConfig.sourceMode,
    jobFilterStore,
    aoiMapFilterStore,
    jobClusterSettingsStore,
    themeStore,
    onTestNotice() {
      showSuccessNotice({
        title: "Notices ready",
        message: "User-facing notices can now be triggered from services.",
      });
    },
  });

  applyAppBranding({ navbarElement: navbar.element, config: runtimeConfig });

  const preferencesPanel = createPreferencesPanel({
    navbarElement: navbar.element,
    settings: preferences,
    themeStore,
    basemapSettings,
  });
  const jobsPanel = createJobsOverlay({
    sourceMode: runtimeConfig.sourceMode,
    jobFilterStore,
    jobStore,
    readPackageHistory: live ? catalogue.packageHistory : undefined,
    readPackageHistoryProfile: live ? catalogue.packageHistoryProfile : undefined,
    readCommentAvailability: live ? catalogue.bindingCommentAvailability : undefined,
    readBindingComments: live ? catalogue.bindingComments : undefined,
    onScopeChange(scope, { statusOnly = false } = {}) {
      const modeChanged = currentWorkScope.mode !== scope.mode;
      currentWorkScope = scope;
      if (statusOnly) {
        updateScopedPackageAois();
        mapController.refreshAoiPopupContent();
        return;
      }
      if (!modeChanged) mapController.clearWorkspaceHover();
      if (!applyingWorkspaceCatalogue) applyWorkScopeToMap();
      if (modeChanged) {
        workspace.setWorkMode(scope.mode);
        workspaceJobColorSync.setMode(scope.mode, jobStore.getSnapshot());
        mapController.refreshAoiPopupContent();
      }
    },
  });
  const lastUpdated = navbar.element.querySelector("#last-updated");
  let catalogueSequence = 0;
  const mainMapRefresh = live
    ? createMainMapRefreshCoordinator({
        refresh: () => jobsPanel.refreshJobs({ automatic: true }),
        canRefresh: () =>
          !jobStore.getSnapshot().isLoading &&
          !jobStore.hasPendingStatusUpdate() &&
          !packageAoiOverview?.isLoading() &&
          !mapController.isWorkspaceCoverageLoading(),
      })
    : null;
  if (live) {
    lastUpdated.title = "Last successful Packages catalogue read";
    mainMapRefresh.setActive(true);
  }

  const workspace = createMapWorkspace({
    live,
    packageInformationElement: jobsPanel.packageInformationElement,
  });
  if (live) {
    // The catalogue still loads Pipelines and Workspaces; only the redundant panel is hidden.
    workspace.pipelineAction.hidden = true;
    workspace.setPipelinesPanelOpen(false);
  }
  const basemapSelector = createBasemapSelector({
    container: workspace.basemapHost,
    settings: basemapSettings,
  });
  workspace.actionBar.prepend(navbar.jobsButton);
  navbar.jobsButton.hidden = false;

  const mapController = createMapController({
    container: workspace.mapViewElement,
    statusElement: workspace.mapStatusElement,
    runtimeConfig,
    catalogue,
    basemapSettings,
    onError(error) {
      showErrorNoticeAfterStartup({
        title: "Map could not be loaded",
        message: error.message,
      });
    },
    onWorkspaceCoverageError(message) {
      showErrorNoticeAfterStartup({ title: "Workspace geometry unavailable", message });
    },
    packageGeometryReceipts,
    onPackageGeometryReconciled(id, geometry) {
      packageAoiOverview?.reconcileGeometryReceipt(id, geometry.aoi);
    },
    onPackageGeometryError(message) {
      showErrorNoticeAfterStartup({ title: "Package geometry unavailable", message });
    },
    onJobLayerError(error) {
      showErrorNoticeAfterStartup({
        title: "Package geometry could not be loaded",
        message: error.message,
      });
    },
    onAoiLayerError(error) {
      showErrorNoticeAfterStartup({
        title: "AOIs could not be loaded",
        message: error.message,
      });
    },
    getJobs() {
      const { jobs } = jobStore.getSnapshot();
      return live ? filterJobsBySelectedStatus(jobs, currentWorkScope) : jobs;
    },
    onShowRelatedJobs(selectedAoi) {
      const normalizedSelectedAoi = selectedAoiStore.selectAoi(selectedAoi);

      if (!normalizedSelectedAoi.aoiId) {
        showErrorNotice({
          title: "AOI selection failed",
          message: "The selected AOI does not expose a usable identifier.",
        });

        return;
      }

      cancelPendingMapRestores();
      isSelectedJobMapScopeActive = false;
      selectedJobStore.clearSelection();
      jobsPanel.clearSelectedJob();
      mapController.clearJobHighlight();

      void mapController
        .applyAoiJobScope(normalizedSelectedAoi)
        .then((result) => {
          if (!result.ok) {
            showErrorNotice({
              title: "Related Packages could not be shown on the map",
              message: result.error.message,
            });
          }
        })
        .catch((error) => {
          showErrorNotice({
            title: "Related Packages could not be shown on the map",
            message: error.message,
          });
        });

      void mapController.highlightAoiById(normalizedSelectedAoi.aoiId).catch((error) => {
        mapController.clearAoiHighlight();

        showErrorNotice({
          title: "AOI highlight failed",
          message: error.message,
        });
      });

      jobsPanel.showJobsForAoi(normalizedSelectedAoi);
      setJobsPanelOpen(true);
    },
    onShowJobDetails(selectedJob) {
      if (
        isQcMode(currentWorkScope) &&
        !filterJobsByPackageScope(jobStore.getSnapshot().jobs, currentWorkScope).some(
          (job) => job.id === selectedJob?.jobId
        )
      )
        return;
      const normalizedSelectedJob = selectedJobStore.selectJob(selectedJob);

      if (!normalizedSelectedJob.jobId) {
        showErrorNotice({
          title: "Package selection failed",
          message: "The selected Package does not expose a usable identifier.",
        });

        return;
      }

      cancelPendingMapRestores();
      isSelectedJobMapScopeActive = false;
      selectedAoiStore.clearSelection();
      mapController.clearAoiJobScope();
      jobsPanel.showJobDetails(normalizedSelectedJob);
      setJobsPanelOpen(true);
      applySelectedJobMapHighlights(normalizedSelectedJob);
    },
  });

  const workspaceJobColorSync = live
    ? createWorkspaceJobColorSync({
        publishCounts: (counts, mode) => mapController.setWorkspaceJobCounts(counts, mode),
      })
    : null;

  workspace.panelHost.appendChild(jobsPanel.element);

  const jobsWorkflowHost = document.createElement("div");
  jobsWorkflowHost.className = "dc-jobs-workflow-host";
  startupLoader.element.classList.add("dc-workflow-startup");
  jobsWorkflowHost.append(workspace.element, startupLoader.element);

  const shellElement = document.createElement("div");
  shellElement.className = `data-catalogue-app${live ? " data-catalogue-app--live" : ""}`;
  blockShellForStartup(workspace.element);
  // Live Packages are available immediately, independently of map geometry loading.
  navbar.jobsButton.disabled = !live;
  navbar.filtersButton.disabled = true;
  shellElement.append(navbar.element, jobsWorkflowHost, noticeRegion);

  rootElement.replaceChildren(shellElement);
  function updateScopedPackageAois() {
    if (!live || !packageAoiOverview) return;
    const snapshot = jobStore.getSnapshot();
    // A Pipeline binding alone does not establish Workspace membership. Keep
    // the AOI overview consistent with the authoritative Workspace package lists.
    // Until a successful membership read, do not render Pipeline-only AOIs.
    const jobs = snapshot.lastSuccessfulLoadAt !== null ? snapshot.jobs : [];
    const { contexts, packageIds } = projectPackageOverview(jobs, currentWorkScope);
    packageAoiOverview.setQcContexts(isQcMode(currentWorkScope) ? contexts : null);
    packageAoiOverview.setVisiblePackageIds(packageIds);
  }

  function applyWorkScopeToMap({ reloadPackageAois = false, membershipChanged = false } = {}) {
    if (!live) return;
    const snapshot = jobStore.getSnapshot();
    // Until the first successful catalogue read, unknown counts must not
    // incorrectly classify all Workspaces as empty.
    const counts =
      snapshot.lastSuccessfulLoadAt !== null
        ? countOutstandingJobsByWorkspace(snapshot.jobs, currentWorkScope.mode)
        : null;
    mapController.setVisibleWorkspaces(
      filterWorkspacesByPackageScope(scopeWorkspaces, currentWorkScope, counts)
    );
    if (isQcMode(currentWorkScope)) {
      retireMissingMapSelection(filterJobsByPackageScope(snapshot.jobs, currentWorkScope));
    }
    updateScopedPackageAois();
    packageAoiOverview?.setPipelineIds(currentWorkScope.pipelineIds, {
      reload: reloadPackageAois,
      supersede: membershipChanged,
    });
  }

  function retireMissingMapSelection(jobs) {
    const selected = selectedJobStore.getSnapshot().selectedJob;
    if (!selected?.jobId || jobs.some((job) => job.id === selected.jobId)) return;
    cancelPendingMapRestores();
    isSelectedJobMapScopeActive = false;
    selectedJobStore.clearSelection();
    mapController.closeJobPopup(selected);
    mapController.clearJobHighlight();
    mapController.clearAoiHighlight();
    mapController.clearAoiJobScope();
  }

  const jobsPanelActions = createJobsPanelActions({
    isOpen: () => !jobsPanel.element.hidden,
    resetContext: resetJobsPanelContext,
    prepareOpen() {
      jobsPanel.clearAoiFilter();
      void jobsPanel.refreshJobs({ onPanelOpen: true });
    },
    prepareClose: () => jobsPanel.hideCompletedJobs(),
    setOpen: (isOpen) => setJobsPanelOpen(isOpen),
  });
  const workflowNavigation = createWorkflowNavigation({
    shellElement,
    jobsWorkflowHost,
    navbar,
    createPage: (options) =>
      createAssignmentWorkflow(runtimeConfig, catalogue, {
        ...options,
        basemapSettings,
        onMembershipInvalidated: live ? jobStore.invalidateMembership : undefined,
        onCommentsInvalidated: live ? jobsPanel.invalidateComments : undefined,
        onPackageMetadataInvalidated: live
          ? (item) => {
              liveJobs.invalidateMetadata(item);
              jobStore.invalidateMetadata(item);
              jobsPanel.invalidatePackageHistory(item.id);
            }
          : undefined,
        packageGeometryReceipts,
        onPackageGeometryReadback: live
          ? (id, geometry, { reconciled, spatialReadback } = {}) => {
              if (reconciled) {
                packageAoiOverview?.reconcileGeometryReceipt(id, geometry.aoi);
                return;
              }
              mapController.publishPackageGeometry(id, geometry);
              if (spatialReadback) {
                packageAoiOverview?.retainGeometryReceipt(id, geometry.aoi);
                liveJobs.invalidateGeometryMembership(id);
                jobStore.invalidateMembership();
              }
            }
          : undefined,
        onPackageGeometryInvalidated: live
          ? ({ id, receipt, current, aoiChanged, observedAoiChange }, geometry) => {
              jobsPanel.invalidatePackageHistory(id);
              if (geometry) mapController.publishPackageGeometry(id, geometry);
              if (aoiChanged) {
                liveJobs.invalidateGeometryMembership(id);
                const verifiedAoi =
                  receipt?.groups[0] ?? (observedAoiChange ? current?.groups[0] : null);
                if (verifiedAoi && !packageGeometryReceipts.capture(id)?.denied) {
                  packageAoiOverview?.retainGeometryReceipt(id, verifiedAoi);
                }
                jobStore.invalidateMembership();
              }
            }
          : undefined,
        getPackageListRevision: live ? () => packageListRevision : undefined,
      }),
    createCreator: live
      ? () =>
          createPackageCreatorPage({
            basemapSettings,
            service: createManualPackageService({ client: catalogueClient, catalogue }),
            archiveService: createArchivePackageService({ client: catalogueClient, catalogue }),
            readCategories: catalogue.categories,
            searchReferences: runtimeConfig.packageReferencesEnabled
              ? catalogue.packages
              : undefined,
            createMap: (options) =>
              createPackageCreatorMap({ ...options, runtimeConfig, catalogue, basemapSettings }),
            onCatalogueChange({ membership }) {
              packageListRevision++;
              if (membership) jobStore.invalidateMembership();
            },
          })
      : undefined,
    onNavigationError(error) {
      showErrorNotice({
        title: "Workflow could not be opened",
        message: error.message,
      });
    },
    onOpenJobs: jobsPanelActions.open,
    onReturnMainMap: live
      ? ({ openJobs }) => {
          mainMapActive = true;
          jobStore.resumeNavigation();
          const dirty = jobStore.hasPendingMembershipRefresh();
          mapController.setMainMapActive(true, { resumeCoverage: !dirty });
          const afterMetadata = jobStore.hasPendingMetadataRefresh();
          if (dirty || afterMetadata || jobStore.hasUnverifiedStatus() || catalogueSequence === 0) {
            void jobsPanel.refreshJobs({
              afterAssignment: dirty,
              afterMetadata: afterMetadata && hasLoadedJobCatalogue,
            });
          }
          jobsPanel.setMainMapActive(true, { openJobs });
          // A dirty publication will request fresh AOIs after its new membership read.
          packageAoiOverview?.setActive(true, { resume: !dirty });
          mainMapRefresh.setActive(true);
        }
      : undefined,
    onLeaveMainMap: live
      ? () => {
          mainMapActive = false;
          mainMapRefresh.setActive(false);
          packageAoiOverview?.setActive(false);
          mapController.setMainMapActive(false);
          jobsPanel.setMainMapActive(false);
          jobStore.cancelNavigationLoad();
          cancelPendingMapRestores();
        }
      : undefined,
    isJobsStartupComplete: () => live || isStartupComplete,
  });

  pipelineVisibility = live
    ? createPipelineVisibility({
        catalogue,
        container: workspace.pipelineContent,
        readOnly: true,
        autoLoad: !initialRoute.creator,
        loadCatalogue: ({ signal }) => loadWorkspaceOverview(catalogue, { signal }),
        onChange() {
          // Work Scope owns visibility; this panel is a read-only catalogue overview.
          applyWorkScopeToMap();
        },
        onWorkspacesLoaded(workspaces, groups, overview) {
          const wasLoaded = hasLoadedJobCatalogue;
          liveJobs.setWorkspaces(workspaces, { overview });
          hasLoadedJobCatalogue = true;
          // A pre-mutation startup response can still unblock the adapter. The
          // post-mutation Jobs generation owns catalogue publication in this case.
          if (jobStore.hasPendingMembershipRefresh()) return;
          const previousPipelines = JSON.stringify(currentWorkScope.pipelineIds);
          scopeWorkspaces = workspaces;
          jobsPanel.setPipelineCatalogue(groups);
          applyWorkScopeToMap();
          if (previousPipelines === JSON.stringify(currentWorkScope.pipelineIds)) {
            void packageAoiOverview?.refresh();
          }
          workspaceJobColorSync.setCatalogue(workspaces);
          void mapController.setWorkspaceCatalog(workspaces, {
            overview,
          });
          // Packages belong to every Workspace, regardless of which Pipelines are shown on the map.
          resetJobsPanelContext();
          // Only the first catalogue load can be joined by a pending Packages read.
          // Later catalogue reloads must supersede any read using older scopes.
          if (wasLoaded || !jobStore.getSnapshot().isLoading) {
            void jobStore.loadJobs({ clear: true });
          }
        },
      })
    : null;

  const startupController = createStartupController({
    startupLoader,
    mapController,
    jobStore,
  });
  mapSyncCoordinator = createMapSyncCoordinator({
    mapController,
    selectedAoiStore,
    selectedJobStore,
    showErrorNotice,
    getIsStartupComplete() {
      return isStartupComplete;
    },
    getIsSelectedJobMapScopeActive() {
      return isSelectedJobMapScopeActive;
    },
  });

  const unsubscribeMapJobFilters = jobFilterStore.subscribe((snapshot) => {
    mapController.applyJobFilters(snapshot.filters);
  });

  const unsubscribeMapJobClusterSettings = jobClusterSettingsStore.subscribe((snapshot) => {
    mapController.applyJobClusterSettings(snapshot.settings);
  });

  const unsubscribeMapAoiFilters = aoiMapFilterStore.subscribe((snapshot) => {
    mapController.applyAoiMapFilters(snapshot.filters);
  });

  let appliedWorkspaceReconciliation = 0;
  const unsubscribeJobStoreSync = jobStore.subscribe((snapshot, workspaceCatalogue) => {
    if (live) {
      const { sequence, type, membershipChanged, source } = snapshot.lastChange;
      if (
        sequence > catalogueSequence &&
        (type === JOB_STORE_CHANGE_TYPE.JOBS_LOADED ||
          type === JOB_STORE_CHANGE_TYPE.JOBS_LOAD_FAILED)
      ) {
        catalogueSequence = sequence;
        const catalogueFailed = type === JOB_STORE_CHANGE_TYPE.JOBS_LOAD_FAILED;
        const loadedAt = snapshot.lastSuccessfulLoadAt;
        const time = loadedAt === null ? "-" : localClockLabel(loadedAt);
        const failureLabel = loadedAt === null ? " (unavailable)" : " (stale)";
        lastUpdated.textContent = `Updated: ${time}${catalogueFailed ? failureLabel : ""}`;
        lastUpdated.title = catalogueFailed
          ? "Packages catalogue refresh failed. Showing the last successful read time, if available."
          : "Last successful Packages catalogue read";
        mainMapRefresh.catalogueSettled({ loadedAt: catalogueFailed ? null : loadedAt });
      }
      const scopedMembershipChanged =
        type === JOB_STORE_CHANGE_TYPE.WORKSPACE_RECONCILED &&
        sequence > appliedWorkspaceReconciliation &&
        membershipChanged;
      if (scopedMembershipChanged) appliedWorkspaceReconciliation = sequence;
      if (workspaceCatalogue) {
        hasLoadedJobCatalogue = true;
        // The store publishes the catalogue only with the successful, current Jobs
        // generation. Adopt it without invoking the startup callback or loading Jobs again.
        const groups = pipelineVisibility.replaceCatalogue(workspaceCatalogue);
        scopeWorkspaces = workspaceCatalogue.workspaces;
        applyingWorkspaceCatalogue = true;
        try {
          jobsPanel.setPipelineCatalogue(groups);
        } finally {
          applyingWorkspaceCatalogue = false;
        }
        workspaceJobColorSync.setCatalogue(scopeWorkspaces, { hasCurrentJobs: true });
        void mapController.setWorkspaceCatalog(scopeWorkspaces, {
          reuseUnchanged: true,
          overview: workspaceCatalogue.overview,
          automatic: source === "auto" || source === "metadata-return",
        });
      }
      if (workspaceCatalogue || scopedMembershipChanged) retireMissingMapSelection(snapshot.jobs);
      workspaceJobColorSync.onJobsChanged(snapshot);
      applyWorkScopeToMap({
        reloadPackageAois: Boolean(
          scopedMembershipChanged ||
          (workspaceCatalogue && (source !== "metadata-return" || membershipChanged))
        ),
        membershipChanged: Boolean(
          scopedMembershipChanged || (workspaceCatalogue && membershipChanged)
        ),
      });
    }
    mapController.refreshAoiPopupContent();
    if (!live) void mapSyncCoordinator.syncMapAfterJobStoreChange(snapshot);
  });

  if (live) {
    // Package Details is also opened from the list, not only from map popups.
    // Repeated details rerenders do not refetch geometry for an unchanged Package.
    let highlightedDetailsId = null;
    jobsPanel.element.addEventListener(
      "data-catalogue:job-details-mode-changed",
      (event) => {
        const selectedId = event.detail?.isDetailsMode ? event.detail.selectedJobId : null;
        // Store and scope renders can emit the same Details selection on every read.
        // Leave its independently loaded geometry under the existing selection/Retry lifecycle.
        if (selectedId === highlightedDetailsId && !event.detail?.openInformation) return;
        highlightedDetailsId = selectedId;
        const selectedJob = selectedId
          ? jobStore.getSnapshot().jobs.find((job) => job.id === selectedId)
          : null;
        if (!selectedJob) {
          mapController.clearJobHighlight();
          return;
        }
        void mapController.highlightJob(selectedJob).catch((error) => {
          showErrorNoticeAfterStartup({
            title: "Package geometry unavailable",
            message: error.message,
          });
        });
      },
      { signal: appEventAbortController.signal }
    );
  }

  jobsPanel.element.addEventListener(
    "data-catalogue:aoi-filter-cleared",
    () => {
      cancelPendingMapRestores();
      isSelectedJobMapScopeActive = false;
      selectedAoiStore.clearSelection();
      mapController.clearAoiHighlight();
      mapController.clearAoiJobScope();
    },
    {
      signal: appEventAbortController.signal,
    }
  );

  jobsPanel.element.addEventListener(
    "data-catalogue:job-selection-cleared",
    () => {
      cancelPendingMapRestores();
      isSelectedJobMapScopeActive = false;
      selectedJobStore.clearSelection();
      mapController.closeJobPopup();
      mapController.clearJobHighlight();
      mapController.clearAoiHighlight();
      mapController.clearAoiJobScope();
    },
    {
      signal: appEventAbortController.signal,
    }
  );

  jobsPanel.element.addEventListener(
    "data-catalogue:job-map-focus-requested",
    (event) => {
      const normalizedSelectedJob = selectedJobStore.selectJob(event.detail?.job);

      if (!normalizedSelectedJob.jobId) {
        showErrorNotice({
          title: "Package map focus failed",
          message: "The selected Package does not expose a usable identifier.",
        });

        return;
      }

      cancelPendingMapRestores();
      isSelectedJobMapScopeActive = true;
      selectedAoiStore.clearSelection();

      void mapController
        .applySelectedJobMapScope(normalizedSelectedJob)
        .then((result) => {
          if (!result.ok) {
            showErrorNotice({
              title: "Package map focus failed",
              message: result.error.message,
            });
          }
        })
        .catch((error) => {
          showErrorNotice({
            title: "Package map focus failed",
            message: error.message,
          });
        });

      applySelectedJobMapHighlights(normalizedSelectedJob);
    },
    {
      signal: appEventAbortController.signal,
    }
  );

  jobsPanel.element.addEventListener(
    "data-catalogue:job-map-focus-cleared",
    () => {
      cancelPendingMapRestores();
      isSelectedJobMapScopeActive = false;
      selectedAoiStore.clearSelection();
      selectedJobStore.clearSelection();
      mapController.closeJobPopup();
      mapController.clearJobHighlight();
      mapController.clearAoiHighlight();
      mapController.clearAoiJobScope();
    },
    {
      signal: appEventAbortController.signal,
    }
  );

  jobsPanel.element.addEventListener(
    "data-catalogue:jobs-refreshed",
    (event) => {
      if (live && !mainMapActive) return;
      if (live && event.detail?.source === "manual") mapController.refreshWorkspaceLock();
      if (live && ["auto", "metadata-return"].includes(event.detail?.source)) return;
      void mapSyncCoordinator.refreshMapAfterJobsRefresh({
        jobs: event.detail?.jobs,
        reconcileReceipt: live && event.detail?.source === "manual",
      });
    },
    {
      signal: appEventAbortController.signal,
    }
  );

  if (live && !initialRoute.assignment && !initialRoute.creator) {
    setJobsPanelOpen(true);
    // Initial list access joins the catalogue read; it does not wait for MapView startup.
    void jobsPanel.refreshJobs({ onPanelOpen: true });
  } else {
    setJobsPanelOpen(false);
  }

  function setJobsPanelOpen(isOpen) {
    setPanelOpen(jobsPanel.element, navbar.jobsButton, isOpen);
    navbar.jobsButton.active = isOpen;
    workspace.setJobsVisible(isOpen);
    jobsPanel.setPanelOpen(isOpen);
  }

  function resetJobsPanelContext() {
    cancelPendingMapRestores();
    isSelectedJobMapScopeActive = false;
    selectedAoiStore.clearSelection();
    selectedJobStore.clearSelection();
    jobsPanel.clearSelectedJob();
    mapController.clearJobHighlight();
    mapController.clearAoiHighlight();
    mapController.clearAoiJobScope();
  }

  if (!live) {
    workspace.pipelineAction.addEventListener("click", () => workspace.togglePipelinesPanel(), {
      signal: appEventAbortController.signal,
    });
  }

  navbar.jobsButton.addEventListener("click", () => jobsPanelActions.toggle(), {
    signal: appEventAbortController.signal,
  });

  jobsPanel.closeButton.addEventListener(
    "click",
    () => {
      cancelPendingMapRestores();
      isSelectedJobMapScopeActive = false;
      selectedAoiStore.clearSelection();
      selectedJobStore.clearSelection();
      jobsPanel.clearSelectedJob();
      mapController.closeJobPopup();
      mapController.clearJobHighlight();
      mapController.clearAoiHighlight();
      mapController.clearAoiJobScope();
      jobsPanel.hideCompletedJobs();
      setJobsPanelOpen(false);
    },
    {
      signal: appEventAbortController.signal,
    }
  );

  if (live) {
    // API list access must not depend on unverified geography or basemap availability.
    isStartupComplete = true;
    releaseShellAfterStartup(workspace.element);
    startupLoader.complete({ text: "Live catalogue list access ready." });
    workflowNavigation.syncJobsButtonState();
    navbar.filtersButton.disabled = false;
    void mapController.start({ requireAois: false, deferJobGeometry: true }).then((result) => {
      if (!result?.ok || appEventAbortController.signal.aborted) return;
      basemapSelector.setView(result.data.view);
      packageAoiOverview ??= createPackageAoiOverview({
        catalogue,
        onError(error) {
          showErrorNoticeAfterStartup({
            title: "Package AOIs unavailable",
            message: error.message,
          });
        },
      });
      packageAoiOverview.setActive(mainMapActive);
      packageAoiOverview.setPipelineIds(currentWorkScope.pipelineIds);
      updateScopedPackageAois();
      packageAoiOverview.setView(result.data.view);
    });
  } else
    void startupController.runStartup({
      onStartupBlocked() {
        isStartupComplete = false;
        blockShellForStartup(workspace.element);
        workflowNavigation.syncJobsButtonState();
        navbar.filtersButton.disabled = true;
      },
      onStartupComplete() {
        isStartupComplete = true;
        releaseShellAfterStartup(workspace.element);
        workflowNavigation.syncJobsButtonState();
        navbar.filtersButton.disabled = false;
        basemapSelector.setView(mapController.getView());
      },
    });

  function applySelectedJobMapHighlights(selectedJob) {
    void mapController.highlightJob(selectedJob).catch((error) => {
      showErrorNotice({
        title: "Package highlight failed",
        message: error.message,
      });
    });

    if (selectedJob.relatedAoiIds.length > 0) {
      void mapController.highlightRelatedAoisForJob(selectedJob).catch((error) => {
        mapController.clearAoiHighlight();

        showErrorNotice({
          title: "Related AOIs could not be highlighted",
          message: error.message,
        });
      });

      return;
    }

    mapController.clearAoiHighlight();
  }

  function cancelPendingMapRestores() {
    // User-driven context transitions should win over async refresh restore work.
    mapSyncCoordinator?.cancelPendingRefreshes?.();
  }

  function showErrorNoticeAfterStartup(options) {
    if (!isStartupComplete) {
      return;
    }

    showErrorNotice(options);
  }

  return {
    destroy() {
      unsubscribeGeometryDenial();
      mainMapRefresh?.destroy();
      packageAoiOverview?.destroy();
      pipelineVisibility?.destroy();
      basemapSelector.destroy();
      preferencesPanel.destroy();
      unsubscribeThemeBasemap();
      basemapSettings.destroy();
      preferences.destroy();
      jobStore.destroy();
      workflowNavigation.destroy();
      startupController.destroy();
      mapSyncCoordinator?.destroy?.();
      appEventAbortController.abort();
      unsubscribeMapJobFilters();
      unsubscribeMapJobClusterSettings();
      unsubscribeMapAoiFilters();
      unsubscribeJobStoreSync();
      navbar.destroy();
      themeStore.destroy();
      jobsPanel.destroy();
      mapController.destroy();
      noticeRegion.destroy?.();
      startupLoader.destroy();
      rootElement.replaceChildren();
    },
  };
}

function blockShellForStartup(shellElement) {
  shellElement.classList.add("data-catalogue-app--startup-blocked");
  shellElement.inert = true;
  shellElement.setAttribute("aria-hidden", "true");
}

function releaseShellAfterStartup(shellElement) {
  shellElement.classList.remove("data-catalogue-app--startup-blocked");
  shellElement.inert = false;
  shellElement.setAttribute("aria-hidden", "false");
}

function setPanelOpen(panelElement, triggerButton, isOpen) {
  if (!isOpen) {
    moveFocusOutOfPanel(panelElement, triggerButton);
  }

  panelElement.hidden = !isOpen;
  panelElement.inert = !isOpen;
  panelElement.setAttribute("aria-hidden", String(!isOpen));
  triggerButton.setAttribute("aria-expanded", String(isOpen));
}

function moveFocusOutOfPanel(panelElement, fallbackElement) {
  const activeElement = document.activeElement;

  if (!activeElement || !panelElement.contains(activeElement)) {
    return;
  }

  // Move focus before hiding the panel so browsers do not block aria-hidden on focused content.
  fallbackElement?.focus?.({
    preventScroll: true,
  });
}
