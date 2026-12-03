import { noticeWarning } from "../../notices/services/noticeService.js";
import {
  COMPATIBILITY_PRODUCT_SOURCE_ID,
  getProductContextIdentityKey,
  isCompatibilityProductContext,
  resolveProductContext,
} from "../../products/domain/productContext.js";
import { getDataSourceDefinition } from "../../dataSources/config/dataSourceRegistry.js";
import {
  layerSupportsCapability,
  PRODUCT_CORRECTIONS_LAYER_ID,
} from "../config/layerDefinitions.js";
import { getLayer } from "../core/layerRegistry.js";
import {
  createProductGraphicViewTarget,
  createProductPopupLocation,
} from "../search/productGraphicSearch.js";
import { isCurrentLayerGraphic } from "./productClickInteraction.js";

export function createMainMapProductNavigation({
  view,
  isGraphicAllowed = () => true,
  onBegin,
  warn = noticeWarning,
} = {}) {
  let current = null;
  let destroyed = false;

  function cancel(origin) {
    if (!current || (origin && current.origin !== origin)) return false;
    const { pending, animation, retirePresentation } = current;
    current = null;
    // A user, Locator or another view operation may already own the current animation.
    if (animation && view.animation === animation && animation.state === "running") {
      animation.stop();
    }
    retirePresentation?.();
    return pending;
  }

  function begin(origin) {
    cancel();
    const intent = { origin, pending: true, animation: null, retirePresentation: null };
    if (!destroyed) {
      current = intent;
      onBegin?.();
    }
    return {
      isCurrent: () => current === intent,
      isPending: () => current === intent && intent.pending,
      onRetire(retirePresentation) {
        if (current === intent && intent.pending) {
          intent.retirePresentation = retirePresentation;
        }
      },
      finish() {
        intent.pending = false;
        intent.retirePresentation = null;
      },
      async select(resolveResult, { onResolved, onUnavailable, onOpened } = {}) {
        try {
          if (current !== intent) return;
          const initial = validate(resolveResult(), { onUnavailable });
          if (!initial) return;
          onResolved?.(initial.result);
          if (!(await navigate(intent, initial.target, 450))) return;
          if (current !== intent) return;
          await new Promise((resolve) => window.requestAnimationFrame(resolve));
          if (current !== intent) return;

          const latest = validate(resolveResult());
          if (!latest) return;
          let graphic = initial.result.graphic;
          if (latest.result.graphic !== graphic) {
            // A committed refresh can publish one replacement while selection is pending.
            graphic = latest.result.graphic;
            if (!(await navigate(intent, latest.target, 0))) return;
            if (current !== intent) return;
          }

          const final = validate(resolveResult());
          if (current !== intent || final?.result.graphic !== graphic) return;
          const options = { features: [graphic], location: final.location };
          if (typeof view?.openPopup === "function") view.openPopup(options);
          else view?.popup?.open?.(options);
          if (current === intent) onOpened?.();
        } finally {
          intent.pending = false;
        }
      },
    };
  }

  function validate(result, { onUnavailable } = {}) {
    if (!result?.graphic) {
      warn(
        "Product no longer available",
        "The selected product could not be resolved from its active data source."
      );
      onUnavailable?.({ missing: true });
      return null;
    }
    if (!isGraphicAllowed(result.graphic, result.graphic.layer)) {
      warn(
        "Product hidden by filters",
        "Adjust the map filters to make this product visible before opening its popup."
      );
      onUnavailable?.({ missing: false });
      return null;
    }
    const target = createProductGraphicViewTarget(result.graphic);
    const location = createProductPopupLocation(result.graphic);
    if (
      !target ||
      target.isEmpty === true ||
      !location ||
      location.type !== "point" ||
      !Number.isFinite(location.x) ||
      !Number.isFinite(location.y)
    ) {
      warn("Product location unavailable", "The loaded product has no usable map location.");
      return null;
    }
    return { result, target, location };
  }

  async function navigate(intent, target, duration) {
    if (current !== intent) return false;
    const previousAnimation = view.animation;
    try {
      const navigation = view.goTo(target, { duration });
      // Only claim an animation exposed by this call, never one observed later.
      if (current === intent && view.animation !== previousAnimation) {
        intent.animation = view.animation;
      }
      await navigation;
      return true;
    } catch (error) {
      if (current === intent && error?.name !== "AbortError") {
        console.warn("[Product navigation] Failed to navigate to product", error);
      }
      return false;
    } finally {
      intent.animation = null;
    }
  }

  return {
    begin,
    cancel,
    cancelPending() {
      if (current?.pending) cancel();
    },
    destroy() {
      destroyed = true;
      cancel();
    },
  };
}

export function createCommittedProductResolver({
  productSearchIndex,
  registry,
  controller,
  mapAdapter,
}) {
  function resolveContext(result) {
    const graphic = result?.graphic;
    const layer = graphic?.layer;
    if (
      !layer ||
      getLayer(layer.customId) !== layer ||
      !isCurrentLayerGraphic(layer, graphic, { requireMembership: true }) ||
      !layerSupportsCapability(layer, "supportsProductSearch") ||
      !layerSupportsCapability(layer, "supportsPopup")
    ) {
      return null;
    }

    const context = resolveProductContext({ graphic });
    if (!context?.capabilities?.productSearch) return null;
    const identity = getProductContextIdentityKey(context);
    const declaredIdentity = graphic.attributes?.productIdentityKey;
    if (declaredIdentity != null && declaredIdentity !== identity) return null;

    if (isCompatibilityProductContext(context)) {
      return result.providerId === PRODUCT_CORRECTIONS_LAYER_ID &&
        result.sourceId === null &&
        !layer.appSourceId &&
        !layer.dataSourceId &&
        !layer.sourceId &&
        !layer.appSourceDefinition
        ? context
        : null;
    }
    const source = getDataSourceDefinition(registry, context.sourceId);
    const state = controller.getState(context.sourceId);
    return source &&
      declaredIdentity === identity &&
      result.sourceId === source.id &&
      layer.appSourceDefinition === source &&
      layer.appSourceId === source.id &&
      state?.enabled &&
      state.requestedEnabled &&
      mapAdapter.getSourceLayers(source.id).includes(layer)
      ? context
      : null;
  }

  return {
    resolveSearch(resultId) {
      const result = productSearchIndex.resolve(resultId);
      return resolveContext(result) ? result : null;
    },
    resolveCollection(item) {
      if (!item) return null;
      let match = null;
      const compatibility = item.sourceId === COMPATIBILITY_PRODUCT_SOURCE_ID;
      const candidates = productSearchIndex.findEntries(
        compatibility ? null : item.sourceId,
        (graphic) => compatibility || graphic.attributes?.productIdentityKey === item.id
      );
      for (const result of candidates) {
        const context = resolveContext(result);
        if (
          !context?.capabilities?.productCollection ||
          context.sourceId !== item.sourceId ||
          context.productKey !== item.productKey ||
          context.productType !== item.productType ||
          getProductContextIdentityKey(context) !== item.id
        ) {
          continue;
        }
        if (match) return null;
        match = result;
      }
      return match;
    },
  };
}
