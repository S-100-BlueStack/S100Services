import { getCollectionNavigationAvailability } from "../domain/productCollectionNavigation.js";
import { buildAnalyzeUrl } from "../../analyze/routing/analyzeRoute.js";
import { launchWorkspaceUrl } from "../../../app/routing/workspaceNavigation.js";
import { noticeError } from "../../notices/services/noticeService.js";
import { buildReviewUrl } from "../../review/routing/reviewRoute.js";
import {
  clearProductCollection,
  getProductCollectionSnapshot,
  removeProductCollectionProduct,
  subscribeProductCollection,
} from "../state/productCollectionStore.js";

export function initProductCollectionTray({
  root = document.body,
  getFallbackFocusTargets = () => [],
  onLocate,
} = {}) {
  const tray = document.createElement("section");
  tray.className = "pc-product-collection-tray";
  tray.hidden = true;
  tray.setAttribute("aria-label", "Product collection");
  tray.dataset.onboardingTarget = "product-collection";

  root.appendChild(tray);

  const unsubscribeCollection = subscribeProductCollection((snapshot) => {
    renderProductCollectionTray(tray, snapshot, { getFallbackFocusTargets, onLocate });
  });

  renderProductCollectionTray(tray, getProductCollectionSnapshot(), {
    getFallbackFocusTargets,
    onLocate,
  });

  return {
    element: tray,
    destroy() {
      unsubscribeCollection();
      tray.remove();
    },
  };
}

function renderProductCollectionTray(tray, snapshot, { getFallbackFocusTargets, onLocate }) {
  const previousFocus = captureCollectionFocus(tray);
  tray.replaceChildren();

  if (snapshot.count === 0) {
    tray.hidden = true;
  } else {
    tray.hidden = false;
    tray.appendChild(createHeader(snapshot));
    tray.appendChild(createProductList(snapshot.items, onLocate));
    tray.appendChild(createActions(snapshot.items));
  }

  if (previousFocus && canRestoreCollectionFocus(previousFocus.element)) {
    restoreCollectionFocus(tray, snapshot, previousFocus, getFallbackFocusTargets);
  }
}

function captureCollectionFocus(tray) {
  const element = document.activeElement;
  if (!element || !tray.contains?.(element)) return null;

  const { collectionLocateId, collectionRemoveId, collectionItemIndex } = element.dataset;
  if (collectionLocateId || collectionRemoveId) {
    return {
      element,
      kind: collectionLocateId ? "locate" : "remove",
      id: collectionLocateId ?? collectionRemoveId,
      index: Number(collectionItemIndex),
    };
  }
  if (element.dataset.collectionAction) {
    return { element, kind: "action", destination: element.dataset.collectionAction };
  }
  if (element.dataset.collectionClear !== undefined) {
    return { element, kind: "clear" };
  }
  return null;
}

function canRestoreCollectionFocus(previousElement) {
  // A synchronous blur handler can move focus to another live control. Never
  // override that decision or steal focus from an unrelated surface.
  const activeElement = document.activeElement;
  return (
    activeElement === previousElement ||
    activeElement === document.body ||
    !activeElement?.isConnected
  );
}

function restoreCollectionFocus(tray, snapshot, previousFocus, getFallbackFocusTargets) {
  const removeButtons = Array.from(
    tray.querySelectorAll(".pc-product-collection-tray__remove-button")
  );
  const actionButtons = Array.from(tray.querySelectorAll(".pc-product-collection-tray__action"));
  const clearButton = tray.querySelector(".pc-product-collection-tray__clear-button");

  let target = null;
  if (previousFocus.kind === "locate" || previousFocus.kind === "remove") {
    const buttons =
      previousFocus.kind === "locate"
        ? Array.from(tray.querySelectorAll(".pc-product-collection-tray__locate-button"))
        : removeButtons;
    target =
      buttons.find(
        ({ dataset }) =>
          (dataset.collectionLocateId ?? dataset.collectionRemoveId) === previousFocus.id
      ) ?? buttons[Math.min(previousFocus.index, buttons.length - 1)];
  } else if (previousFocus.kind === "action") {
    target = actionButtons.find(
      (button) => button.dataset.collectionAction === previousFocus.destination && !button.disabled
    );
  } else if (previousFocus.kind === "clear") {
    target = clearButton;
  }

  if (!target && snapshot.count > 0) {
    target = clearButton ?? removeButtons[0] ?? actionButtons.find((button) => !button.disabled);
  }

  if (snapshot.count === 0) {
    const fallbackTargets = getFallbackFocusTargets();
    const candidates = Array.isArray(fallbackTargets) ? fallbackTargets : [fallbackTargets];
    for (const [index, candidate] of candidates.entries()) {
      if (!isAvailableFocusTarget(candidate)) continue;
      // The map is the final fallback; a -1 tab stop gives it programmatic
      // focus without inserting an extra step into normal keyboard traversal.
      if (index === candidates.length - 1 && candidate.tabIndex < 0) {
        if (!candidate.hasAttribute("tabindex")) candidate.setAttribute("tabindex", "-1");
        candidate.dataset.collectionFocusFallback = "";
      }
      candidate.focus({ preventScroll: true });
      if (document.activeElement === candidate) break;
    }
    return;
  }

  if (isAvailableFocusTarget(target)) target.focus({ preventScroll: true });
}

function isAvailableFocusTarget(target) {
  return Boolean(
    target?.isConnected &&
    typeof target.focus === "function" &&
    !target.hidden &&
    !target.disabled &&
    target.getAttribute?.("aria-disabled") !== "true" &&
    !target.closest?.("[hidden]") &&
    (!target.getClientRects || target.getClientRects().length > 0)
  );
}

