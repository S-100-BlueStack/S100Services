import { resolveReviewComposition } from "../services/reviewWorkUnitResolver.js";
import { getReviewResolutionAliases } from "../domain/reviewWorkUnits.js";
import { createReviewProductSession } from "./reviewProductSession.js";
import { noticeError } from "../../notices/services/noticeService.js";
import { createPackageWorkspace } from "../../products/services/packageWorkspace.js";
import { validateProductCatalogSelection } from "../../products/domain/productCatalog.js";
import { createWorkspaceFreshnessMonitor } from "../../products/services/workspaceFreshnessMonitor.js";
import {
  getProductOperationState,
  onProductOperationStateChanged,
} from "../../products/state/productOperationState.js";
import { hideLoader } from "../../../shared/ui/loader.js";
import {
  addReviewProductItem,
  createReviewWorkspaceContentIntent,
  createReviewProductItems,
  getEnabledReviewDatasetNames,
  normalizeReviewProductItems,
  removeReviewProductItem,
  toggleReviewProductContentType,
  toggleAllReviewProductContentTypes,
  toggleReviewProductItem,
  updateReviewWorkspaceContentIntent,
} from "../domain/reviewProductList.js";
import { loadReviewHistories } from "../services/reviewHistoryLoader.js";
import {
  createReviewDocumentTitle,
  getCurrentReviewRoute,
  setReviewRouteUrl,
} from "../routing/reviewRoute.js";
import { renderReviewPage } from "../ui/reviewPage.js";
import { createReviewComparisonController } from "../ui/reviewComparisonController.js";
import { createReviewScrollSettings } from "../state/reviewScrollSettings.js";
import { captureReviewProductListInteraction } from "../ui/reviewProductListInteraction.js";
import { captureReviewWorkspaceContentInteraction } from "../ui/reviewWorkspaceContentInteraction.js";

