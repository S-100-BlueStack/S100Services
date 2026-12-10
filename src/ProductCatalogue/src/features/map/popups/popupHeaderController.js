import { bindPopupActionHelp } from "./popupActionHelp.js";
import { addNotice } from "../../notices/state/noticeStore.js";
import { resolveGraphicStatusPresentation } from "../symbology/graphicStatusPresentation.js";
import {
  addProductCollectionProduct,
  hasProductCollectionProduct,
  removeProductCollectionProduct,
  subscribeProductCollection,
} from "../../productCollection/state/productCollectionStore.js";

import {
  mutatePopupHeaderCollection,
  reconcilePopupHeaderCollectionAction,
} from "./popupHeaderCollectionAction.js";
let currentFeatureId = null;
let headerMode = "default";
const collectionButtons = new WeakMap();

export function getProductCollectionHeaderButton(view) {
  const popup = view?.popup;
  if (!popup?.visible) return null;
  const entry = collectionButtons.get(popup);
  return entry?.feature === popup.selectedFeature && entry.button.isConnected ? entry.button : null;
}

export function applyHeaderColor(view, isCurrent = () => true) {
  if (!isCurrent()) return;
  if (isOverlapPickerPopup(view)) {
    resetHeaderColor(view, isCurrent);
    return;
  }

  const feature = view.popup.selectedFeature;

  if (!feature) {
    resetHeaderColor(view, isCurrent);
    return;
  }

  headerMode = "feature";

  const featureId = feature.attributes.id ?? feature.uid;
  currentFeatureId = featureId;

  waitForFeatureHeader(view, featureId, isCurrent);
}
export function resetHeaderColor(view, isCurrent = () => true) {
  if (!isCurrent()) return;
  if (view?.popup) collectionButtons.delete(view.popup);
  headerMode = "default";
  currentFeatureId = null;
  waitForDefaultHeader(view, isCurrent);
}

function waitForFeatureHeader(view, featureId, isCurrent, remainingFrames = 20) {
  if (!isCurrent()) return;
  const header = getPopupHeader(view);

  if (!header) {
    if (remainingFrames > 0) {
      requestAnimationFrame(() =>
        waitForFeatureHeader(view, featureId, isCurrent, remainingFrames - 1)
      );
    }

    return;
  }
  if (headerMode !== "feature" || currentFeatureId !== featureId || isOverlapPickerPopup(view)) {
    return;
  }

  const feature = view.popup.selectedFeature;

  if (!feature) {
    resetHeaderColor(view, isCurrent);
    return;
  }

  const attr = feature.attributes;
  const color = resolveGraphicStatusPresentation(feature).colors?.header ?? "#666";

  if (header.dataset.statusColor !== color) {
    header.style.backgroundColor = color;
    header.dataset.statusColor = color;
  }
  if (feature.layer?.appSourceDefinition?.popup?.readOnly) {
    removeCopyButton(header);
    ensureCollectionButton(header, feature, view);
    return;
  }
  ensureCollectionButton(header, feature, view);
  ensureCopyButton(header, attr.datasetName);
}

function waitForDefaultHeader(view, isCurrent, remainingFrames = 20) {
  if (!isCurrent()) return;
  const header = getPopupHeader(view);

  if (!header) {
    if (remainingFrames > 0) {
      requestAnimationFrame(() => waitForDefaultHeader(view, isCurrent, remainingFrames - 1));
    }

    return;
  }

  if (headerMode !== "default") {
    return;
  }
  // Feature popups set inline styles inside Calcite Shadow DOM. The picker must
  // remove those inline values so theme tokens can apply again.
  header.style.removeProperty("background-color");
  header.style.removeProperty("color");
  delete header.dataset.statusColor;

  removeCopyButton(header);
  removeCollectionButton(header);
}
function getPopupHeader(view) {
  const popupContainer =
    view.popup.container ??
    view.container?.querySelector(".esri-popup") ??
    document.querySelector(".esri-popup");

  if (!popupContainer) {
    return null;
  }
  const heading = popupContainer.querySelector(".esri-features__heading");
  const flowItem =
    heading?.closest("calcite-flow-item") ?? popupContainer.querySelector("calcite-flow-item");
  const panel =
    flowItem?.shadowRoot?.querySelector("calcite-panel") ??
    popupContainer.querySelector("calcite-panel");

  return panel?.shadowRoot?.querySelector(".header") ?? null;
}
function isOverlapPickerPopup(view) {
  const content = view.popup.content;
  return content instanceof Element && content.classList.contains("overlap-picker");
}

function isReviewOrAnalyzeRoute() {
  return (
    document.body.classList.contains("pc-analyze-route") ||
    document.body.classList.contains("pc-review-route")
  );
}

function getHeaderActions(header) {
  const actions = header.querySelector(".header-actions--end");

  if (!actions) {
    return null;
  }
  // Calcite hides the end-actions container when it has no slotted/default
  // actions. Header buttons are inserted into this internal container, so it
  // must be explicitly unhidden when we add our custom actions.
  actions.hidden = false;
  actions.removeAttribute("hidden");

  return actions;
}