function createHeader(snapshot) {
  const header = document.createElement("div");
  header.className = "pc-product-collection-tray__header";

  const title = document.createElement("h2");
  title.className = "pc-product-collection-tray__title";
  title.textContent = "Collection";

  const count = document.createElement("span");
  count.className = "pc-product-collection-tray__count";
  count.textContent = `${snapshot.count} product${snapshot.count === 1 ? "" : "s"}`;

  title.appendChild(count);

  const clearButton = document.createElement("button");
  clearButton.type = "button";
  clearButton.className = "pc-product-collection-tray__clear-button";
  clearButton.textContent = "Clear";
  clearButton.title = "Clear collection";
  clearButton.dataset.collectionClear = "";
  clearButton.setAttribute("aria-label", "Clear collection");
  clearButton.addEventListener("click", () => {
    clearProductCollection();
  });

  header.append(title, clearButton);

  return header;
}

function createProductList(items, onLocate) {
  const list = document.createElement("div");
  list.className = "pc-product-collection-tray__list";
  list.setAttribute("role", "list");

  const nameCounts = new Map();
  for (const { datasetName } of items) {
    const label = datasetName.toLocaleLowerCase();
    nameCounts.set(label, (nameCounts.get(label) ?? 0) + 1);
  }
  for (const [index, item] of items.entries()) {
    const showSource = nameCounts.get(item.datasetName.toLocaleLowerCase()) > 1;
    list.appendChild(createProductItem(item, index, { onLocate, showSource }));
  }

  return list;
}

function createProductItem(item, index, { onLocate, showSource }) {
  const row = document.createElement("div");
  row.className = "pc-product-collection-tray__item";
  row.setAttribute("role", "listitem");

  const qualifiedName = `${item.datasetName} (${item.sourceLabel})`;
  const name = document.createElement("span");
  name.className = "pc-product-collection-tray__item-name";
  name.textContent = item.datasetName;

  const locateButton = document.createElement("button");
  locateButton.type = "button";
  locateButton.className = "pc-product-collection-tray__locate-button";
  locateButton.title = `Locate ${qualifiedName} on map`;
  locateButton.setAttribute("aria-label", locateButton.title);
  locateButton.dataset.collectionLocateId = item.id;
  locateButton.dataset.collectionItemIndex = String(index);
  const locateIcon = document.createElement("calcite-icon");
  locateIcon.icon = "pin-tear";
  locateIcon.scale = "s";
  locateIcon.className = "pc-product-collection-tray__locate-icon";
  locateIcon.setAttribute("aria-hidden", "true");
  locateButton.append(locateIcon, name);
  if (showSource) {
    const source = document.createElement("span");
    source.className = "pc-product-collection-tray__item-source";
    source.textContent = item.sourceLabel;
    locateButton.appendChild(source);
  }
  locateButton.addEventListener("click", () => {
    void onLocate?.(item.id);
  });

  const removeButton = document.createElement("button");
  removeButton.type = "button";
  removeButton.className = "pc-product-collection-tray__remove-button";
  removeButton.title = `Remove ${qualifiedName}`;
  removeButton.dataset.collectionRemoveId = item.id;
  removeButton.dataset.collectionItemIndex = String(index);
  removeButton.setAttribute("aria-label", removeButton.title);
  removeButton.addEventListener("click", () => {
    removeProductCollectionProduct(item.id);
  });

  row.append(locateButton, removeButton);

  return row;
}

function createActions(items) {
  const footer = document.createElement("div");
  footer.className = "pc-product-collection-tray__footer";

  for (const [destination, label, title] of [
    ["review", "Review", "Open Product Review in a new tab with the current collection"],
    ["analyze", "Analyze", "Open Analyze in a new tab with the current collection"],
  ]) {
    const availability = getCollectionNavigationAvailability(items, destination);
    footer.appendChild(
      createActionButton({
        label,
        destination,
        title: availability.reason ?? title,
        disabled: !availability.allowed,
        onClick: () => openProductCollection(destination),
      })
    );
  }

  return footer;
}

function createActionButton({ label, destination, title, disabled, onClick }) {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "pc-product-collection-tray__action";
  button.textContent = label;
  button.dataset.collectionAction = destination;
  button.title = title;
  button.disabled = disabled;
  button.setAttribute("aria-label", title);
  button.addEventListener("click", onClick);

  return button;
}

export function openProductCollection(
  destination,
  { getSnapshot = getProductCollectionSnapshot, ...navigationOptions } = {}
) {
  // Re-read at dispatch time: a previously rendered enabled action must not
  // launch a stale subset after an unsupported work unit enters the collection.
  const snapshot = getSnapshot();
  if (!getCollectionNavigationAvailability(snapshot.items, destination).allowed) return false;
  const datasetNames = snapshot.items.map((item) => item.datasetName);
  const url =
    destination === "review" ? buildReviewUrl(datasetNames) : buildAnalyzeUrl(datasetNames);
  return openCollectionUrl(
    url,
    destination,
    destination === "review" ? "Product Review page was blocked" : "Analyze page was blocked",
    navigationOptions
  );
}

export function openCollectionUrl(
  url,
  destinationRoute,
  errorTitle,
  { launch = launchWorkspaceUrl, showError = noticeError } = {}
) {
  if (!url) {
    showError(
      "Workspace link unavailable",
      "Product names containing commas cannot be shared in a workspace URL."
    );
    return false;
  }
  const result = launch(url, destinationRoute);

  if (!result.opened) {
    showError(errorTitle, "Allow popups for this site and try again.");
    return false;
  }

  return true;
}