export async function initReviewPage({ datasetNames, registerScrollSettings, signal } = {}) {
  if (signal?.aborted) return null;

  const initialProductItems = createReviewProductItems(datasetNames);
  const comparison = createReviewComparisonController();
  const reviewScrollSettings = createReviewScrollSettings();
  comparison.setSyncScrolling(reviewScrollSettings.getValue());
  const unsubscribeReviewScroll = reviewScrollSettings.subscribe(comparison.setSyncScrolling);
  let productItems = [];
  let pendingProductItems = null;
  let compositionResolutions = [];
  let workspaceContentIntent = createReviewWorkspaceContentIntent();
  let currentProducts = [];
  let productCatalog = createProductCatalogState();
  let productCatalogRequestId = 0;
  let isLoadingReviewProducts = false;
  let retainBoard = false;
  const workspace = createPackageWorkspace({ geometry: false });
  let freshnessMonitor = null;
  let unsubscribeFromProductOperationState = null;
  let disposed = false;
  let unregisterScrollSettings;
  let hasLoadedComposition = false;

  const enabledDatasetNames = getEnabledReviewDatasetNames(productItems);

  document.body.classList.add("pc-review-route");
  document.title = createReviewDocumentTitle(enabledDatasetNames);

  const renderCurrentReviewPage = ({
    productListInteraction = null,
    workspaceContentInteraction = null,
  } = {}) => {
    const visibleItems = pendingProductItems ?? productItems;
    renderReviewPage({
      comparison,
      productItems: visibleItems,
      // Keep new selections visibly pending without publishing synthetic backend data.
      products: visibleItems
        .filter((item) => item.enabled)
        .map((item) => {
          const wasPreviouslyComposed = productItems.some((previous) => previous.id === item.id);
          const retainedProduct = wasPreviouslyComposed
            ? currentProducts.find(
                (product) => normalizeDatasetKey(product.datasetName) === item.id
              )
            : null;
          return retainedProduct ?? { datasetName: item.datasetName, loadState: "loading" };
        }),
      loading: isLoadingReviewProducts,
      productCatalog: {
        ...productCatalog,
        excludedProductNames: getSelectedReviewProductNames(visibleItems),
      },
      productListInteraction,
      workspaceContentInteraction,
    });
  };

  const loadProductCatalogForPicker = async ({ quiet = false } = {}) => {
    const requestId = ++productCatalogRequestId;
    if (!quiet) {
      productCatalog = createProductCatalogState({ loading: true });
      renderCurrentReviewPage();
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

    renderCurrentReviewPage({
      productListInteraction: captureReviewProductListInteraction(),
      workspaceContentInteraction: captureReviewWorkspaceContentInteraction(),
    });
  };

  const productSession = createReviewProductSession({
    resolveItems: (items, options) =>
      resolveReviewComposition(items, { ...options, workspaceWorkUnitService: workspace }),
    onComposition: (
      items,
      { updateUrl = true, inheritIntent = false, resetIntent = false },
      resolutions
    ) => {
      if (resetIntent) workspaceContentIntent = createReviewWorkspaceContentIntent();
      const previousItems = productItems;
      productItems = items.map((item) => {
        const resolution = resolutions.find(
          (value) =>
            normalizeDatasetKey(value.product?.datasetName ?? value.requestedDatasetName) ===
            item.id
        );
        const aliases = new Set(resolution ? getReviewResolutionAliases(resolution) : [item.id]);
        const previous = resetIntent
          ? null
          : (previousItems.find((value) => aliases.has(value.id)) ??
            pendingProductItems?.find((value) => aliases.has(value.id)));
        // Content edits performed while canonicalization awaited remain authoritative.
        return {
          ...item,
          ...(inheritIntent && previous ? { enabled: previous.enabled } : {}),
          contentTypes:
            previous?.contentTypes ??
            (inheritIntent ? { ...workspaceContentIntent } : item.contentTypes),
        };
      });
      pendingProductItems = null;
      compositionResolutions = resolutions;
      const names = getEnabledReviewDatasetNames(productItems);
      setReviewRouteUrl(names, { replace: !updateUrl });
      document.title = createReviewDocumentTitle(names);
      freshnessMonitor?.retain();
      return productItems;
    },
    loadProduct: async (datasetName, { resolution } = {}) => {
      const [product] = await loadReviewHistories([datasetName], {
        workspaceWorkUnitService: workspace,
        ...(resolution ? { resolutions: [resolution] } : {}),
      });
      return product;
    },
    prepare: async (datasetNames, { full }) => {
      if (full) await freshnessMonitor?.prime(datasetNames);
      else await freshnessMonitor?.primeAdditional(datasetNames);
    },
    onChange: ({ products, loading }) => {
      // A manual reload still resolves the entire composition. Publish only its settled board.
      if (retainBoard && loading) return;
      retainBoard = false;
      currentProducts = products;
      isLoadingReviewProducts = loading;
      // Capture at publication time, never carry a snapshot across an await.
      renderCurrentReviewPage({
        productListInteraction: captureReviewProductListInteraction(),
        workspaceContentInteraction: captureReviewWorkspaceContentInteraction(),
      });
    },
  });

  const loadReviewProductItems = async (
    nextProductItems,
    {
      updateUrl = true,
      full = false,
      inheritIntent = false,
      resetIntent = false,
      removedProductId = null,
      quiet = false,
    } = {}
  ) => {
    if (disposed) return;
    retainBoard = quiet;
    const validatedProductItems = validateReviewProductItems(nextProductItems, {
      skipCatalogValidation: !updateUrl || resetIntent,
    });
    notifyRejectedCatalogProducts(validatedProductItems);
    // Show the requested composition before source-aware resolution or API reads.
    // The session still owns canonical IDs, failures, and stale completion guards.
    const productListInteraction = captureReviewProductListInteraction({ removedProductId });
    const workspaceContentInteraction = captureReviewWorkspaceContentInteraction();
    pendingProductItems = validatedProductItems.items.map((item) => ({
      ...item,
      // The session stores canonical composition, while the page owns local content edits.
      contentTypes: resetIntent
        ? item.contentTypes
        : (productItems.find((previous) => previous.id === item.id)?.contentTypes ??
          item.contentTypes),
    }));
    if (!quiet) {
      isLoadingReviewProducts = getEnabledReviewDatasetNames(pendingProductItems).length > 0;
      renderCurrentReviewPage({ productListInteraction, workspaceContentInteraction });
    }
    const fullLoad = full || !hasLoadedComposition;
    hasLoadedComposition = true;
    await productSession.reconcile(validatedProductItems.items, {
      full: fullLoad,
      updateUrl,
      inheritIntent,
      resetIntent,
    });
  };

  const addDatasetNamesToReview = async (datasetNamesToAdd, { updateUrl = true } = {}) => {
    const normalizedDatasetNames = normalizeDatasetNames(datasetNamesToAdd);

    if (normalizedDatasetNames.length === 0) {
      return;
    }
    if (productCatalog.loading) {
      noticeError("Product catalog loading", "Wait for the catalog before adding products.");
      return;
    }

    const validation = validateCatalogProductNames(normalizedDatasetNames, {
      excludedProductNames: getSelectedReviewProductNames(productSession.getItems()),
    });

    notifyRejectedCatalogProducts(validation);

    if (validation.valid.length === 0) {
      return;
    }

    let nextProductItems = productSession.getItems();

    for (const datasetName of validation.valid) {
      nextProductItems = addReviewProductItem(nextProductItems, datasetName, {
        contentTypeIntent: workspaceContentIntent,
      });
    }

    await loadReviewProductItems(nextProductItems, {
      updateUrl,
      inheritIntent: true,
    });
  };

  const replaceDatasetNamesInReview = async (nextDatasetNames, { updateUrl = true } = {}) => {
    await loadReviewProductItems(createReviewProductItems(nextDatasetNames), {
      full: true,
      resetIntent: true,
      updateUrl,
    });
  };

  const loadReviewDatasetNames = async (nextDatasetNames, options = {}) => {
    await replaceDatasetNamesInReview(nextDatasetNames, options);
  };

  const handleProductAdd = async (event) => {
    await addDatasetNamesToReview(event.detail?.datasetNames ?? event.detail?.datasetName ?? [], {
      updateUrl: true,
    });
  };

  const handleProductToggle = async (event) => {
    const itemId = event.detail?.id;

    if (!itemId) {
      return;
    }

    await loadReviewProductItems(
      toggleReviewProductItem(productSession.getItems(), itemId, event.detail?.enabled),
      {
        updateUrl: true,
      }
    );
  };

  const handleProductRemove = async (event) => {
    const itemId = event.detail?.id;

    if (!itemId) {
      return;
    }

    await loadReviewProductItems(removeReviewProductItem(productSession.getItems(), itemId), {
      updateUrl: true,
      removedProductId: itemId,
    });
  };

  const handleContentToggle = (event) => {
    const itemId = event.detail?.id;
    const contentType = event.detail?.contentType;

    if (!itemId || !contentType) {
      return;
    }

    const productListInteraction = captureReviewProductListInteraction();
    productItems = toggleReviewProductContentType(
      productItems,
      itemId,
      contentType,
      event.detail?.enabled
    );
    if (pendingProductItems) {
      pendingProductItems = toggleReviewProductContentType(
        pendingProductItems,
        itemId,
        contentType,
        event.detail?.enabled
      );
    }
    renderCurrentReviewPage({ productListInteraction });
  };

  const handleWorkspaceContentToggle = (event) => {
    const contentType = event.detail?.contentType;

    if (!contentType) {
      return;
    }

    const workspaceContentInteraction = captureReviewWorkspaceContentInteraction();
    workspaceContentIntent = updateReviewWorkspaceContentIntent(
      workspaceContentIntent,
      contentType,
      event.detail?.enabled
    );
    productItems = toggleAllReviewProductContentTypes(
      productItems,
      contentType,
      event.detail?.enabled
    );
    if (pendingProductItems) {
      pendingProductItems = toggleAllReviewProductContentTypes(
        pendingProductItems,
        contentType,
        event.detail?.enabled
      );
    }
    renderCurrentReviewPage({ workspaceContentInteraction });
  };

  const handleReviewRefresh = async () => {
    if (isLoadingReviewProducts || retainBoard) return;
    workspace.invalidate();
    void loadProductCatalogForPicker({ quiet: true });
    await loadReviewProductItems(productSession.getItems(), {
      updateUrl: false,
      full: true,
      quiet: true,
    });
  };

  freshnessMonitor = createWorkspaceFreshnessMonitor({
    fetchFreshness: workspace.fetchFreshness,
    getDatasetNames: () => getEnabledReviewDatasetNames(productItems),
    getRetainedDatasetNames: () => productItems.map((item) => item.datasetName),
    onChanged: (changedDatasetNames) => productSession.refresh(changedDatasetNames),
  });
  unsubscribeFromProductOperationState = onProductOperationStateChanged(({ datasetName } = {}) => {
    if (!datasetName || getProductOperationState(datasetName).running) {
      return;
    }

    const enabledKeys = new Set(
      getEnabledReviewDatasetNames(productItems).map(normalizeDatasetKey)
    );
    const related = compositionResolutions.some(
      (resolution) =>
        enabledKeys.has(
          normalizeDatasetKey(resolution.product?.datasetName ?? resolution.requestedDatasetName)
        ) && getReviewResolutionAliases(resolution).includes(normalizeDatasetKey(datasetName))
    );
    if (related || enabledKeys.has(normalizeDatasetKey(datasetName))) {
      void freshnessMonitor?.check();
    }
  });

  document.addEventListener("pc-review-product-add", handleProductAdd);
  document.addEventListener("pc-review-product-toggle", handleProductToggle);
  document.addEventListener("pc-review-content-toggle", handleContentToggle);
  document.addEventListener("pc-review-content-bulk-toggle", handleWorkspaceContentToggle);
  document.addEventListener("pc-review-product-remove", handleProductRemove);
  document.addEventListener("pc-review-refresh", handleReviewRefresh);

  const handlePopState = async () => {
    const route = getCurrentReviewRoute();
    if (!route) {
      destroy();
      return;
    }
    await loadReviewDatasetNames(route.datasetNames, { updateUrl: false });
  };

  window.addEventListener("popstate", handlePopState);
  signal?.addEventListener("abort", destroy, { once: true });

  try {
    // Preferences and the comparison controller share the same session setting
    // even while the initial Products and picker catalogue are still pending.
    unregisterScrollSettings = registerScrollSettings?.(reviewScrollSettings);
    if (disposed) {
      unregisterScrollSettings?.();
      return null;
    }
    await waitForNextPaint();
    if (disposed) return null;

    hideLoader();
    renderCurrentReviewPage();
    // A direct URL Product is resolved independently of the picker catalogue request.
    void loadProductCatalogForPicker();
    if (!hasLoadedComposition) {
      await loadReviewProductItems(initialProductItems, { updateUrl: false, full: true });
    }
    if (disposed) return null;
    freshnessMonitor.start();
  } catch (error) {
    destroy();
    throw error;
  }

  return {
    get products() {
      return currentProducts;
    },
    loadReviewDatasetNames,
    reviewScrollSettings,
    destroy,
  };

  function destroy() {
    if (disposed) return;
    disposed = true;
    signal?.removeEventListener("abort", destroy);
    unregisterScrollSettings?.();
    unsubscribeReviewScroll();
    reviewScrollSettings.destroy();
    comparison.destroy();
    productSession.destroy();
    productCatalogRequestId += 1;
    document.removeEventListener("pc-review-product-add", handleProductAdd);
    document.removeEventListener("pc-review-product-toggle", handleProductToggle);
    document.removeEventListener("pc-review-content-toggle", handleContentToggle);
    document.removeEventListener("pc-review-content-bulk-toggle", handleWorkspaceContentToggle);
    document.removeEventListener("pc-review-product-remove", handleProductRemove);
    document.removeEventListener("pc-review-refresh", handleReviewRefresh);
    window.removeEventListener("popstate", handlePopState);
    unsubscribeFromProductOperationState?.();
    unsubscribeFromProductOperationState = null;
    freshnessMonitor?.destroy();
    freshnessMonitor = null;
    document.body.classList.remove("pc-review-route");
  }

  function validateReviewProductItems(nextProductItems, { skipCatalogValidation = false } = {}) {
    const normalizedItems = normalizeReviewProductItems(nextProductItems);

    if (skipCatalogValidation || !canValidateCatalog(productCatalog)) {
      return {
        items: normalizedItems,
        valid: normalizedItems.map((item) => item.datasetName),
        unknown: [],
        alreadySelected: [],
      };
    }

    const validation = validateProductCatalogSelection(
      productCatalog.products,
      normalizedItems
        .filter((item) => !productItems.some((previous) => previous.id === item.id))
        .map((item) => item.datasetName)
    );
    const validKeys = new Set([
      ...validation.valid.map((name) => name.toUpperCase()),
      ...productItems.map((item) => item.id),
    ]);

    return {
      ...validation,
      items: normalizedItems.filter((item) => validKeys.has(item.datasetName.toUpperCase())),
    };
  }

  function getSelectedReviewProductNames(items) {
    const keys = new Set(items.map((item) => item.id));
    for (const resolution of compositionResolutions) {
      const aliases = getReviewResolutionAliases(resolution);
      if (aliases.some((alias) => keys.has(alias))) {
        for (const alias of aliases) keys.add(alias);
      }
    }
    return [...keys];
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
      noticeError(
        "Product already added",
        `${alreadySelected.join(", ")} ${
          alreadySelected.length === 1 ? "is" : "are"
        } already in Product Review.`
      );
    }
  }
}

function normalizeDatasetNames(datasetNames) {
  const values = Array.isArray(datasetNames) ? datasetNames : [datasetNames];
  return values.map((value) => String(value ?? "").trim()).filter(Boolean);
}

function normalizeDatasetKey(datasetName) {
  return String(datasetName ?? "")
    .trim()
    .toUpperCase();
}

function waitForNextPaint() {
  return new Promise((resolve) => {
    requestAnimationFrame(() => {
      requestAnimationFrame(resolve);
    });
  });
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
