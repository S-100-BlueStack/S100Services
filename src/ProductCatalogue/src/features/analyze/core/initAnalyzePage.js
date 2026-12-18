import { createMap } from "../../map/core/createMap.js";
import { createView } from "../../map/core/createView.js";
import { initBasemapExperience } from "../../map/basemaps/initBasemapExperience.js";
import { createHoverManager } from "../../map/interactions/hoverManager.js";
import { registerPopupHoverSync } from "../../map/interactions/registerPopupHoverSync.js";
import { noticeError, noticeWarning } from "../../notices/services/noticeService.js";
import { createPackageWorkspace } from "../../products/services/packageWorkspace.js";
import { validateProductCatalogSelection } from "../../products/domain/productCatalog.js";
import { createWorkspaceFreshnessMonitor } from "../../products/services/workspaceFreshnessMonitor.js";
import {
  getProductOperationState,
  onProductOperationStateChanged,
} from "../../products/state/productOperationState.js";
import { watch } from "@arcgis/core/core/reactiveUtils.js";
import { waitForInitialMapReadiness } from "../../../app/initialMapReadiness.js";
import { createLoaderProgressSession } from "../../../shared/ui/loaderProgressSession.js";
import {
  addAnalyzeDatasetItem,
  createAnalyzeDatasetItems,
  getEnabledAnalyzeDatasetNames,
  normalizeAnalyzeDatasetItems,
  removeAnalyzeDatasetItem,
  toggleAnalyzeDatasetItem,
} from "../domain/analyzeDatasetList.js";
import {
  canonicalizeAnalyzeItems,
  retainAcceptedAnalyzePackages,
  mergeAnalyzeRefresh,
} from "../domain/analyzeWorkUnits.js";
import { fetchAnalyzeProducts, resolveAnalyzeWorkUnits } from "../api/analyzeApi.js";
import { createAnalyzeLayers, updatePackageGraphics } from "../map/createAnalyzeLayers.js";
import { zoomToGraphicsExtent } from "../map/zoomToGraphics.js";
import {
  createAnalyzeDocumentTitle,
  getCurrentRoute,
  setAnalyzeRouteUrl,
} from "../routing/analyzeRoute.js";
import { loadAnalyzeProductHistories } from "../services/analyzeHistoryLoader.js";
import { renderAnalyzeSidebar } from "../ui/analyzeSidebar.js";
import { createAnalyzePackageActions } from "../services/analyzePackageActions.js";

