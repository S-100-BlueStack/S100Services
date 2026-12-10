import {
  createWorkspaceGeometrySource,
  hasSameWorkspaceOverviewGeometry,
  matchingWorkspaceOverviewGeometryKeys,
} from "../workspaces/createWorkspaceGeometrySource.js";
import { createPackageGeometrySource } from "../packages/createPackageGeometrySource.js";
import { createPackageGraphics } from "../packages/createPackageGraphics.js";
import { createPackageGeometryReceipts } from "../packages/createPackageGeometryReceipts.js";
import {
  createPackageGeometryOverlay,
  packageGeometryMessage,
} from "../packages/createPackageGeometryOverlay.js";
import { createWorkspaceLockController } from "../workspaces/createWorkspaceLockController.js";
import { createWorkspaceGraphics } from "../workspaces/createWorkspaceGraphics.js";
import { createWorkspaceCoverageStatus } from "../workspaces/createWorkspaceCoverageStatus.js";
import { createWorkspaceOverlay } from "../workspaces/createWorkspaceOverlay.js";
import { normalizeError } from "../../../shared/errors/normalizeError.js";
import { validateAoiFeatureLayer } from "../../aoi/services/aoiService.js";
import * as defaultRelationService from "../../relations/services/relationService.js";
import { hasActiveAoiMapFilters } from "../domain/aoiMapFilters.js";
import { applyAoiLayerFilters } from "../filters/applyAoiLayerFilters.js";
import { applyJobLayerFilters } from "../filters/applyJobLayerFilters.js";
import { applyAoiJobSummaryRenderer } from "../layers/applyAoiRenderer.js";
import { createAoiHighlightController } from "../layers/aoiHighlight.js";
import { applyJobLayerData } from "../layers/applyJobLayerData.js";
import { createJobLayerUpdateQueue } from "../layers/createJobLayerUpdateQueue.js";
import { applyJobPointClustering } from "../layers/jobClustering.js";
import { createJobHighlightController } from "../layers/jobHighlight.js";
import { createMapHoverController } from "../layers/mapHover.js";
import { registerAoiPopupActions } from "../popups/aoiPopupActions.js";
import { configureAoiJobSummaryPopupContent } from "../popups/aoiPopupContent.js";
import { registerJobPopupActions } from "../popups/jobPopupActions.js";
import { createMapView } from "./createMapView.js";
import { closePopupIfAggregate, closePopupIfJob } from "./mapPopupState.js";
import { refreshAoiLayerPopupTemplate } from "../layers/createAoiLayer.js";

const MAP_STATUS = Object.freeze({
  LOADING: "loading",
  READY: "ready",
  WARNING: "warning",
  ERROR: "error",
});

