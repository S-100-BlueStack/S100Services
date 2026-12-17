import { showSessionJob } from "../../map/popups/sessionJobs.js";
import { startPackageMapPopupRefresh } from "../../map/popups/packageMapPopupRefresh.js";
import { createPackagePopupSnapshotSynchronization } from "../../map/popups/packagePopupSnapshot.js";
import { cleanupWhenDisconnected, createPopup } from "../../map/popups/createPopup.js";
import { resolveProductContext } from "../../products/domain/productContext.js";
import { createDatasetActionSession } from "../../map/popups/datasetActionSession.js";
import { confirmAction } from "../../../shared/ui/confirm/services/confirmService.js";
import { createPopupActionBar, updatePopupActionBar } from "../../map/popups/popupActionBar.js";
import { closePopupActionDropdown } from "../../map/popups/popupActionDropdown.js";

const readOnlyPopupSections = new WeakMap();
const datasetSessions = new WeakMap();

const DISPLAY_FIELDS = Object.freeze([
  Object.freeze({ fieldName: "sourceLabel", label: "Source" }),
  Object.freeze({ fieldName: "datasetName", label: "Product" }),
  Object.freeze({ fieldName: "edition", label: "Edition" }),
  Object.freeze({ fieldName: "update", label: "Update" }),
  Object.freeze({ fieldName: "status", label: "Status" }),
  Object.freeze({ fieldName: "displayScale", label: "Display scale" }),
]);

/**
 * Creates the source-aware popup used by registry-backed Product layers.
 * Standalone publication uses only its own dataset owner.
 */
export function createDataSourcePopupTemplate(source) {
  if (source.capabilities?.backendProductRefresh) return createPopup();
  return {
    title: source.popup?.readOnly ? source.label : `${source.label}: {datasetName}`,
    outFields: ["*"],
    content: ({ graphic } = {}) => createDataSourcePopupContent({ source, graphic }),
  };
}

export function refreshReadOnlyDataSourcePopup(graphic) {
  const section = readOnlyPopupSections.get(graphic)?.deref();
  if (!section?.isConnected) return;
  const fields = graphic.layer?.appSourceDefinition?.popup?.fields;
  if (!fields) return;
  section.replaceChildren();
  renderAttributeRows(section, graphic.attributes, fields);
  const session = datasetSessions.get(graphic);
  session?.render();
  void session?.refresh();
}

function createDataSourcePopupContent({ source, graphic }) {
  const attributes = graphic?.attributes ?? {};
  const container = document.createElement("div");
  container.className = "popup-container popup-container--with-action-bar";

  const section = document.createElement("div");
  section.className = "popup-section";
  renderAttributeRows(section, attributes, source.popup?.fields);
  if (source.popup?.readOnly) {
    container.className = "popup-container";
    if (
      source.normalizer?.type === "bathymetric-surface-aoi" &&
      source.enabledByConfiguration &&
      source.loader?.type === "http-json" &&
      graphic?.layer?.appSourceDefinition === source &&
      !attributes.isMock &&
      attributes.sourceId === source.id &&
      attributes.productIdentityKey &&
      attributes.datasetName &&
      document.body
    ) {
      container.className = "popup-container popup-container--with-action-bar";
      mountDatasetActions(container, section, graphic, attributes.datasetName);
    }
    container.appendChild(section);
    if (graphic && typeof graphic === "object") {
      // A closed popup's content must not be held for the lifetime of a map Graphic.
      readOnlyPopupSections.set(graphic, new WeakRef(section));
    }
    if (source.targetedStatus?.type === "package-detail" && document.body) {
      const context = resolveProductContext({ graphic });
      const snapshot = createPackagePopupSnapshotSynchronization({
        graphic,
        productContext: context,
        isConnected: () => container.isConnected,
      });
      let stopPolling;
      cleanupWhenDisconnected(
        container,
        () => stopPolling?.(),
        () => {
          if (!context || !snapshot.isCurrent()) return;
          stopPolling = startPackageMapPopupRefresh({
            sourceId: context.sourceId,
            datasetName: context.datasetName,
            isCurrent: snapshot.isCurrent,
          });
        }
      );
    }
    return container;
  }

  const context = resolveProductContext({ graphic, attributes });
  const actionBar = createPopupActionBar({
    graphic,
    attributes,
    productContext: context,
  });
  if (actionBar) {
    container.appendChild(actionBar);
    closeOwnedDropdownWhenDisconnected(container, actionBar);
  }
  container.appendChild(section);

  if (!context && import.meta.env?.DEV) {
    console.warn("[Data sources] Popup Product context resolution failed closed.", {
      sourceId: source.id,
      layerId: graphic?.layer?.customId,
    });
  }

  return container;
}

function renderAttributeRows(section, attributes, fields = DISPLAY_FIELDS) {
  let renderedRows = 0;

  for (const field of fields) {
    const value = readAttribute(attributes, field.fieldName);
    if (value === null || value === undefined || value === "") {
      continue;
    }

    const row = createAttributeRow(field.label, value);
    if (normalizeAttributeName(field.fieldName) === "status") {
      row.classList.add("popup-dataset-status");
    }
    section.appendChild(row);
    renderedRows += 1;
  }

  if (renderedRows === 0) {
    section.appendChild(createAttributeRow("Details", "No displayable attributes."));
  }
}