export async function initAnalyzePage({ datasetNames }) {
  let currentLayers = [];
  let currentProducts = [];
  let datasetItems = createAnalyzeDatasetItems(datasetNames);
  let productCatalog = createProductCatalogState();
  let loadRequestId = 0;
  let productCatalogRequestId = 0;
  let activeLoaderProgress = null;
  let activeInitialReadiness = null;
  let cleanupViewPadding = null;
  let cleanupKeyboardClose = null;
  const workspace = createPackageWorkspace({ geometry: true });
  let freshnessMonitor = null;
  let unsubscribeFromProductOperationState = null;
  let activeWorkspaceLoadRequestId = null;
  let activeWorkspaceLoadType = null;
  let targetedRefreshRequestId = 0;
  let packageActions = null;
  let sidebarReadingState = {};
  let sidebarLoading = false;

  const enabledDatasetNames = getEnabledAnalyzeDatasetNames(datasetItems);
  document.body.classList.add("pc-analyze-route");
  document.title = createAnalyzeDocumentTitle(enabledDatasetNames);

  const map = createMap();
  const view = createView(map);
  const basemapExperience = initBasemapExperience(view);
  const hoverManager = createHoverManager(view);
  // Pending replacements belong to the page from the public map.add boundary.
  // Layer construction stays off-map; published staging remains cancellable
  // while its layer views register. Existing request IDs decide authority.
  const pendingPackageReplacements = new Set();
  const cancelPendingPackageReplacements = () => {
    for (const replacement of pendingPackageReplacements) replacement.cancel();
  };
  const createPackageReplacement = () => {
    const ownedLayers = new Set();
    const publishedLayers = new Set();
    let cancelled = false;
    const replacement = {
      map: {
        add(layer) {
          if (!cancelled) ownedLayers.add(layer);
        },
        remove(layer) {
          ownedLayers.delete(layer);
          if (publishedLayers.delete(layer)) {
            hoverManager.unregisterLayer(layer);
            map.remove(layer);
          }
        },
      },
      publish() {
        if (cancelled) return false;
        for (const layer of ownedLayers) {
          // Own the live layer before publishing, including a throwing add.
          publishedLayers.add(layer);
          map.add(layer);
        }
        return !cancelled;
      },
      cancel() {
        cancelled = true;
        for (const layer of publishedLayers) {
          hoverManager.unregisterLayer(layer);
          map.remove(layer);
        }
        publishedLayers.clear();
        ownedLayers.clear();
        pendingPackageReplacements.delete(replacement);
      },
      commit() {
        pendingPackageReplacements.delete(replacement);
        publishedLayers.clear();
        ownedLayers.clear();
      },
    };
    pendingPackageReplacements.add(replacement);
    return replacement;
  };
  const cleanupPopupHoverSync = registerPopupHoverSync(view, hoverManager);
  const renderSidebar = ({ loading = false } = {}) => {
    sidebarLoading = loading;
    packageActions?.reconcile(currentProducts, getEnabledAnalyzeDatasetNames(datasetItems));
    renderAnalyzeSidebar({
      datasetItems,
      datasetNames: getEnabledAnalyzeDatasetNames(datasetItems),
      products: currentProducts,
      loading,
      productCatalog,
      readingState: sidebarReadingState,
    });
  };
  const loadProductCatalogForPicker = async ({ quiet = false } = {}) => {
    const requestId = ++productCatalogRequestId;
    if (!quiet) {
      productCatalog = createProductCatalogState({ loading: true });
      renderSidebar({
        loading: sidebarLoading,
      });
    }

    try {
      const products = await workspace.catalog();

      if (requestId !== productCatalogRequestId) {
        return;
      }
      productCatalog = createProductCatalogState({ products });
    } catch (error) {
      if (requestId !== productCatalogRequestId) {
        return;
      }

      productCatalog = createProductCatalogState({
        error: error instanceof Error ? error.message : "Unknown product catalog error.",
      });
    }

    // Picker completion must not hide data or steal focus from a Product control.
    renderSidebar({
      loading: sidebarLoading,
    });
  };
  const loadAnalyzeDatasetItems = async (
    nextDatasetItems,
    {
      updateUrl = true,
      showLoader = false,
      initialLoad = false,
      skipCatalogValidation = false,
      resetReadingState = false,
    } = {}
  ) => {
    if (resetReadingState) sidebarReadingState = {};
    activeInitialReadiness?.abort();
    activeInitialReadiness = null;
    const requestId = ++loadRequestId;
    cancelPendingPackageReplacements();
    activeWorkspaceLoadRequestId = requestId;
    activeWorkspaceLoadType = "full";
    const validatedDatasetItems = skipCatalogValidation
      ? { items: normalizeAnalyzeDatasetItems(nextDatasetItems), unknown: [], alreadySelected: [] }
      : validateAnalyzeDatasetItems(nextDatasetItems);
    // Publish selection at input time; resolution and content requests remain
    // generation-owned and may only replace this provisional list if current.
    datasetItems = validatedDatasetItems.items;
    renderSidebar({ loading: getEnabledAnalyzeDatasetNames(datasetItems).length > 0 });
    const resolutions = await resolveAnalyzeWorkUnits(
      getEnabledAnalyzeDatasetNames(validatedDatasetItems.items),
      { workspaceWorkUnitService: workspace }
    );
    if (requestId !== loadRequestId) return;
    datasetItems = canonicalizeAnalyzeItems(validatedDatasetItems.items, [
      ...currentProducts,
      ...resolutions.map((resolution) => ({
        datasetName: resolution.product?.datasetName ?? resolution.requestedDatasetName,
        workUnit: resolution.workUnit,
      })),
    ]);
    notifyRejectedCatalogProducts(validatedDatasetItems);
    const enabledNextDatasetNames = getEnabledAnalyzeDatasetNames(datasetItems);
    const acceptedProducts = currentProducts;
    // The Analyze route represents the active load set. Disabled names are local
    // UI composition state so users can pause products without losing the list.
    setAnalyzeRouteUrl(enabledNextDatasetNames, { replace: !updateUrl });

    document.title = createAnalyzeDocumentTitle(enabledNextDatasetNames);
    // Close stale popups before replacing analyze layers. ArcGIS popups can otherwise
    // keep rendering details for a graphic that is no longer present in the map.
    closePopup(view);
    hoverManager.clear();
    activeLoaderProgress?.cleanup();
    activeLoaderProgress = null;

    renderSidebar({ loading: enabledNextDatasetNames.length > 0 });
    removeLayers(map, currentLayers);
    currentLayers = [];
    currentProducts = [];
    // A full reload revokes actions from the previous Product snapshot immediately.
    packageActions?.reconcile([], []);

    if (enabledNextDatasetNames.length === 0) {
      await freshnessMonitor?.prime([]);
      if (requestId !== loadRequestId) return;
      if (activeWorkspaceLoadRequestId === requestId) {
        activeWorkspaceLoadRequestId = null;
        activeWorkspaceLoadType = null;
      }
      if (!updateUrl) setAnalyzeRouteUrl([], { replace: true });
      renderSidebar({ loading: false });
      return;
    }

    await freshnessMonitor?.prime(enabledNextDatasetNames);
    if (requestId !== loadRequestId) {
      return;
    }

    const loaderProgress = showLoader
      ? createAnalyzeLoaderProgress({ initialLoad })
      : createSilentAnalyzeLoaderProgress();

    if (showLoader) {
      activeLoaderProgress = loaderProgress;
    }
    try {
      loaderProgress.startLoading("Loading analyze data...", {
        rotateImmediately: true,
      });

      // Identity resolution precedes freshness priming. Read member metadata again after
      // the seed so a revision observed during resolution cannot mask an older snapshot.
      const products = retainAcceptedAnalyzePackages(
        await fetchAnalyzeProducts(enabledNextDatasetNames, { resolutions, reuseDetails: false }),
        acceptedProducts
      );

      if (requestId !== loadRequestId) {
        return;
      }

      const productsWithHistory = await loadAnalyzeProductHistories(products);

      if (requestId !== loadRequestId) {
        return;
      }
      loaderProgress.markDataReceived();
      loaderProgress.startRendering({
        text: `Rendering ${productsWithHistory.length} analyze product${
          productsWithHistory.length === 1 ? "" : "s"
        }...`,
      });

      const loadedProducts = productsWithHistory.filter(
        (product) => product.workspaceLoadState === "loaded"
      );
      const layers = await createAnalyzeLayers(map, productsWithHistory, {
        onProgress: loaderProgress.handleRenderProgress,
        popupActions: packageActions,
      });

      if (requestId !== loadRequestId) {
        layers.forEach((layer) => hoverManager.unregisterLayer(layer));
        removeLayers(map, layers);
        return;
      }
      await registerHoverLayers(hoverManager, layers);

      if (requestId !== loadRequestId) {
        layers.forEach((layer) => hoverManager.unregisterLayer(layer));
        removeLayers(map, layers);
        return;
      }

      // The request generation has been checked, so a stale load cannot rewrite a newer URL.
      if (!updateUrl) setAnalyzeRouteUrl(enabledNextDatasetNames, { replace: true });
      currentProducts = productsWithHistory;
      currentLayers = layers;

      renderSidebar({ loading: false });
      if (layers.length > 0) {
        await waitForLayerViews(view, layers);

        if (requestId !== loadRequestId) {
          return;
        }

        const didZoom = await zoomToGraphicsExtent(view, layers);
        if (!didZoom) {
          noticeWarning(
            "Analyze geometry not found",
            "The product metadata was loaded, but no AOI geometry could be rendered on the map."
          );
        }
      } else if (loadedProducts.length > 0) {
        noticeWarning(
          "Analyze geometry unavailable",
          "The product metadata was loaded, but the backend response did not include AOI geometry."
        );
      }
      let completionText = "Analyze ready";
      if (initialLoad) {
        // The first Analyze navigation keeps bootstrap's one global loader until
        // the selected Product layers have completed their initial map rendering.
        loaderProgress.updateProgressStage({
          preserveProgress: true,
          text: "Finishing initial analysis map...",
        });
        const controller = new AbortController();
        activeInitialReadiness = controller;
        const readiness = await waitForInitialMapReadiness({
          view,
          layers,
          signal: controller.signal,
          observeUpdating: (onChange, layerViews) =>
            watch(
              () => [
                view.updating,
                view.stationary,
                ...layerViews.map((layerView) => layerView.updating),
              ],
              onChange
            ),
        });
        if (activeInitialReadiness === controller) activeInitialReadiness = null;
        if (requestId !== loadRequestId) return;
        if (readiness.status !== "ready") {
          completionText = "Analyze map incomplete";
          console.warn("[Analyze readiness] Initial display was not fully ready.", readiness);
          noticeWarning(
            readiness.status === "timeout"
              ? "Analyze map still rendering"
              : "Analyze map incomplete",
            readiness.status === "timeout"
              ? "The Analyze map did not settle within 60 seconds. Some content may continue rendering."
              : "The initial Analyze map display could not be verified as ready. Some content may be unavailable."
          );
        }
      }
      await loaderProgress.complete({ text: completionText });
    } catch (error) {
      if (requestId === loadRequestId) {
        loaderProgress.fail({ text: "Failed to load analyze data" });
        noticeError(
          "Analyze data failed",
          error instanceof Error ? error.message : "Unknown analyze error"
        );
      }
    } finally {
      if (activeLoaderProgress === loaderProgress) {
        activeLoaderProgress = null;
      }
      if (activeWorkspaceLoadRequestId === requestId) {
        activeWorkspaceLoadRequestId = null;
        activeWorkspaceLoadType = null;
      }
    }
  };
  const loadAnalyzeDatasetNames = async (nextDatasetNames, options = {}) => {
    const nextItems = createAnalyzeDatasetItems(nextDatasetNames);
    const currentKeys = new Set(
      getEnabledAnalyzeDatasetNames(datasetItems).map(normalizeDatasetKey)
    );
    const nextKeys = getEnabledAnalyzeDatasetNames(nextItems).map(normalizeDatasetKey);
    // Restored terminal jobs reload this same public route. They are refreshes,
    // not new workspaces, and must keep the existing reading owner.
    const changedWorkspace =
      currentKeys.size !== nextKeys.length || nextKeys.some((key) => !currentKeys.has(key));
    await loadAnalyzeDatasetItems(nextItems, {
      ...options,
      resetReadingState: changedWorkspace,
      // URL composition is resolved against authoritative source identity, not a picker list.
      skipCatalogValidation: true,
    });
  };

  // Selection edits retain accepted Product snapshots. Full reloads remain owned by
  // loadAnalyzeDatasetItems for initial navigation, route replacement and manual Refresh.
  const editAnalyzeDatasetItems = async (nextDatasetItems, { updateUrl = true } = {}) => {
    if (activeWorkspaceLoadType === "full") {
      // A pending initial/full load has no stable composition to reconcile yet.
      return loadAnalyzeDatasetItems(nextDatasetItems, { updateUrl });
    }

    const requestId = ++loadRequestId;
    targetedRefreshRequestId += 1;
    cancelPendingPackageReplacements();
    activeWorkspaceLoadRequestId = requestId;
    activeWorkspaceLoadType = "incremental";
    const previousItems = datasetItems;
    let pendingReplacement = null;
    let committed = false;
    const isCurrent = () => requestId === loadRequestId;

    const validated = validateAnalyzeDatasetItems(nextDatasetItems);
    datasetItems = canonicalizeAnalyzeItems(validated.items, currentProducts);
    freshnessMonitor?.retain?.();
    renderSidebar({
      loading:
        currentProducts.length === 0 && getEnabledAnalyzeDatasetNames(datasetItems).length > 0,
    });

    try {
      const acceptedByName = new Map(
        currentProducts.map((product) => [normalizeDatasetKey(product.datasetName), product])
      );
      const newNames = getEnabledAnalyzeDatasetNames(datasetItems).filter(
        (name) => !acceptedByName.has(normalizeDatasetKey(name))
      );
      const resolutions = newNames.length
        ? await resolveAnalyzeWorkUnits(newNames, { workspaceWorkUnitService: workspace })
        : [];
      if (!isCurrent()) return;

      datasetItems = canonicalizeAnalyzeItems(datasetItems, [
        ...currentProducts,
        ...resolutions.map((resolution) => ({
          datasetName: resolution.product?.datasetName ?? resolution.requestedDatasetName,
          workUnit: resolution.workUnit,
        })),
      ]);
      notifyRejectedCatalogProducts(validated);
      const enabledNames = getEnabledAnalyzeDatasetNames(datasetItems);
      const missingNames = enabledNames.filter(
        (name) => !acceptedByName.has(normalizeDatasetKey(name))
      );
      // A known package alias may have canonicalized to an already loaded work unit.
      const missingKeys = new Set(missingNames.map(normalizeDatasetKey));
      const neededResolutions = resolutions.filter((resolution) =>
        missingKeys.has(
          normalizeDatasetKey(
            resolution.workUnit?.kind === "package"
              ? resolution.product?.datasetName
              : (resolution.product?.datasetName ?? resolution.requestedDatasetName)
          )
        )
      );

      if (missingNames.length) {
        await freshnessMonitor?.primeAdditional?.(missingNames);
        if (!isCurrent()) return;
      }
      const fetched = neededResolutions.length
        ? await fetchAnalyzeProducts(missingNames, {
            resolutions: neededResolutions,
            reuseDetails: false,
          })
        : [];
      if (!isCurrent()) return;
      const newlyLoaded = fetched.length ? await loadAnalyzeProductHistories(fetched) : [];
      if (!isCurrent()) return;
      const nextProducts = mergeAnalyzeRefresh(currentProducts, newlyLoaded, enabledNames);

      // Ordinary Products share source-specific aggregate layers; changing their
      // composition rebuilds those layers from cached snapshots, never new reads.
      const previousOrdinary = currentProducts.filter(
        (product) => product.workUnit?.kind !== "package"
      );
      const nextOrdinary = nextProducts.filter((product) => product.workUnit?.kind !== "package");
      const ordinaryChanged =
        previousOrdinary.length !== nextOrdinary.length ||
        previousOrdinary.some((product, index) => product !== nextOrdinary[index]);
      const nextPackageKeys = new Set(
        nextProducts
          .filter((product) => product.workUnit?.kind === "package")
          .map((product) => product.workUnit.identityKey)
      );
      const previouslyLoadedPackageKeys = new Set(
        currentProducts
          .filter((product) => product.workUnit?.kind === "package")
          .map((product) => product.workUnit.identityKey)
      );
      const newPackages = nextProducts.filter(
        (product) =>
          product.workUnit?.kind === "package" &&
          !previouslyLoadedPackageKeys.has(product.workUnit.identityKey)
      );
      const layersToReplace = currentLayers.filter((layer) =>
        layer.appAnalyzeWorkUnitKey
          ? !nextPackageKeys.has(layer.appAnalyzeWorkUnitKey)
          : ordinaryChanged
      );
      const productsToRender = [...(ordinaryChanged ? nextOrdinary : []), ...newPackages];
      let newLayers = [];
      if (productsToRender.length) {
        pendingReplacement = createPackageReplacement();
        newLayers = await createAnalyzeLayers(pendingReplacement.map, productsToRender, {
          popupActions: packageActions,
        });
        if (!isCurrent()) {
          pendingReplacement.cancel();
          return;
        }
        if (!pendingReplacement.publish()) return;
        await registerHoverLayers(hoverManager, newLayers);
        if (!isCurrent()) {
          pendingReplacement.cancel();
          return;
        }
      }

      // Commit only after the replacement is fully registered. Unchanged Package
      // layers and their popups keep the exact same Graphic and identity.
      if (layersToReplace.includes(view.popup?.selectedFeature?.layer)) closePopup(view);
      layersToReplace.forEach((layer) => hoverManager.unregisterLayer(layer));
      removeLayers(map, layersToReplace);
      currentLayers = currentLayers.filter((layer) => !layersToReplace.includes(layer));
      currentLayers.push(...newLayers);
      pendingReplacement?.commit();
      pendingReplacement = null;
      currentProducts = nextProducts;
      committed = true;
      setAnalyzeRouteUrl(enabledNames, { replace: !updateUrl });
      document.title = createAnalyzeDocumentTitle(enabledNames);
      renderSidebar({ loading: false });
      if (newLayers.length) {
        // A failed zoom cannot roll back an otherwise accepted composition.
        try {
          await zoomToGraphicsExtent(view, currentLayers);
        } catch (error) {
          if (isCurrent()) console.warn("[Analyze] Could not zoom to selected Products", error);
        }
      }
    } catch (error) {
      pendingReplacement?.cancel();
      if (!isCurrent()) return;
      if (!committed) {
        datasetItems = previousItems;
        freshnessMonitor?.retain?.();
        renderSidebar({ loading: false });
      }
      noticeError(
        "Analyze data failed",
        error instanceof Error ? error.message : "Unknown analyze error"
      );
    } finally {
      if (activeWorkspaceLoadRequestId === requestId) {
        activeWorkspaceLoadRequestId = null;
        activeWorkspaceLoadType = null;
      }
    }
  };

  const refreshAnalyzeProducts = async (datasetNamesToRefresh) => {
    if (activeWorkspaceLoadRequestId !== null) {
      return false;
    }

    const enabledNames = getEnabledAnalyzeDatasetNames(datasetItems);
    const enabledKeys = new Set(enabledNames.map(normalizeDatasetKey));
    const refreshNames = normalizeDatasetNames(datasetNamesToRefresh).filter((datasetName) =>
      enabledKeys.has(normalizeDatasetKey(datasetName))
    );

    if (refreshNames.length === 0) {
      return true;
    }

    const refreshRequestId = ++targetedRefreshRequestId;
    cancelPendingPackageReplacements();
    const workspaceLoadRequestId = loadRequestId;
    let pendingReplacement = null;
    try {
      const resolutions = await resolveAnalyzeWorkUnits(refreshNames, {
        workspaceWorkUnitService: workspace,
      });
      if (refreshRequestId !== targetedRefreshRequestId || workspaceLoadRequestId !== loadRequestId)
        return false;
      const products = await fetchAnalyzeProducts(refreshNames, { resolutions });
      if (
        refreshRequestId !== targetedRefreshRequestId ||
        workspaceLoadRequestId !== loadRequestId ||
        activeWorkspaceLoadRequestId !== null
      ) {
        return false;
      }

      const refreshedProducts = await loadAnalyzeProductHistories(products);
      if (
        refreshRequestId !== targetedRefreshRequestId ||
        workspaceLoadRequestId !== loadRequestId ||
        activeWorkspaceLoadRequestId !== null
      ) {
        return false;
      }

      const nextProducts = mergeAnalyzeRefresh(currentProducts, refreshedProducts, enabledNames);
      const refreshedPackages = refreshedProducts.filter((product) => product.members);
      if (
        !refreshedPackages.length ||
        (refreshedPackages.every((product) => product.packageDetail) &&
          updatePackageGraphics(currentLayers, currentProducts, refreshedPackages))
      ) {
        currentProducts = nextProducts;
        renderSidebar({ loading: false });
        return refreshedProducts.every((product) => product.workspaceLoadState === "loaded");
      }
      const refreshedPackageKeys = new Set(
        refreshedPackages.map((product) => product.workUnit.identityKey)
      );
      const replacedLayers = currentLayers.filter((layer) =>
        refreshedPackageKeys.has(layer.appAnalyzeWorkUnitKey)
      );
      pendingReplacement = createPackageReplacement();
      const layers = await createAnalyzeLayers(pendingReplacement.map, refreshedPackages, {
        popupActions: packageActions,
      });
      if (
        refreshRequestId !== targetedRefreshRequestId ||
        workspaceLoadRequestId !== loadRequestId ||
        activeWorkspaceLoadRequestId !== null
      ) {
        pendingReplacement.cancel();
        return false;
      }
      if (!pendingReplacement.publish()) return false;
      await registerHoverLayers(hoverManager, layers);
      if (
        refreshRequestId !== targetedRefreshRequestId ||
        workspaceLoadRequestId !== loadRequestId ||
        activeWorkspaceLoadRequestId !== null
      ) {
        pendingReplacement.cancel();
        return false;
      }
      // Only the replaced package layers can invalidate their popup/hover state.
      // A simple Product keeps its original Graphic even if its sidebar refresh failed.
      if (replacedLayers.includes(view.popup?.selectedFeature?.layer)) closePopup(view);
      replacedLayers.forEach((layer) => hoverManager.unregisterLayer(layer));
      removeLayers(map, replacedLayers);
      currentLayers = currentLayers
        .filter((layer) => !replacedLayers.includes(layer))
        .concat(layers);
      pendingReplacement.commit();
      pendingReplacement = null;
      currentProducts = nextProducts;
      renderSidebar({ loading: false });
      return refreshedProducts.every((product) => product.workspaceLoadState === "loaded");
    } catch (error) {
      pendingReplacement?.cancel();
      if (
        refreshRequestId !== targetedRefreshRequestId ||
        workspaceLoadRequestId !== loadRequestId
      ) {
        return false;
      }

      console.warn("[Analyze] Automatic workspace refresh failed", error);
      return false;
    }
  };

  const handleAnalyzeDatasetAdd = async (event) => {
    const nextDatasetNames = normalizeDatasetNames(
      event.detail?.datasetNames ?? event.detail?.datasetName ?? []
    );

    if (nextDatasetNames.length === 0) {
      return;
    }
    if (productCatalog.loading) {
      noticeWarning("Product catalog loading", "Wait for the catalog before adding products.");
      return;
    }
    const validation = validateCatalogProductNames(nextDatasetNames, {
      excludedProductNames: datasetItems.map((item) => item.name),
    });

    notifyRejectedCatalogProducts(validation);

    if (validation.valid.length === 0) {
      return;
    }

    let nextDatasetItems = datasetItems;

    for (const datasetName of validation.valid) {
      nextDatasetItems = addAnalyzeDatasetItem(nextDatasetItems, datasetName);
    }
    await editAnalyzeDatasetItems(nextDatasetItems, { updateUrl: true });
  };

  const handleAnalyzeDatasetToggle = async (event) => {
    const itemId = event.detail?.id;

    if (!itemId) {
      return;
    }

    await editAnalyzeDatasetItems(
      toggleAnalyzeDatasetItem(datasetItems, itemId, event.detail?.enabled),
      { updateUrl: true }
    );
  };
  const handleAnalyzeDatasetRemove = async (event) => {
    const itemId = event.detail?.id;

    if (!itemId) {
      return;
    }

    await editAnalyzeDatasetItems(removeAnalyzeDatasetItem(datasetItems, itemId), {
      updateUrl: true,
    });
  };

  const handleAnalyzeDatasetSubmit = async (event) => {
    if (productCatalog.loading) {
      noticeWarning("Product catalog loading", "Wait for the catalog before adding products.");
      return;
    }
    // Submit is a picker-owned replacement, unlike an explicit URL composition.
    await loadAnalyzeDatasetItems(createAnalyzeDatasetItems(event.detail?.datasetNames ?? []), {
      updateUrl: true,
      resetReadingState: true,
    });
  };
  const handleAnalyzeRefresh = async () => {
    if (activeWorkspaceLoadRequestId !== null) return;
    workspace.invalidate();
    void loadProductCatalogForPicker({ quiet: true });
    await refreshAnalyzeProducts(getEnabledAnalyzeDatasetNames(datasetItems));
  };

  packageActions = createAnalyzePackageActions({
    getProduct: (key) => currentProducts.find((product) => product.workUnit?.identityKey === key),
    getProducts: () => currentProducts,
    isCurrentGraphicLayer: (layer) => currentLayers.includes(layer),
    isEnabled: (product) =>
      getEnabledAnalyzeDatasetNames(datasetItems).some(
        (name) => normalizeDatasetKey(name) === normalizeDatasetKey(product.datasetName)
      ),
    refreshProduct: (datasetName) => refreshAnalyzeProducts([datasetName]),
  });

  freshnessMonitor = createWorkspaceFreshnessMonitor({
    fetchFreshness: workspace.fetchFreshness,
    getDatasetNames: () => getEnabledAnalyzeDatasetNames(datasetItems),
    onChanged: (changedDatasetNames) => refreshAnalyzeProducts(changedDatasetNames),
  });
  unsubscribeFromProductOperationState = onProductOperationStateChanged(({ datasetName } = {}) => {
    if (!datasetName || getProductOperationState(datasetName).running) {
      return;
    }

    const enabledKeys = new Set(
      getEnabledAnalyzeDatasetNames(datasetItems).map(normalizeDatasetKey)
    );
    if (enabledKeys.has(normalizeDatasetKey(datasetName))) {
      void freshnessMonitor?.check();
    }
  });

  document.addEventListener("pc-analyze-dataset-add", handleAnalyzeDatasetAdd);
  document.addEventListener("pc-analyze-dataset-toggle", handleAnalyzeDatasetToggle);
  document.addEventListener("pc-analyze-dataset-remove", handleAnalyzeDatasetRemove);
  document.addEventListener("pc-analyze-dataset-submit", handleAnalyzeDatasetSubmit);
  document.addEventListener("pc-analyze-refresh", handleAnalyzeRefresh);

  cleanupViewPadding = applyAnalyzeViewPadding(view);
  cleanupKeyboardClose = bindAnalyzeKeyboardClose(view, basemapExperience);
  await view.when();
  // Bootstrap owns the visible loader for direct navigation. Its Product-load
  // session continues that same progress bar until the first map display is ready.

  renderSidebar({ loading: false });
  // Picker and route data have independent owners; a pending catalogue cannot block the route.
  void loadProductCatalogForPicker();
  await loadAnalyzeDatasetItems(datasetItems, {
    updateUrl: false,
    showLoader: true,
    initialLoad: true,
    skipCatalogValidation: true,
  });
  freshnessMonitor.start();
  const handlePopState = async () => {
    const route = getCurrentRoute();
    await loadAnalyzeDatasetNames(route.datasetNames, { updateUrl: false });
  };

  window.addEventListener("popstate", handlePopState);
  return {
    map,
    view,
    basemapSettings: basemapExperience.settings,
    get products() {
      return currentProducts;
    },
    get layers() {
      return currentLayers;
    },
    loadAnalyzeDatasetNames,
    destroy() {
      activeInitialReadiness?.abort();
      activeInitialReadiness = null;
      loadRequestId += 1;
      targetedRefreshRequestId += 1;
      cancelPendingPackageReplacements();
      activeWorkspaceLoadRequestId = null;
      activeWorkspaceLoadType = null;
      productCatalogRequestId += 1;
      document.removeEventListener("pc-analyze-dataset-add", handleAnalyzeDatasetAdd);
      document.removeEventListener("pc-analyze-dataset-toggle", handleAnalyzeDatasetToggle);
      document.removeEventListener("pc-analyze-dataset-remove", handleAnalyzeDatasetRemove);
      document.removeEventListener("pc-analyze-dataset-submit", handleAnalyzeDatasetSubmit);
      document.removeEventListener("pc-analyze-refresh", handleAnalyzeRefresh);
      window.removeEventListener("popstate", handlePopState);
      unsubscribeFromProductOperationState?.();
      unsubscribeFromProductOperationState = null;
      freshnessMonitor?.destroy();
      freshnessMonitor = null;
      packageActions?.destroy();
      packageActions = null;
      cleanupKeyboardClose?.();
      cleanupKeyboardClose = null;
      closePopup(view);
      cleanupPopupHoverSync?.();
      basemapExperience.destroy();
      activeLoaderProgress?.cleanup();
      activeLoaderProgress = null;
      cleanupViewPadding?.();
      cleanupViewPadding = null;
      hoverManager.clear();
      currentLayers.forEach((layer) => hoverManager.unregisterLayer(layer));
      removeLayers(map, currentLayers);
      currentLayers = [];
      currentProducts = [];
      sidebarReadingState.root?.closest("#analyze-sidebar-panel")?.remove();
      sidebarReadingState = {};
    },
  };

  function validateAnalyzeDatasetItems(nextDatasetItems) {
    const normalizedItems = normalizeAnalyzeDatasetItems(nextDatasetItems);

    if (!canValidateCatalog(productCatalog)) {
      return {
        items: normalizedItems,
        valid: normalizedItems.map((item) => item.name),
        unknown: [],
        alreadySelected: [],
      };
    }
    const validation = validateProductCatalogSelection(
      productCatalog.products,
      normalizedItems.map((item) => item.name)
    );
    const validKeys = new Set([
      ...validation.valid.map((name) => name.toUpperCase()),
      // A route Product already accepted by source-aware resolution is not invalidated
      // by a later, potentially partial picker catalogue.
      ...datasetItems.map((item) => item.name.toUpperCase()),
    ]);

    return {
      ...validation,
      items: normalizedItems.filter((item) => validKeys.has(item.name.toUpperCase())),
    };
  }

  function validateCatalogProductNames(productNames, { excludedProductNames = [] } = {}) {
    if (productCatalog.loading) {
      return { valid: [], unknown: [], alreadySelected: [] };
    }
    if (!canValidateCatalog(productCatalog)) {
      return {
        valid: normalizeDatasetNames(productNames),
        unknown: [],
        alreadySelected: [],
      };
    }

    return validateProductCatalogSelection(productCatalog.products, productNames, {
      excludedProductNames,
    });
  }

  function notifyRejectedCatalogProducts({ unknown = [], alreadySelected = [] } = {}) {
    if (unknown.length > 0) {
      noticeError(
        "Product not found",
        `The product catalog does not contain: ${unknown.join(", ")}.`
      );
    }

    if (alreadySelected.length > 0) {
      noticeWarning(
        "Product already added",
        `${alreadySelected.join(", ")} ${
          alreadySelected.length === 1 ? "is" : "are"
        } already in Analyze.`
      );
    }
  }
}