export function createMapController({
  container,
  statusElement,
  runtimeConfig,
  catalogue,
  basemapSettings,
  onError,
  onAoiLayerError,
  onJobLayerError,
  onWorkspaceCoverageError,
  onPackageGeometryError,
  onPackageGeometryReconciled,
  packageGeometryReceipts = createPackageGeometryReceipts(),
  onShowRelatedJobs,
  onShowJobDetails,
  relationService = defaultRelationService,
  getJobs,
} = {}) {
  let mapResult = null;
  let workspaceOverlay = null;
  let automaticCoverage = false;
  let resumeCoverageOnReturn = false;
  let workspaceRenderer = null;
  let mainMapActive = true;
  const workspaceLock =
    runtimeConfig?.sourceMode === "live" && catalogue?.workspaceLocks
      ? createWorkspaceLockController({ service: catalogue.workspaceLocks })
      : null;
  let packageOverlay = null;
  let packageRenderErrorHandle = null;
  let packageRenderRecoveredHandle = null;
  let packageRenderingError = "";
  let lastPackageError = "";
  let selectedPackageId = null;
  let visibleWorkspaces = [];
  let workspaceCatalog = [];
  let workspaceOverview = null;
  let openJobCounts = null;
  let workMode = "compilation";
  let catalogOptions = { autoFocus: false };
  let workspaceCoverageStatus = null;
  let isDestroyed = false;
  let removeAoiPopupActions = () => {};
  let removeJobPopupActions = () => {};
  let aoiPopupContentController = createNoopAoiPopupContentController();
  let jobHighlightController = null;
  let aoiHighlightController = null;
  let mapHoverController = null;
  let jobLayerUpdateQueue = null;
  let currentJobFilters = null;
  let currentAoiMapFilters = null;
  let currentJobClusterSettings = null;
  let currentScopedJobIds = null;
  let lastAoiReadinessResult = null;
  let aoiRendererRequestId = 0;
  let aoiMapFilterRequestId = 0;
  let jobClusterRequestId = 0;
  let aoiJobScopeRequestId = 0;
  let mapStartRequestId = 0;

  async function start({
    jobs,
    requireAois = false,
    requireJobGeometry = false,
    deferJobGeometry = false,
    suppressStatus = false,
  } = {}) {
    if (isDestroyed) {
      return {
        ok: false,
        error: null,
      };
    }

    const startRequestId = mapStartRequestId + 1;
    mapStartRequestId = startRequestId;

    resetMapRuntimeState();

    if (suppressStatus) {
      hideStatus();
    } else {
      setStatus({
        status: MAP_STATUS.LOADING,
        title: "Loading map...",
        message: "Preparing the ArcGIS workspace.",
      });
    }

    try {
      mapResult = createMapView({
        container,
        runtimeConfig,
        basemapSettings,
      });

      await mapResult.view.when();

      if (isDestroyed || startRequestId !== mapStartRequestId) {
        return {
          ok: false,
          error: null,
        };
      }

      if (runtimeConfig?.sourceMode === "live") {
        workspaceCoverageStatus = createWorkspaceCoverageStatus({
          view: mapResult.view,
          layerId: "data-catalogue-jobs-workspace",
          onStatus: setStatus,
          onCoverageError: onWorkspaceCoverageError,
        });
        workspaceRenderer = createWorkspaceGraphics({
          map: mapResult.map,
          view: mapResult.view,
          id: "data-catalogue-jobs-workspace",
          colorByOpenJobs: true,
          lock: workspaceLock,
          mainMapActive,
        });
        workspaceOverlay = createWorkspaceOverlay({
          source: createWorkspaceGeometrySource({
            catalogue,
            getOverview: () => workspaceOverview,
          }),
          renderer: workspaceRenderer,
          onStatus: workspaceCoverageStatus.onOverlayStatus,
        });
        packageRenderErrorHandle = mapResult.view.on("layerview-create-error", ({ layer }) => {
          if (layer?.id !== "data-catalogue-selected-package") return;
          packageRenderingError = "Selected Package geometry could not be rendered on the map.";
          reportPackageGeometryError(packageRenderingError);
        });
        packageRenderRecoveredHandle = mapResult.view.on("layerview-create", ({ layer }) => {
          if (layer?.id !== "data-catalogue-selected-package") return;
          packageRenderingError = "";
          reportPackageGeometryError("");
        });
        packageOverlay = createPackageGeometryOverlay({
          source: createPackageGeometrySource({ catalogue }),
          receipts: packageGeometryReceipts,
          onReceiptReconciled(id, _receipt, current) {
            onPackageGeometryReconciled?.(id, current);
          },
          renderer: createPackageGraphics({
            map: mapResult.map,
            view: mapResult.view,
            id: "data-catalogue-selected-package",
          }),
          onStatus(state) {
            reportPackageGeometryError(
              packageRenderingError ||
                (state.status === "error" ? packageGeometryMessage(state) : "")
            );
          },
        });
        if (selectedPackageId) {
          void packageOverlay.setPackage(selectedPackageId, { autoFocus: true });
        }
        workspaceOverlay.setOpenJobCounts(openJobCounts, workMode);
        workspaceOverlay.setVisibleWorkspaces(visibleWorkspaces);
        if (mainMapActive || !automaticCoverage) {
          void workspaceOverlay.setContext(
            { id: "workspace-catalog", workspaces: workspaceCatalog },
            catalogOptions
          );
        } else {
          resumeCoverageOnReturn = true;
        }
        return { ok: true, data: mapResult };
      }

      const jobLayers = mapResult.layers?.jobLayers;

      if (jobLayers) {
        jobLayerUpdateQueue = createJobLayerUpdateQueue({
          writeSnapshot({ jobs: snapshot, shouldApply }) {
            return applyJobLayerData({ jobLayers, jobs: snapshot, shouldApply });
          },
        });
      }

      const aoiReadinessResult = await validateCurrentAoiLayer();

      if (isDestroyed || startRequestId !== mapStartRequestId) {
        return {
          ok: false,
          error: null,
        };
      }

      lastAoiReadinessResult = aoiReadinessResult;

      if (!aoiReadinessResult.ok) {
        disableAoiLayerAfterLoadFailure();
        onAoiLayerError?.(aoiReadinessResult.error);

        if (requireAois) {
          throw aoiReadinessResult.error;
        }
      } else {
        refreshLoadedAoiPopupTemplate(aoiReadinessResult);

        if (requireAois) {
          assertRequiredAoiReadiness(aoiReadinessResult);
        }
      }

      if (requireJobGeometry) {
        await applyRequiredJobGeometry({
          jobs,
        });
      }

      if (isDestroyed || startRequestId !== mapStartRequestId) {
        return {
          ok: false,
          error: null,
        };
      }

      jobHighlightController = createJobHighlightController({
        view: mapResult.view,
        jobLayers: mapResult.layers.jobLayers,
      });
      aoiHighlightController = createAoiHighlightController({
        view: mapResult.view,
        aoiLayer: mapResult.layers.aoiLayer,
      });
      mapHoverController = createMapHoverController({
        view: mapResult.view,
        aoiLayer: mapResult.layers.aoiLayer,
        jobLayers: mapResult.layers.jobLayers,
      });

      configureMapPopupContent();
      registerMapInteractionHandlers();
      applyCurrentJobClusterSettingsWithoutBlocking();
      applyCurrentJobFilters();
      applyCurrentAoiMapFiltersWithoutBlocking();
      applyCurrentAoiRendererWithoutBlockingMapReady();

      if (!requireJobGeometry && !deferJobGeometry) {
        applyJobGeometryWithoutBlockingMapReady();
      }

      if (suppressStatus) {
        hideStatus();
      } else {
        setReadyStatus(aoiReadinessResult);
      }

      return {
        ok: true,
        data: mapResult,
      };
    } catch (error) {
      if (isDestroyed || startRequestId !== mapStartRequestId) {
        return {
          ok: false,
          error: null,
        };
      }

      const normalizedError = normalizeError(error, "Map could not be loaded.");

      if (suppressStatus) {
        hideStatus();
      } else {
        setStatus({
          status: MAP_STATUS.ERROR,
          title: "Map could not be loaded",
          message: normalizedError.message,
        });
      }
      onError?.(normalizedError);

      return {
        ok: false,
        error: normalizedError,
      };
    }
  }

  function reportPackageGeometryError(message) {
    if (!message) {
      lastPackageError = "";
      return;
    }
    if (lastPackageError !== message) {
      lastPackageError = message;
      onPackageGeometryError?.(message);
    }
  }

  function setWorkspaceCatalog(
    workspaces,
    { overview = null, reuseUnchanged = false, automatic = false } = {}
  ) {
    workspaceRenderer?.clearHover();
    const status = workspaceOverlay?.getStatus();
    const retainKeys = reuseUnchanged
      ? matchingWorkspaceOverviewGeometryKeys(workspaceOverview, overview)
      : null;
    const sameGeometry =
      reuseUnchanged && hasSameWorkspaceOverviewGeometry(workspaceOverview, overview);
    const reuseGeometry = sameGeometry && (status === "ready" || status === "empty");
    const alreadyLoading = sameGeometry && status === "loading";
    workspaceCatalog = [...workspaces];
    // The map needs only coverage, so it does not retain membership pages.
    workspaceOverview = overview
      ? new Map(
          [...overview].map(([key, { workspace, esriJSON }]) => [key, { workspace, esriJSON }])
        )
      : null;
    // Keep identical healthy graphics (and their popup) through membership-only refreshes.
    catalogOptions = { autoFocus: false, reload: !reuseGeometry, retainKeys };
    if (alreadyLoading) return;
    automaticCoverage = automatic;
    resumeCoverageOnReturn = false;
    return workspaceOverlay?.setContext(
      { id: "workspace-catalog", workspaces: workspaceCatalog },
      catalogOptions
    );
  }

  function setVisibleWorkspaces(workspaces) {
    // Map visibility is presentation state, never a reason to refetch or recreate geometry.
    visibleWorkspaces = [...workspaces];
    workspaceOverlay?.setVisibleWorkspaces(visibleWorkspaces);
  }

  function selectWorkspace(workspace) {
    setVisibleWorkspaces(workspace ? [workspace] : []);
  }

  function setWorkspaceJobCounts(counts, mode = "compilation") {
    openJobCounts = counts;
    workMode = mode;
    workspaceOverlay?.setOpenJobCounts(counts, mode);
  }

  function focusWorkspace() {
    return workspaceOverlay?.focus();
  }

  function destroy() {
    isDestroyed = true;
    selectedPackageId = null;
    mapStartRequestId += 1;
    resetMapRuntimeState();
  }

  function resetMapRuntimeState() {
    jobLayerUpdateQueue?.dispose();
    jobLayerUpdateQueue = null;
    aoiRendererRequestId += 1;
    aoiMapFilterRequestId += 1;
    jobClusterRequestId += 1;
    aoiJobScopeRequestId += 1;

    removeAoiPopupActions();
    removeJobPopupActions();
    aoiPopupContentController.destroy();
    removeAoiPopupActions = () => {};
    removeJobPopupActions = () => {};
    aoiPopupContentController = createNoopAoiPopupContentController();

    mapHoverController?.destroy();
    jobHighlightController?.destroy();
    aoiHighlightController?.destroy();

    mapHoverController = null;
    jobHighlightController = null;
    aoiHighlightController = null;
    lastAoiReadinessResult = null;

    workspaceCoverageStatus?.remove();
    workspaceCoverageStatus = null;
    workspaceOverlay?.destroy();
    workspaceOverlay = null;
    automaticCoverage = false;
    resumeCoverageOnReturn = false;
    workspaceRenderer = null;
    packageOverlay?.destroy();
    packageOverlay = null;
    packageRenderErrorHandle?.remove();
    packageRenderRecoveredHandle?.remove();
    packageRenderErrorHandle = null;
    packageRenderRecoveredHandle = null;
    packageRenderingError = "";
    lastPackageError = "";
    mapResult?.detachBasemap?.();
    mapResult?.view?.destroy();
    mapResult = null;
  }

  function getView() {
    return mapResult?.view ?? null;
  }

  function getMap() {
    return mapResult?.map ?? null;
  }

  function publishPackageGeometry(id, receipt) {
    if (isDestroyed || !id || !receipt) return;
    packageGeometryReceipts.remember(id, receipt);
    if (id === selectedPackageId) void packageOverlay?.setPackage(id, { receipt });
  }

  function highlightJob(selectedJob, { reconcileReceipt = false } = {}) {
    if (runtimeConfig?.sourceMode === "live") {
      const nextId = normalizeOptionalString(selectedJob?.packageId);
      if (nextId === selectedPackageId) {
        if (!nextId || !packageOverlay) return Promise.resolve();
        const { status } = packageOverlay.getState();
        const evidence = packageGeometryReceipts.capture(nextId);
        const retry = status === "error" && (reconcileReceipt || !evidence?.denied);
        const verifyReceipt = reconcileReceipt && evidence?.receipt && status !== "loading";
        // Cross-map denial clears graphics without causing a same-selection
        // rerender to start a new read. Manual refresh and reselection still can.
        return retry || verifyReceipt
          ? packageOverlay.setPackage(nextId, { reload: true })
          : Promise.resolve();
      }
      selectedPackageId = nextId;
      return (
        packageOverlay?.setPackage(nextId, { autoFocus: Boolean(nextId) }) ?? Promise.resolve()
      );
    }
    return clearHoverAfterSelection(
      jobHighlightController?.highlightJob(selectedJob) ?? Promise.resolve()
    );
  }

  function clearJobHighlight() {
    if (runtimeConfig?.sourceMode === "live") {
      selectedPackageId = null;
      void packageOverlay?.setPackage(null);
    }
    jobHighlightController?.clearHighlight();
  }

  function highlightRelatedAoisForJob(selectedJob = {}) {
    return (
      aoiHighlightController?.highlightAoisByIds(selectedJob.relatedAoiIds) ?? Promise.resolve()
    );
  }

  function highlightAoiById(aoiId) {
    const normalizedAoiId = normalizeOptionalString(aoiId);

    if (!normalizedAoiId) {
      mapHoverController?.clearHover();
      clearAoiHighlight();

      return Promise.resolve();
    }

    return clearHoverAfterSelection(
      aoiHighlightController?.highlightAoisByIds([normalizedAoiId]) ?? Promise.resolve()
    );
  }

  function clearAoiHighlight() {
    aoiHighlightController?.clearHighlight();
  }

  async function applyAoiJobScope(selectedAoi = {}) {
    const normalizedAoiId = normalizeOptionalString(selectedAoi.aoiId ?? selectedAoi.id);
    const scopeRequestId = aoiJobScopeRequestId + 1;
    aoiJobScopeRequestId = scopeRequestId;

    if (!normalizedAoiId) {
      clearAoiJobScope();

      return {
        ok: true,
        data: {
          jobIds: [],
        },
      };
    }

    if (!relationService?.loadJobIdsForAoi) {
      currentScopedJobIds = [];
      applyCurrentJobFilters();

      throw new Error("Relation service is not available.");
    }

    const result = await relationService.loadJobIdsForAoi({
      aoiId: normalizedAoiId,
    });

    if (isDestroyed || scopeRequestId !== aoiJobScopeRequestId) {
      return result;
    }

    if (!result.ok) {
      // Avoid leaving a previous AOI scope active when the new scope cannot be resolved.
      currentScopedJobIds = [];
      applyCurrentJobFilters();

      return result;
    }

    currentScopedJobIds = normalizeJobIds(result.data.jobIds);
    applyCurrentJobFilters();

    return {
      ...result,
      data: {
        ...result.data,
        jobIds: [...currentScopedJobIds],
      },
    };
  }

  function clearAoiJobScope() {
    aoiJobScopeRequestId += 1;
    currentScopedJobIds = null;
    applyCurrentJobFilters();
  }

  async function applySelectedJobMapScope(selectedJob = {}) {
    const normalizedJobId = normalizeOptionalString(selectedJob.jobId ?? selectedJob.id);

    aoiJobScopeRequestId += 1;

    if (!normalizedJobId) {
      currentScopedJobIds = [];
      applyCurrentJobFilters();

      return {
        ok: true,
        data: {
          jobIds: [],
        },
      };
    }

    currentScopedJobIds = [normalizedJobId];
    applyCurrentJobFilters();

    return {
      ok: true,
      data: {
        jobIds: [normalizedJobId],
      },
    };
  }

  async function refreshJobData({ jobs } = {}) {
    // Live Package AOIs are independent GraphicsLayer overlays, never mock Package features.
    if (runtimeConfig?.sourceMode === "live" || !jobLayerUpdateQueue) {
      return {
        ok: true,
        data: {
          pointCount: 0,
          polygonCount: 0,
        },
      };
    }

    mapHoverController?.clearHover();
    closeOpenAggregatePopup();

    try {
      const queue = jobLayerUpdateQueue;
      const result = await queue.request({ jobs });

      if (isDestroyed || jobLayerUpdateQueue !== queue || result.meta?.superseded || !result.ok) {
        return result;
      }

      applyCurrentJobFilters();
      applyCurrentJobClusterSettingsWithoutBlocking();
      applyCurrentAoiMapFiltersWithoutBlocking();
      applyCurrentAoiRendererWithoutBlockingMapReady();
      refreshAoiPopupContentWithoutBlocking();

      return result;
    } catch (error) {
      return {
        ok: false,
        error: normalizeError(error, "Package map data could not be refreshed."),
      };
    }
  }

  function applyJobClusterSettings(settings) {
    currentJobClusterSettings = settings;

    applyCurrentJobClusterSettingsWithoutBlocking();
  }

  function applyCurrentJobClusterSettingsWithoutBlocking() {
    if (!mapResult?.layers?.jobLayers) {
      return;
    }

    closeOpenAggregatePopup();

    const clusterRequestId = jobClusterRequestId + 1;
    jobClusterRequestId = clusterRequestId;

    void applyJobPointClustering({
      jobLayers: mapResult.layers.jobLayers,
      settings: currentJobClusterSettings,
      view: mapResult.view,
      onShowJobDetails,
      shouldApply() {
        return !isDestroyed && clusterRequestId === jobClusterRequestId;
      },
    }).catch(() => {
      if (!isDestroyed && clusterRequestId === jobClusterRequestId) {
        void applyJobPointClustering({
          jobLayers: mapResult.layers.jobLayers,
          settings: {
            ...currentJobClusterSettings,
            style: "count",
          },
          view: mapResult.view,
          onShowJobDetails,
        });
      }
    });
  }

  function applyJobFilters(filters) {
    currentJobFilters = filters;

    applyCurrentJobFilters();
    applyCurrentAoiMapFiltersWithoutBlocking();
    applyCurrentAoiRendererWithoutBlockingMapReady();
    refreshAoiPopupContentWithoutBlocking();
  }

  function applyAoiMapFilters(filters) {
    currentAoiMapFilters = filters;

    applyCurrentAoiMapFiltersWithoutBlocking();
  }

  function applyCurrentJobFilters() {
    if (!mapResult?.layers?.jobLayers) {
      return;
    }

    closeOpenAggregatePopup();

    applyJobLayerFilters({
      jobLayers: mapResult.layers.jobLayers,
      filters: currentJobFilters,
      scopedJobIds: currentScopedJobIds,
    });
  }

  function applyCurrentAoiMapFiltersWithoutBlocking() {
    const aoiLayer = mapResult?.layers?.aoiLayer;

    if (!aoiLayer) {
      return;
    }

    const filterRequestId = aoiMapFilterRequestId + 1;
    aoiMapFilterRequestId = filterRequestId;

    void applyAoiLayerFilters({
      aoiLayer,
      filters: currentAoiMapFilters,
      jobFilters: currentJobFilters,
      relationService,
      jobs: getJobs?.(),
      shouldApply() {
        return !isDestroyed && filterRequestId === aoiMapFilterRequestId;
      },
    })
      .then((result) => {
        if (isDestroyed || filterRequestId !== aoiMapFilterRequestId) {
          return;
        }

        if (!result.ok) {
          onAoiLayerError?.(normalizeError(result.error, "AOI filters could not be applied."));
          return;
        }

        syncAoiMapFilterStatus({
          filters: currentAoiMapFilters,
          result,
        });
      })
      .catch((error) => {
        if (!isDestroyed && filterRequestId === aoiMapFilterRequestId) {
          onAoiLayerError?.(normalizeError(error, "AOI filters could not be applied."));
        }
      });
  }

  function applyCurrentAoiRendererWithoutBlockingMapReady() {
    if (!mapResult?.layers?.aoiLayer) {
      return;
    }

    applyAoiRendererWithoutBlockingMapReady(mapResult.layers.aoiLayer);
  }

  function configureMapPopupContent() {
    if (!mapResult?.layers?.aoiLayer) {
      return;
    }

    aoiPopupContentController.destroy();
    aoiPopupContentController = configureAoiJobSummaryPopupContent({
      aoiLayer: mapResult.layers.aoiLayer,
      relationService,
      getJobFilters() {
        return currentJobFilters;
      },
      getJobs,
    });
  }

  function refreshAoiPopupContent() {
    return aoiPopupContentController.refresh();
  }

  function refreshAoiPopupContentWithoutBlocking() {
    try {
      refreshAoiPopupContent();
    } catch {
      // Popup summary refresh is best-effort and must not break map/list state updates.
    }
  }

  function registerMapInteractionHandlers() {
    if (mapResult?.layers?.aoiLayer) {
      removeAoiPopupActions = registerAoiPopupActions({
        view: mapResult.view,
        onShowRelatedJobs,
      });
    }

    if (mapResult?.layers?.jobLayers) {
      removeJobPopupActions = registerJobPopupActions({
        view: mapResult.view,
        onShowJobDetails,
      });
    }
  }

  function applyAoiRendererWithoutBlockingMapReady(aoiLayer) {
    const rendererRequestId = aoiRendererRequestId + 1;
    aoiRendererRequestId = rendererRequestId;

    void applyAoiJobSummaryRenderer({
      aoiLayer,
      jobs: getJobs?.(),
      jobFilters: currentJobFilters,
      shouldApply() {
        return !isDestroyed && rendererRequestId === aoiRendererRequestId;
      },
    }).catch(() => {
      if (!isDestroyed && rendererRequestId === aoiRendererRequestId) {
        // Keep the existing renderer if summary enrichment fails, so AOIs do not flash to neutral.
        aoiLayer?.set?.("renderer", aoiLayer.renderer);
      }
    });
  }

  function applyJobGeometryWithoutBlockingMapReady() {
    const queue = jobLayerUpdateQueue;

    if (!queue) {
      return;
    }

    void queue.request().then((result) => {
      if (isDestroyed || queue !== jobLayerUpdateQueue || result.meta?.superseded) {
        return;
      }

      if (!result.ok) {
        onJobLayerError?.(normalizeError(result.error, "Package geometry could not be loaded."));
      }
    });
  }

  async function validateCurrentAoiLayer() {
    return validateAoiFeatureLayer({
      aoiLayer: mapResult?.layers?.aoiLayer,
    });
  }

  function disableAoiLayerAfterLoadFailure() {
    const aoiLayer = mapResult?.layers?.aoiLayer;

    if (!aoiLayer) {
      return;
    }

    mapResult.map?.remove?.(aoiLayer);
    mapResult.layers.aoiLayer = null;
  }

  function refreshLoadedAoiPopupTemplate(aoiReadinessResult) {
    const availableFieldNames = aoiReadinessResult.data?.fieldReport?.availableFieldNames;

    if (!availableFieldNames) {
      return;
    }

    refreshAoiLayerPopupTemplate({
      aoiLayer: mapResult?.layers?.aoiLayer,
      availableFieldNames,
    });
  }

  function assertRequiredAoiReadiness(aoiReadinessResult) {
    const readiness = aoiReadinessResult.data;

    if (readiness?.status === "ready") {
      return;
    }

    throw new Error(createRequiredAoiReadinessErrorMessage(readiness));
  }

  function createRequiredAoiReadinessErrorMessage(readiness) {
    if (readiness?.status === "missing-config") {
      return "AOI Feature Service URL is not configured.";
    }

    return createAoiReadinessWarningMessage(readiness);
  }

  async function applyRequiredJobGeometry({ jobs } = {}) {
    const queue = jobLayerUpdateQueue;
    const result = queue
      ? await queue.request({ jobs })
      : await applyJobLayerData({ jobLayers: null, jobs });

    if (result.ok) {
      return result;
    }

    if (!isDestroyed && queue === jobLayerUpdateQueue) {
      onJobLayerError?.(result.error);
    }

    throw result.error;
  }

  function clearHoverAfterSelection(selectionPromise) {
    return Promise.resolve(selectionPromise).finally(() => {
      if (!isDestroyed) {
        mapHoverController?.clearHover();
      }
    });
  }

  function closeOpenAggregatePopup() {
    closePopupIfAggregate({
      view: mapResult?.view,
    });
  }

  function closeJobPopup(selectedJob) {
    closePopupIfJob({
      view: mapResult?.view,
      jobId: selectedJob?.jobId ?? selectedJob?.id,
    });
  }

  function normalizeJobIds(jobIds) {
    if (!Array.isArray(jobIds)) {
      return [];
    }

    return [...new Set(jobIds.map(normalizeOptionalString).filter(Boolean))];
  }

  function normalizeOptionalString(value) {
    if (value === null || value === undefined) {
      return "";
    }

    return String(value).trim();
  }

  function syncAoiMapFilterStatus({ filters, result } = {}) {
    if (!hasActiveAoiMapFilters(filters)) {
      restoreAoiReadinessStatus();
      return;
    }

    const data = result?.data ?? {};

    if (data.didFallbackToAllAois) {
      setStatus({
        status: MAP_STATUS.WARNING,
        title: "AOI overview could not be filtered",
        message:
          "The current AOI relation ids do not match the AOI service identifier field. Showing all AOIs.",
      });

      return;
    }

    if (getMatchedAoiIdsFromFilterResult(result).length === 0) {
      setStatus({
        status: MAP_STATUS.WARNING,
        title: "No AOIs match the overview filter",
        message:
          "The active AOI overview and Package filters do not match any AOIs. Clear filters to show all AOIs.",
      });

      return;
    }

    restoreAoiReadinessStatus();
  }

  function restoreAoiReadinessStatus() {
    if (lastAoiReadinessResult) {
      setReadyStatus(lastAoiReadinessResult);
      return;
    }

    hideStatus();
  }

  function getMatchedAoiIdsFromFilterResult(result) {
    const data = result?.data ?? {};

    if (Array.isArray(data.matchedAoiIds)) {
      return data.matchedAoiIds;
    }

    if (Array.isArray(data.aoiIds)) {
      return data.aoiIds;
    }

    return [];
  }

  function setReadyStatus(aoiReadinessResult) {
    if (!aoiReadinessResult?.ok) {
      setStatus({
        status: MAP_STATUS.WARNING,
        title: "Map ready without AOIs",
        message: aoiReadinessResult?.error?.message || "AOIs could not be loaded.",
      });

      return;
    }

    const readiness = aoiReadinessResult.data;

    if (readiness.status === "missing-config") {
      setStatus({
        status: MAP_STATUS.WARNING,
        title: "Map ready",
        message: "AOI Feature Service URL is not configured yet.",
      });

      return;
    }

    if (readiness.status === "warning") {
      setStatus({
        status: MAP_STATUS.WARNING,
        title: "Map ready with AOI warnings",
        message: createAoiReadinessWarningMessage(readiness),
      });

      return;
    }

    setStatus({
      status: MAP_STATUS.READY,
      title: "Map ready",
      message: "",
      hidden: true,
    });
  }

  function hideStatus() {
    if (!statusElement) {
      return;
    }

    statusElement.hidden = true;
    statusElement.replaceChildren();
  }

  function setStatus({ status, title, message, hidden = false } = {}) {
    if (!statusElement) {
      return;
    }

    statusElement.hidden = hidden;
    statusElement.dataset.status = status;

    const titleElement = document.createElement("p");
    titleElement.className = "data-catalogue-map-status__title";
    titleElement.textContent = title;

    const messageElement = document.createElement("p");
    messageElement.className = "data-catalogue-map-status__message";
    messageElement.textContent = message;

    statusElement.replaceChildren(titleElement, messageElement);
  }

  function createAoiReadinessWarningMessage(readiness) {
    const warnings = Array.isArray(readiness?.warnings) ? readiness.warnings.filter(Boolean) : [];

    return warnings[0] || "AOI Feature Service loaded, but its fields should be reviewed.";
  }

  function createNoopAoiPopupContentController() {
    return {
      refresh() {
        return {
          ok: true,
          refreshed: false,
          reason: "aoi-popup-content-not-configured",
        };
      },
      destroy() {},
    };
  }

  return {
    selectWorkspace,
    setWorkspaceCatalog,
    setVisibleWorkspaces,
    setWorkspaceJobCounts,
    focusWorkspace,
    start,
    destroy,
    isWorkspaceCoverageLoading: () => workspaceOverlay?.getStatus() === "loading",
    setMainMapActive(active, { resumeCoverage = true } = {}) {
      mainMapActive = active;
      workspaceRenderer?.setMainMapActive(active);
      workspaceLock?.setEnabled(active);
      if (!active && automaticCoverage && workspaceOverlay?.cancelPendingLoad()) {
        resumeCoverageOnReturn = true;
      }
      if (active && resumeCoverage && resumeCoverageOnReturn) {
        resumeCoverageOnReturn = false;
        automaticCoverage = false;
        void workspaceOverlay?.setContext(
          { id: "workspace-catalog", workspaces: workspaceCatalog },
          { ...catalogOptions, reload: true }
        );
      }
    },
    clearWorkspaceHover: () => workspaceRenderer?.clearHover(),
    refreshWorkspaceLock: () => workspaceLock?.refresh(),
    getView,
    getMap,
    highlightJob,
    publishPackageGeometry,
    clearJobHighlight,
    closeJobPopup,
    highlightRelatedAoisForJob,
    highlightAoiById,
    clearAoiHighlight,
    applyAoiJobScope,
    applySelectedJobMapScope,
    clearAoiJobScope,
    refreshJobData,
    refreshAoiPopupContent,
    applyJobFilters,
    applyAoiMapFilters,
    applyJobClusterSettings,
  };
}