function createAttributeRow(label, value) {
  const row = document.createElement("div");
  row.className = "popup-row";

  const labelElement = document.createElement("span");
  labelElement.className = "popup-label";
  labelElement.textContent = label;

  const valueElement = document.createElement("span");
  valueElement.className = "popup-value";
  valueElement.textContent = String(value);

  row.append(labelElement, valueElement);
  return row;
}

function readAttribute(attributes, requestedName) {
  if (Object.hasOwn(attributes, requestedName)) {
    return attributes[requestedName];
  }

  const normalizedRequestedName = normalizeAttributeName(requestedName);
  for (const [name, value] of Object.entries(attributes)) {
    if (normalizeAttributeName(name) === normalizedRequestedName) {
      return value;
    }
  }

  return null;
}

function normalizeAttributeName(value) {
  return String(value ?? "")
    .replace(/[_\s-]/g, "")
    .toLowerCase();
}

function closeOwnedDropdownWhenDisconnected(container, actionBar) {
  let hasBeenConnected = container.isConnected;
  const observer = new MutationObserver(() => {
    if (container.isConnected) {
      hasBeenConnected = true;
      return;
    }
    if (!hasBeenConnected) {
      return;
    }

    if (actionBar.querySelector?.('[aria-expanded="true"]')) {
      closePopupActionDropdown();
    }
    observer.disconnect();
  });

  observer.observe(document.body, {
    childList: true,
    subtree: true,
  });

  requestAnimationFrame(() => {
    if (container.isConnected) {
      hasBeenConnected = true;
    }
  });
}

/** Uses the same popup controls for independent S-102 mutations without manufacturing an ENC package. */
function mountDatasetActions(container, section, graphic, datasetName) {
  datasetSessions.get(graphic)?.destroy();
  const source = graphic.layer?.appSourceDefinition;
  const layer = graphic.layer;
  const identity = graphic.attributes.productIdentityKey;
  const current = () =>
    container.isConnected &&
    graphic.layer === layer &&
    !graphic.attributes?.isMock &&
    graphic.attributes?.productIdentityKey === identity &&
    graphic.attributes?.sourceId === source.id &&
    (!layer.graphics ||
      Array.from(layer.graphics.toArray?.() ?? layer.graphics).includes(graphic)) &&
    graphic.attributes?.datasetName === datasetName &&
    graphic.layer?.appSourceDefinition === source &&
    graphic.visible !== false &&
    graphic.layer?.visible !== false;
  let bar;
  const session = createDatasetActionSession({
    datasetName,
    specification: "S-102",
    isCurrent: current,
    onChange: render,
  });

  function descriptors() {
    const primary = session.available("CatalogueDataset") ? "CatalogueDataset" : "Publish";
    return ["Hold", "Release", "Discard", primary].map((action) => ({
      id: `dataset-${action}`,
      operation: action,
      label:
        action === "CatalogueDataset"
          ? "Catalogue dataset"
          : action === "Publish"
            ? "Send"
            : action,
      icon:
        action === "Publish"
          ? "send"
          : action === "Discard"
            ? "x-circle"
            : action === "Release" || action === "CatalogueDataset"
              ? "play"
              : "pause",
      ariaLabel: action === "CatalogueDataset" ? "Catalogue dataset" : action,
      helpText:
        action === "CatalogueDataset"
          ? "Catalogue the accepted dataset in S-128 without sending it again."
          : `${action} this S-102 dataset.`,
      disabled: !session.available(action),
      disabledReason: "This action is unavailable right now.",
      controlKind: "live-package",
      isCurrent: current,
      onClick: async ({ anchorElement } = {}) => {
        if (!session.available(action)) return false;
        if (
          action === "Discard" &&
          !(await confirmAction({
            title: "Discard candidate?",
            message: "Discard this S-102 candidate? This cannot be undone.",
            confirmText: "Discard",
            anchorElement,
          }))
        )
          return false;
        return session.invoke(action);
      },
    }));
  }
  function render() {
    if (!current()) return;
    showSessionJob(section, session.jobIssue());
    if (bar) updatePopupActionBar(bar, { providedActions: descriptors() });
  }
  bar = createPopupActionBar({ providedActions: descriptors() });
  if (bar) container.appendChild(bar);
  let connected = false;
  const observer = new MutationObserver(check);
  let timer;
  function destroy() {
    observer.disconnect();
    clearInterval(timer);
    session.destroy();
    if (datasetSessions.get(graphic) === handle) datasetSessions.delete(graphic);
  }
  function check() {
    if (connected && !current()) return destroy();
    if (!connected && current()) {
      connected = true;
      void session.refresh();
      timer = setInterval(() => {
        if (!current()) destroy();
        else void session.tick();
      }, 15000);
    }
  }
  const handle = { destroy, refresh: session.refresh, render };
  datasetSessions.set(graphic, handle);
  observer.observe(document.body, { childList: true, subtree: true });
  check();
}