function createAnalyzeLoaderProgress({ initialLoad = false } = {}) {
  return createLoaderProgressSession({
    dataReceivedProgress: 0.22,
    renderStartProgress: 0.24,
    renderEndProgress: 0.96,
    showLoaderOnStart: !initialLoad,
    showLoaderDelayMs: initialLoad ? 0 : 350,
    completionHoldMs: 300,
  });
}

function createSilentAnalyzeLoaderProgress() {
  const noop = () => {};
  return {
    startLoading: noop,
    markDataReceived: noop,
    startRendering: noop,
    handleRenderProgress: noop,
    updateProgressStage: noop,
    complete: noop,
    fail: noop,
    cleanup: noop,
  };
}

function normalizeDatasetNames(datasetNames) {
  return (Array.isArray(datasetNames) ? datasetNames : [datasetNames])
    .map((datasetName) => String(datasetName ?? "").trim())
    .filter(Boolean);
}

function normalizeDatasetKey(datasetName) {
  return String(datasetName ?? "")
    .trim()
    .toUpperCase();
}

async function waitForLayerViews(view, layers) {
  await Promise.all(
    layers.map(async (layer) => {
      try {
        await view.whenLayerView(layer);
      } catch (error) {
        console.warn("[Analyze] Failed to create layer view", {
          layerId: layer.id,
          error,
        });
      }
    })
  );
}