function removeCopyButton(header) {
  removeHeaderButton(header, ".popup-copy-btn");
}
function removeCollectionButton(header) {
  removeHeaderButton(header, ".popup-product-collection-btn");
  removeHeaderButton(header, ".popup-analyze-collection-btn");
}

function removeHeaderButton(header, selector) {
  const btn = header.querySelector(selector);

  if (!btn) {
    return;
  }

  btn.cleanup?.();
  btn.popupHelp?.destroy();
  btn.remove();
}

function ensureCopyButton(header, datasetName) {
  const actions = getHeaderActions(header);

  if (!actions) {
    return;
  }
  let btn = actions.querySelector(".popup-copy-btn");

  if (!btn) {
    btn = document.createElement("calcite-action");
    btn.className = "popup-copy-btn";
    btn.icon = "copy-to-clipboard";
    btn.scale = "m";
    btn.setAttribute("aria-label", "Copy dataset name");
    btn.popupHelp = bindPopupActionHelp(btn, "Copy the product name.");
    btn.appearance = "transparent";

    actions.prepend(btn);

    btn.addEventListener("click", async () => {
      const datasetName = btn.dataset.datasetName;
      try {
        await navigator.clipboard.writeText(datasetName);
        addNotice({
          type: "success",
          message: "Dataset name copied",
          duration: 2000,
          storeInCenter: false,
        });
      } catch {
        addNotice({
          type: "danger",
          message: "Failed to copy dataset name",
          duration: 3000,
          storeInCenter: false,
        });
      }
    });
  }
  // Keep the copy action aligned with the currently selected feature.
  btn.dataset.datasetName = datasetName;
}

function ensureCollectionButton(header, feature, view) {
  reconcilePopupHeaderCollectionAction({
    feature,
    isReviewOrAnalyzeRoute: isReviewOrAnalyzeRoute(),
    onUnsupported: () => removeCollectionButton(header),
    onSupported: ({ datasetName, identityKey }) => {
      const actions = getHeaderActions(header);
      if (!actions) {
        removeCollectionButton(header);
        return;
      }

      let btn = actions.querySelector(".popup-product-collection-btn");

      if (!btn) {
        btn = document.createElement("calcite-action");
        btn.className = "popup-product-collection-btn";
        btn.scale = "m";
        btn.appearance = "transparent";
        btn.popupHelp = bindPopupActionHelp(btn);

        actions.prepend(btn);
        btn.addEventListener("click", () => {
          const result = mutatePopupHeaderCollection({
            feature: view.popup.selectedFeature,
            expectedDatasetName: btn.dataset.datasetName,
            expectedIdentityKey: btn.dataset.productIdentity,
            isReviewOrAnalyzeRoute: isReviewOrAnalyzeRoute(),
            hasProduct: hasProductCollectionProduct,
            addProduct: addProductCollectionProduct,
            removeProduct: removeProductCollectionProduct,
          });
          if (!result.handled) {
            removeCollectionButton(header);
            return;
          }

          if (result.removed) {
            addNotice({
              type: "info",
              message: `${result.datasetName} removed from collection`,
              duration: 2200,
              storeInCenter: false,
            });

            syncCollectionButtonState(btn);
            return;
          }
          if (result.addResult?.added) {
            addNotice({
              type: "success",
              message: `${result.datasetName} added to collection`,
              duration: 2200,
              storeInCenter: false,
            });
          } else if (result.addResult?.reason === "already-added") {
            addNotice({
              type: "info",
              message: `${result.datasetName} is already in the collection`,
              duration: 2200,
              storeInCenter: false,
            });
          } else {
            addNotice({
              type: "danger",
              message: "Selected product could not be added to collection",
              duration: 3000,
              storeInCenter: false,
            });
          }
          syncCollectionButtonState(btn);
        });

        btn.cleanup = subscribeProductCollection(() => {
          syncCollectionButtonState(btn);
        });
      }

      btn.dataset.datasetName = datasetName;
      btn.dataset.productIdentity = identityKey;
      syncCollectionButtonState(btn);
      collectionButtons.set(view.popup, { feature, button: btn });
    },
  });
}

function syncCollectionButtonState(btn) {
  const productIdentity = btn.dataset.productIdentity ?? btn.dataset.datasetName;
  const isSelected = hasProductCollectionProduct(productIdentity);
  const title = isSelected ? "Remove from collection" : "Add to collection";
  btn.icon = isSelected ? "check" : "graph-bar";
  btn.popupHelp?.update(
    title === "Remove from collection" ? "Remove from collection." : "Add to collection."
  );
  btn.text = title;
  btn.toggleAttribute("data-added", isSelected);
  btn.style.setProperty(
    "--calcite-action-background-color",
    isSelected ? "color-mix(in srgb, currentColor 12%, transparent)" : ""
  );
  btn.setAttribute("aria-label", title);
}