function removeLayers(map, layers) {
  for (const layer of layers) {
    map.remove(layer);
  }
}

function applyAnalyzeViewPadding(view) {
  let pendingAnimationFrame = null;

  const updatePadding = () => {
    pendingAnimationFrame = null;

    const panel = document.getElementById("analyze-sidebar-panel");
    const panelWidth = panel?.getBoundingClientRect?.().width ?? 368;
    const isNarrowScreen = window.matchMedia("(max-width: 700px)").matches;
    view.padding = {
      left: isNarrowScreen ? 0 : Math.min(panelWidth + 24, window.innerWidth * 0.45),
      right: 24,
      top: 24,
      bottom: isNarrowScreen ? 320 : 24,
    };
  };

  const schedulePaddingUpdate = () => {
    if (pendingAnimationFrame !== null) {
      return;
    }

    pendingAnimationFrame = window.requestAnimationFrame(updatePadding);
  };

  updatePadding();
  schedulePaddingUpdate();
  window.addEventListener("resize", schedulePaddingUpdate);
  return () => {
    window.removeEventListener("resize", schedulePaddingUpdate);

    if (pendingAnimationFrame !== null) {
      window.cancelAnimationFrame(pendingAnimationFrame);
      pendingAnimationFrame = null;
    }
  };
}

async function registerHoverLayers(hoverManager, layers) {
  await Promise.all(layers.map((layer) => hoverManager.registerLayer(layer)));
}

function closePopup(view) {
  view.popup?.close?.();
}

function bindAnalyzeKeyboardClose(view, basemapExperience) {
  const handleKeydown = (event) => {
    if (event.key !== "Escape" || event.defaultPrevented) {
      return;
    }

    if (basemapExperience?.close?.()) {
      event.preventDefault();
      return;
    }
    if (!view?.popup?.visible) {
      return;
    }

    closePopup(view);
    event.preventDefault();
  };

  document.addEventListener("keydown", handleKeydown);

  return () => {
    document.removeEventListener("keydown", handleKeydown);
  };
}

function createProductCatalogState({ products = [], loading = false, error = null } = {}) {
  return {
    products,
    loading,
    error,
  };
}

function canValidateCatalog(productCatalog) {
  return (
    !productCatalog.loading &&
    !productCatalog.error &&
    Array.isArray(productCatalog.products) &&
    productCatalog.products.length > 0
  );
}
