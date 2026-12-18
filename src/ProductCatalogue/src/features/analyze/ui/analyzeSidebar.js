import { createHistoryActions } from "../../timeline/ui/historyAttempts.js";
import { createValidationFiles } from "../../validationViewer/ui/validationFiles.js";
import {
  appendWorkspaceDeliveries,
  appendWorkspaceHistory,
} from "../../timeline/ui/workspaceHistory.js";
import { appendIcEncReportViewerAction } from "../../icEncReportViewer/ui/icEncReportViewerAction.js";
import { appendValidationViewerAction } from "../../validationViewer/ui/validationViewerAction.js";
import { getStatusName } from "../../data/stores/statusStore.js";
import { createPackageStatusIndicator } from "../../../shared/ui/packageStatusIndicator.js";
import {
  formatElectronicProductStatus,
  resolveElectronicProductDisplayStatus,
} from "../../map/attributes/attributeDisplay.js";
import {
  captureWorkspaceTransferFocus,
  createWorkspaceTransferLink,
  restoreWorkspaceTransferFocus,
} from "../../../shared/ui/workspaceTransferLink.js";
import { applyProductStatusTone } from "../../../shared/ui/productStatusTone.js";
import "@esri/calcite-components/components/calcite-link";
import { createProductPickerForm } from "../../products/ui/productPicker.js";
import {
  getEnabledAnalyzeDatasetNames,
  normalizeAnalyzeDatasetItems,
} from "../domain/analyzeDatasetList.js";
import {
  createProductHistoryEventList,
  createProductHistoryStateMessage,
  createProductHistorySummary,
} from "../../timeline/ui/productHistoryRenderers.js";
import {
  captureAnalyzeReading,
  restoreAnalyzeFocus,
  restoreAnalyzeReading,
  uniqueAnalyzeReadingNodes,
} from "./analyzeReadingContinuity.js";

export function renderAnalyzeSidebar({
  datasetItems,
  datasetNames,
  products = [],
  loading = false,
  productCatalog = createEmptyProductCatalogState(),
  readingState = {},
}) {
  const panel = getOrCreateAnalyzePanel();
  const calcitePanel = panel.querySelector("calcite-panel");
  const content = panel.querySelector(".analyze-sidebar__content");
  const continuing = readingState.root === content;
  const previous = continuing ? captureAnalyzeReading(content) : null;
  const normalizedDatasetItems = normalizeAnalyzeDatasetItems(datasetItems ?? datasetNames);
  const enabledDatasetNames =
    datasetNames === undefined
      ? getEnabledAnalyzeDatasetNames(normalizedDatasetItems)
      : normalizeDatasetNames(datasetNames);
  const previousLoading = continuing && readingState.loading;
  const active = document.activeElement;
  const oldLoadingNode = continuing ? content.querySelector(".analyze-sidebar__loading") : null;
  const loadingHadFocus = previousLoading && active === oldLoadingNode;
  const productHadFocus =
    continuing && content.querySelector(".analyze-products")?.contains(active);
  if (!continuing) {
    // The page supplies a fresh owner on route/workspace replacement or disposal.
    content.replaceChildren();
    content.scrollTop = 0;
    content.scrollLeft = 0;
    readingState.root = content;
  }
  if (loading && !previousLoading) {
    readingState.pending = previous;
    readingState.pendingFocus = productHadFocus ? previous.focus : null;
  }

  calcitePanel.heading = "";
  calcitePanel.removeAttribute("heading");
  const manager = content.querySelector(".analyze-dataset-manager");
  const composition = JSON.stringify(normalizedDatasetItems);
  const replaceManager =
    !manager ||
    readingState.composition !== composition ||
    readingState.productCatalog !== productCatalog;
  const picker = replaceManager && continuing ? capturePickerInteraction(content) : null;
  const transferFocus =
    replaceManager && continuing
      ? captureWorkspaceTransferFocus(content, ".analyze-dataset-list__items")
      : null;
  if (replaceManager) {
    const next = createDatasetManager(normalizedDatasetItems, { loading, productCatalog });
    if (manager) manager.replaceWith(next);
    else content.prepend(next);
  } else {
    manager.setAttribute("aria-busy", String(loading));
  }
  readingState.composition = composition;
  readingState.productCatalog = productCatalog;

  const existingProducts = content.querySelector(".analyze-products");
  if (loading) {
    const next = createLoadingState(enabledDatasetNames);
    if (oldLoadingNode) {
      oldLoadingNode.textContent = next.textContent;
    } else if (existingProducts) {
      existingProducts.replaceWith(next);
    } else {
      content.appendChild(next);
    }
  } else {
    const next = createProductsContent(products, normalizedDatasetItems, existingProducts);
    if (!existingProducts) {
      if (oldLoadingNode) oldLoadingNode.replaceWith(next);
      else content.appendChild(next);
    }
  }

  // Only UI state crosses the full-loading boundary. Old cards and their report
  // actions are detached; newly published snapshots always render fresh data.
  const pending = !loading && previousLoading ? readingState.pending : null;
  restoreAnalyzeReading(content, previous, pending, {
    preferCurrentViewport: Boolean(previousLoading && manager?.contains(active)),
  });
  restorePickerInteraction(content, picker);
  restoreWorkspaceTransferFocus(content, ".analyze-dataset-list__items", transferFocus);
  if (loading && productHadFocus && document.activeElement === document.body) {
    content.querySelector(".analyze-sidebar__loading")?.focus({ preventScroll: true });
  } else if (!loading && loadingHadFocus) {
    restoreAnalyzeFocus(content, readingState.pendingFocus);
  } else {
    restoreAnalyzeFocus(content, previous?.focus, { fallback: !loading });
  }
  readingState.loading = loading;
  if (!loading) {
    readingState.pending = null;
    readingState.pendingFocus = null;
  }
}

function capturePickerInteraction(content) {
  const form = content.querySelector(".pc-product-picker");
  const input = form?.querySelector(".pc-product-picker__input");
  if (!input) return null;
  const committed =
    form.dataset.productPickerCommitted === "true" ||
    input.dataset.productPickerSuppressResults === "true";
  return {
    value: committed ? "" : input.value,
    selectionStart: committed ? 0 : input.selectionStart,
    selectionEnd: committed ? 0 : input.selectionEnd,
    selectionDirection: committed ? "none" : input.selectionDirection,
    focused: form.contains(document.activeElement),
    committed,
    resultsDismissed: !committed && input.dataset.productPickerResultsDismissed === "true",
  };
}

function restorePickerInteraction(content, interaction) {
  if (!interaction) return;
  const input = content.querySelector(".pc-product-picker__input");
  if (!input) return;
  input.value = interaction.value;
  input.setSelectionRange(
    interaction.selectionStart,
    interaction.selectionEnd,
    interaction.selectionDirection
  );
  // Selection is dispatched synchronously by the picker. Its former option or
  // input may have been detached before the handler returns.
  if (interaction.focused && document.activeElement === document.body) {
    // Keep a committed picker selection closed across composition and catalogue
    // replacements; restoring focus must not cover the Products list again.
    if (interaction.committed) {
      input.dataset.productPickerSuppressResults = "true";
    } else if (interaction.resultsDismissed) {
      input.dataset.productPickerResultsDismissed = "true";
    }
    input.focus({ preventScroll: true });
  }
}

function readingKey(parent, role, ...parts) {
  return parent ? JSON.stringify([parent, role, ...parts]) : null;
}

function markReadingKey(element, key, { scroll = false } = {}) {
  if (!key) return;
  element.setAttribute("data-analyze-reading-key", key);
  if (scroll) element.setAttribute("data-analyze-reading-scroll", "");
}

function productReadingKey(product) {
  const packageUnit = product.workUnit?.kind === "package";
  const identity = packageUnit ? product.workUnit.identityKey : product.productContext?.identityKey;
  // A display name, missing source context or member position cannot establish ownership.
  return identity ? JSON.stringify([packageUnit ? "package" : "product", identity]) : null;
}

function reportReadingKey(parent, report) {
  const artifact = report.raw;
  // Compatibility inline reports can have index-generated IDs. Restore individual
  // report state only for exact, typed stored artifacts, never by title or index.
  if (
    !artifact?.id ||
    (!artifact.trackId && !artifact.candidateId) ||
    !artifact.datasetName ||
    !artifact.productSpecification ||
    !artifact.kind ||
    !report.url ||
    artifact.url !== report.url
  ) {
    return null;
  }
  return readingKey(
    parent,
    "artifact",
    artifact.id,
    artifact.candidateId ?? artifact.trackId,
    artifact.revisionId,
    artifact.datasetName,
    artifact.productSpecification,
    artifact.kind,
    report.url
  );
}

function getOrCreateAnalyzePanel() {
  const existingPanel = document.getElementById("analyze-sidebar-panel");

  if (existingPanel) {
    return existingPanel;
  }

  const shell = document.querySelector("calcite-shell");
  if (!shell) {
    throw new Error("Unable to create analyze sidebar because calcite-shell was not found.");
  }

  const shellPanel = document.createElement("calcite-shell-panel");
  shellPanel.id = "analyze-sidebar-panel";
  shellPanel.slot = "panel-start";
  shellPanel.position = "start";
  shellPanel.width = "m";

  const panel = document.createElement("calcite-panel");
  panel.setAttribute("role", "region");
  panel.setAttribute("aria-label", "Analyze workspace");

  const content = document.createElement("div");
  content.className = "analyze-sidebar__content pc-scrollbar";
  panel.appendChild(content);
  shellPanel.appendChild(panel);
  shell.appendChild(shellPanel);

  return shellPanel;
}

function createDatasetManager(datasetItems, { loading, productCatalog }) {
  const container = document.createElement("section");
  container.className = "analyze-dataset-manager";
  container.setAttribute("aria-label", "Analyze products");
  container.setAttribute("aria-busy", loading ? "true" : "false");

  container.appendChild(createDatasetAddForm(productCatalog, datasetItems));
  container.appendChild(createDatasetList(datasetItems));

  return container;
}

function createWorkspaceRefreshButton(datasetItems) {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "analyze-products__action-button analyze-workspace-refresh";
  markReadingKey(button, "workspace-refresh");
  button.title = "Refresh selected products' metadata";
  button.setAttribute(
    "aria-label",
    "Refresh Product metadata, History, and validation content in this Analyze workspace"
  );
  button.disabled = !datasetItems.some((item) => item.enabled);

  const icon = document.createElement("calcite-icon");
  icon.icon = "refresh";
  icon.scale = "s";
  icon.setAttribute("aria-hidden", "true");
  button.appendChild(icon);

  button.addEventListener("click", () => {
    button.dispatchEvent(new CustomEvent("pc-analyze-refresh", { bubbles: true }));
  });
  return button;
}
function createDatasetAddForm(productCatalog, datasetItems) {
  return createProductPickerForm({
    id: "analyze-dataset-input",
    eventName: "pc-analyze-dataset-add",
    labelText: "Add product",
    showLabel: false,
    placeholder: "Search or type product name",
    showDefaultHelp: false,
    overlayResults: true,
    suppressResultsOnCommit: true,
    products: productCatalog.products,
    excludedProductNames: datasetItems.map((item) => item.name),
    loading: productCatalog.loading,
    error: productCatalog.error,
    requireCatalogMatch: true,
    className: "analyze-dataset-form",
  });
}
function createDatasetList(datasetItems) {
  const details = document.createElement("details");
  details.className = "analyze-dataset-list";
  markReadingKey(details, "dataset-list");
  details.open = true;

  const enabledCount = datasetItems.filter((item) => item.enabled).length;
  const summary = document.createElement("summary");
  summary.className = "analyze-dataset-list__summary";

  const title = document.createElement("span");
  title.className = "analyze-dataset-list__title";
  title.textContent = "Products";
  const count = document.createElement("span");
  count.className = "analyze-dataset-list__count";
  count.textContent =
    datasetItems.length === 0 ? "0 products" : `${enabledCount}/${datasetItems.length} enabled`;

  summary.appendChild(title);
  summary.appendChild(count);

  const content = document.createElement("div");
  content.className = "analyze-dataset-list__content";
  if (datasetItems.length === 0) {
    const empty = document.createElement("p");
    empty.className = "analyze-dataset-list__empty";
    empty.textContent = "No products added.";
    content.appendChild(empty);
  } else {
    const transfer = createWorkspaceTransferLink({
      destination: "review",
      datasetNames: datasetItems.map((item) => item.name),
    });
    if (transfer) content.appendChild(transfer);

    const list = document.createElement("div");
    list.className = "analyze-dataset-list__items";
    list.classList.add("pc-scrollbar");
    list.setAttribute("role", "list");
    markReadingKey(list, "dataset-list-scroll", { scroll: true });

    for (const datasetItem of datasetItems) {
      list.appendChild(createDatasetListItem(datasetItem));
    }
    content.appendChild(list);
  }

  details.appendChild(summary);
  details.appendChild(content);

  return details;
}

function createDatasetListItem(datasetItem) {
  const item = document.createElement("div");
  item.className = "analyze-dataset-list__item";
  item.setAttribute("role", "listitem");

  if (!datasetItem.enabled) {
    item.classList.add("is-disabled");
  }

  const toggleLabel = document.createElement("label");
  toggleLabel.className = "analyze-dataset-list__item-toggle";
  const checkbox = document.createElement("input");
  checkbox.type = "checkbox";
  checkbox.checked = datasetItem.enabled;
  markReadingKey(checkbox, readingKey("dataset-list", "enable", datasetItem.id));
  checkbox.setAttribute("aria-label", `Enable ${datasetItem.name}`);

  const name = document.createElement("span");
  name.className = "analyze-dataset-list__item-name";
  name.textContent = datasetItem.name;
  const removeButton = document.createElement("button");
  removeButton.type = "button";
  removeButton.className = "analyze-dataset-list__remove-button";
  removeButton.title = `Remove ${datasetItem.name}`;
  markReadingKey(removeButton, readingKey("dataset-list", "remove", datasetItem.id));
  removeButton.setAttribute("aria-label", `Remove ${datasetItem.name}`);

  checkbox.addEventListener("change", () => {
    dispatchAnalyzeDatasetToggle(item, datasetItem.id, checkbox.checked);
  });
  removeButton.addEventListener("click", () => {
    dispatchAnalyzeDatasetRemove(item, datasetItem.id);
  });

  toggleLabel.appendChild(checkbox);
  toggleLabel.appendChild(name);
  item.appendChild(toggleLabel);
  const transfer = createWorkspaceTransferLink({
    destination: "review",
    datasetNames: [datasetItem.name],
    productId: datasetItem.id,
  });
  if (transfer) item.appendChild(transfer);
  item.appendChild(removeButton);

  return item;
}

function createLoadingState(datasetNames) {
  const container = document.createElement("div");
  container.className = "analyze-sidebar__loading";
  container.tabIndex = -1;
  container.setAttribute("role", "status");
  if (datasetNames.length === 0) {
    container.textContent = "Enable or add a product to load analysis.";
    return container;
  }

  container.textContent = `Loading analysis for ${datasetNames.join(", ")}...`;
  return container;
}

// The DOM is the owner of the last rendered snapshot. Weak references do not
// retain removed cards or make a second Product data cache.
const renderedProducts = new WeakMap();

function createProductsContent(products, datasetItems, existing = null) {
  const container = existing ?? document.createElement("div");
  container.className = "analyze-products";
  const previousActions = container.querySelector(".analyze-products__actions");
  const hasCollapseControls = Boolean(
    previousActions?.querySelector('[data-analyze-reading-key="open-all"]')
  );
  if (!previousActions || hasCollapseControls !== products.length > 0) {
    const actions = createProductCollapseControls(container, datasetItems, {
      showCollapseControls: products.length > 0,
    });
    if (previousActions) previousActions.replaceWith(actions);
    else container.prepend(actions);
  } else {
    previousActions.querySelector(".analyze-workspace-refresh").disabled = !datasetItems.some(
      (item) => item.enabled
    );
  }

  let list = container.querySelector(".analyze-products__list");
  const empty = container.querySelector(".analyze-sidebar__empty");
  if (products.length === 0) {
    list?.remove();
    if (!empty) {
      const message = document.createElement("p");
      message.className = "analyze-sidebar__empty";
      message.textContent = "No products were loaded.";
      container.appendChild(message);
    }
    return container;
  }
  empty?.remove();
  if (!list) {
    list = document.createElement("div");
    list.className = "analyze-products__list";
    container.appendChild(list);
  }

  const previous = uniqueAnalyzeReadingNodes(list.children);
  const keys = products.map(productReadingKey);
  const counts = new Map();
  for (const key of keys) counts.set(key, (counts.get(key) ?? 0) + 1);
  const next = products.map((product, index) => {
    const key = counts.get(keys[index]) === 1 ? keys[index] : null;
    const old = key ? previous.get(key) : null;
    // The page publishes immutable replacements. Reuse only the exact accepted
    // object, not a name, edition, partial comparison or inferred report identity.
    if (old && renderedProducts.get(old) === product) return old;
    const card = createProductCard(product, key);
    renderedProducts.set(card, product);
    return card;
  });
  const retained = new Set(next);
  for (const card of [...list.children]) {
    if (!retained.has(card)) card.remove();
  }
  // Avoid detaching unchanged cards when an unrelated sibling is replaced.
  for (const [index, card] of next.entries()) {
    if (list.children[index] !== card) list.insertBefore(card, list.children[index] ?? null);
  }
  return container;
}

function createProductCollapseControls(
  container,
  datasetItems,
  { showCollapseControls = true } = {}
) {
  const actions = document.createElement("div");
  actions.className = "analyze-products__actions";
  actions.appendChild(createWorkspaceRefreshButton(datasetItems));

  if (!showCollapseControls) {
    return actions;
  }

  const openAllButton = document.createElement("button");
  openAllButton.type = "button";
  openAllButton.className = "analyze-products__action-button";
  openAllButton.textContent = "Open all";
  markReadingKey(openAllButton, "open-all");
  const collapseAllButton = document.createElement("button");
  collapseAllButton.type = "button";
  collapseAllButton.className = "analyze-products__action-button";
  collapseAllButton.textContent = "Collapse all";
  markReadingKey(collapseAllButton, "collapse-all");

  openAllButton.addEventListener("click", () => {
    setProductCardsOpen(container, true);
  });

  collapseAllButton.addEventListener("click", () => {
    setProductCardsOpen(container, false);
  });

  actions.appendChild(openAllButton);
  actions.appendChild(collapseAllButton);
  return actions;
}

function setProductCardsOpen(container, open) {
  const cards = container.querySelectorAll(".analyze-product-card");

  for (const card of cards) {
    card.open = open;
  }
}

function createProductCard(product, key = null) {
  const statusObservation = product.memberKey ? product.memberStatusObservation : product;
  const { status: productStatus, errorMessage } = statusObservation ?? {};

  const card = document.createElement("details");
  card.className = "analyze-product-card";
  markReadingKey(card, key);
  card.open = true;

  const summary = document.createElement("summary");
  summary.className = "analyze-product-card__summary";
  const title = document.createElement("span");
  title.className = "analyze-product-card__title";
  title.textContent = product.datasetName;

  summary.appendChild(title);
  if (product.workUnit?.kind === "package") {
    summary.classList.add("analyze-product-card__summary--package");
    summary.appendChild(
      createPackageStatusIndicator(product.displayPackageStatus, product.packageLabel)
    );
  } else {
    const status = document.createElement("span");
    status.className = "analyze-product-card__status";
    if (product.lifecycleLabel) {
      status.textContent = product.lifecycleLabel;
      applyProductStatusTone(status, productStatus, { errorMessage });
    } else if (product.memberKey || product.productContext?.capabilities?.backendProductRefresh) {
      const rawStatus = product.memberKey ? productStatus : product.productStatusForDisplay;
      status.textContent = formatElectronicProductStatus(rawStatus);
      applyProductStatusTone(status, resolveElectronicProductDisplayStatus(rawStatus), {
        errorMessage,
      });
    } else {
      status.textContent = getStatusName(productStatus) ?? "Unknown";
      applyProductStatusTone(status, productStatus, { errorMessage });
    }
    summary.appendChild(status);
  }

  const content = document.createElement("div");
  content.className = "analyze-product-card__content";

  if (product.workspaceLoadState === "failed") {
    content.appendChild(
      createProductHistoryStateMessage({
        title: "Product could not be loaded",
        message: product.loadError ?? `Workspace data for ${product.datasetName} is unavailable.`,
      })
    );
    card.append(summary, content);
    return card;
  }

  if (product.members) {
    for (const member of product.members) {
      const memberIdentity = member.productContext?.identityKey;
      const memberKey =
        memberIdentity && member.memberKey
          ? readingKey(key, "member", member.memberKey, memberIdentity)
          : null;
      const section = createProductCard(member, memberKey);
      section.classList.add("analyze-package-member");
      section.querySelector(".analyze-product-card__title").textContent =
        `${member.memberLabel} · ${member.datasetName}`;
      content.appendChild(section);
    }
    card.append(summary, content);
    return card;
  }

  const rows = document.createElement("div");
  rows.className = "analyze-product-card__rows";
  rows.appendChild(createInfoRow("Edition", product.edition));
  if (
    !product.lifecycleLabel ||
    (hasText(product.issueDate) && String(product.issueDate).trim() !== "-")
  )
    rows.appendChild(createInfoRow("Issue date", product.issueDate));

  if (errorMessage) {
    rows.appendChild(createInfoRow("Message", errorMessage));
  }
  if (product.loadError) {
    rows.appendChild(createInfoRow("Load warning", product.loadError));
  }

  content.appendChild(rows);
  if (product.extraDownloads?.length) {
    content.appendChild(
      createHistoryActions({ files: product.extraDownloads }, product.datasetName)
    );
  }
  const icEnc = createXmlBlock(
    product.xml,
    product.contentAvailability?.icEncReports,
    product.icEncReports,
    product.icEncError,
    product.datasetName,
    readingKey(key, "ic-enc")
  );
  if (product.history?.deliveries) appendWorkspaceDeliveries(icEnc, product.history);
  content.appendChild(icEnc);
  if (product.lifecycleLabel && product.validationArtifacts?.length) {
    const validation = document.createElement("details");
    validation.className = "analyze-internal-validation";
    validation.open = true;
    markReadingKey(validation, readingKey(key, "validation"));
    const heading = document.createElement("summary");
    const count = product.validationArtifacts.length;
    heading.textContent = `Internal validation · ${count} ${count === 1 ? "file" : "files"}`;
    validation.append(heading, createValidationFiles(product));
    content.appendChild(validation);
  } else {
    content.appendChild(
      createInternalValidationReportsBlock(
        product.internalValidationReports,
        product.contentAvailability?.internalValidation,
        product.datasetName,
        readingKey(key, "validation")
      )
    );
  }
  content.appendChild(createHistoryBlock(product, readingKey(key, "history")));

  card.appendChild(summary);
  card.appendChild(content);

  return card;
}
function createInfoRow(label, value) {
  const row = document.createElement("div");
  row.className = "analyze-info-row";

  const labelElement = document.createElement("span");
  labelElement.className = "analyze-info-row__label";
  labelElement.textContent = label;

  const valueElement = document.createElement("span");
  valueElement.className = "analyze-info-row__value";
  valueElement.textContent = value ?? "-";

  row.appendChild(labelElement);
  row.appendChild(valueElement);

  return row;
}
function createXmlBlock(
  xml,
  availability = null,
  reports = [],
  error = null,
  datasetName = null,
  key = null
) {
  const details = document.createElement("details");
  details.className = "analyze-xml";
  markReadingKey(details, key);
  const validReports = Array.isArray(reports) ? reports : [];
  const hasXml = hasText(xml);
  details.open = hasXml || validReports.length > 0;

  const summary = document.createElement("summary");
  summary.textContent = validReports.length ? `IC-ENC (${validReports.length})` : "IC-ENC";
  details.appendChild(summary);
  if (validReports.length > 0) {
    const content = document.createElement("div");
    content.className = "analyze-internal-validation__content";
    markReadingKey(content, readingKey(key, "scroll"), { scroll: true });
    if (validReports.length > 1) {
      content.classList.add("analyze-internal-validation__content--scrollable", "pc-scrollbar");
      content.setAttribute("role", "region");
      summary.id = `pc-analyze-validation-scroll-label-${++nextValidationScrollLabelId}`;
      content.setAttribute("aria-labelledby", summary.id);
      content.tabIndex = 0;
    }
    for (const [index, report] of validReports.entries()) {
      content.appendChild(
        createInternalValidationReport(
          report,
          index,
          "Download IC-ENC report",
          true,
          availability?.implemented && availability.loaderId === "electronic-artifacts"
            ? datasetName
            : null,
          reportReadingKey(key, report)
        )
      );
    }
    details.appendChild(content);
    return details;
  }
  if (!hasXml) {
    details.appendChild(
      createInternalValidationStateMessage({
        asValidation: false,
        title: error ? "IC-ENC reports could not be loaded" : "No IC-ENC reports found",
        message: error || "No IC-ENC reports were returned for this product.",
      })
    );
    return details;
  }
  // Compatibility sources may still supply report XML instead of artifact links.
  const pre = document.createElement("pre");
  markReadingKey(pre, readingKey(key, "xml-scroll"), { scroll: true });
  const code = document.createElement("code");
  code.textContent = formatXml(xml);
  pre.appendChild(code);
  details.appendChild(pre);
  return details;
}

let nextValidationScrollLabelId = 0;

function createInternalValidationReportsBlock(
  reports = [],
  availability = null,
  datasetName = null,
  key = null
) {
  const details = document.createElement("details");
  details.className = "analyze-internal-validation";
  markReadingKey(details, key);

  const validReports = Array.isArray(reports) ? reports : [];
  const hasReports = validReports.length > 0;
  details.open = hasReports;
  const summary = document.createElement("summary");
  summary.textContent = hasReports
    ? `Internal validation (${validReports.length})`
    : "Internal validation";

  const content = document.createElement("div");
  content.className = "analyze-internal-validation__content";
  markReadingKey(content, readingKey(key, "scroll"), { scroll: true });
  if (validReports.length > 1) {
    content.classList.add("analyze-internal-validation__content--scrollable", "pc-scrollbar");
    content.setAttribute("role", "region");
    summary.id = `pc-analyze-validation-scroll-label-${++nextValidationScrollLabelId}`;
    content.setAttribute("aria-labelledby", summary.id);
    content.tabIndex = 0;
  }
  if (!hasReports) {
    content.appendChild(
      createInternalValidationStateMessage({
        title:
          availability?.implemented === false
            ? "Internal validation not available"
            : "No validation reports found",
        message:
          availability?.implemented === false
            ? (availability.availabilityReason ??
              "Internal validation is not supported for this source.")
            : "No validation reports were returned for this product.",
      })
    );
    details.append(summary, content);
    return details;
  }

  for (const [index, report] of validReports.entries()) {
    content.appendChild(
      createInternalValidationReport(
        report,
        index,
        undefined,
        false,
        datasetName,
        reportReadingKey(key, report)
      )
    );
  }
  details.append(summary, content);
  return details;
}

function createInternalValidationReport(
  report,
  index,
  downloadLabel = "Download validation file",
  isIcEnc = false,
  datasetName = null,
  key = null
) {
  const details = document.createElement("details");
  details.className = "analyze-internal-validation__report";
  markReadingKey(details, key);
  details.open = true;

  const summary = document.createElement("summary");
  summary.className = "analyze-internal-validation__report-summary";
  const title = document.createElement("span");
  title.className = "analyze-internal-validation__report-title";
  title.textContent = report.title || `Internal validation report ${index + 1}`;

  const status = document.createElement("span");
  status.className = "analyze-internal-validation__report-status";
  status.textContent = report.status || "available";

  summary.append(title, status);
  const content = document.createElement("div");
  content.className = "analyze-internal-validation__report-content";

  const metadataRows = createInternalValidationReportMetadata(report, isIcEnc);

  if (metadataRows.length > 0) {
    const metadata = document.createElement("div");
    metadata.className = "analyze-internal-validation__metadata";
    metadata.append(...metadataRows);
    content.appendChild(metadata);
  }
  if (hasText(report.summary)) {
    const summaryText = document.createElement("p");
    summaryText.className = "analyze-internal-validation__summary-text";
    summaryText.textContent = report.summary;
    content.appendChild(summaryText);
  }
  if (report.url) {
    const link = document.createElement("calcite-link");
    link.href = report.url;
    markReadingKey(link, readingKey(key, "download"));
    link.textContent = downloadLabel;
    link.download = report.title || "";
    if (isIcEnc && datasetName && report.raw?.kind === "IcEncReport") {
      const actions = document.createElement("div");
      actions.className = "pc-validation-report-actions";
      actions.appendChild(link);
      appendIcEncReportViewerAction(actions, report.raw, datasetName, report.url);
      if (key && actions.lastElementChild?.tagName === "BUTTON") {
        markReadingKey(actions.lastElementChild, readingKey(key, "preview"));
      }
      content.appendChild(actions);
    } else if (!isIcEnc && datasetName && /\.vld$/i.test(report.raw?.fileName ?? "")) {
      const actions = document.createElement("div");
      actions.className = "pc-validation-report-actions";
      actions.appendChild(link);
      appendValidationViewerAction(actions, report.raw, datasetName);
      if (key && actions.lastElementChild?.tagName === "BUTTON") {
        markReadingKey(actions.lastElementChild, readingKey(key, "preview"));
      }
      content.appendChild(actions);
    } else {
      content.appendChild(link);
    }
  }
  if (hasReportContent(report.content)) {
    const pre = document.createElement("pre");
    markReadingKey(pre, readingKey(key, "content-scroll"), { scroll: true });
    const code = document.createElement("code");
    code.textContent = formatInternalValidationReportContent(report);
    pre.appendChild(code);
    content.appendChild(pre);
  } else if (!report.url && !hasText(report.summary)) {
    content.appendChild(
      createInternalValidationStateMessage({
        title: "Report content unavailable",
        message: "The report metadata was returned, but no report content was included.",
      })
    );
  }
  details.append(summary, content);
  return details;
}

function createInternalValidationReportMetadata(report, isIcEnc = false) {
  const rows = [];

  if (hasText(report.source)) {
    rows.push(createInternalValidationMetadataItem("Source", report.source));
  }

  if (hasText(report.generatedAt)) {
    rows.push(
      createInternalValidationMetadataItem(isIcEnc ? "Stored" : "Generated", report.generatedAt)
    );
  }

  if (isIcEnc && hasText(report.raw?.revisionId)) {
    rows.push(createInternalValidationMetadataItem("Revision ID", report.raw.revisionId));
  }

  if (hasText(report.format)) {
    rows.push(createInternalValidationMetadataItem("Format", report.format.toUpperCase()));
  }
  return rows;
}

function createInternalValidationMetadataItem(label, value) {
  const item = document.createElement("div");
  item.className = "analyze-internal-validation__metadata-item";

  const labelElement = document.createElement("span");
  labelElement.className = "analyze-internal-validation__metadata-label";
  labelElement.textContent = label;
  const valueElement = document.createElement("span");
  valueElement.className = "analyze-internal-validation__metadata-value";
  valueElement.textContent = value;

  item.append(labelElement, valueElement);

  return item;
}

function createInternalValidationStateMessage({ title, message, asValidation = true }) {
  const container = document.createElement("div");
  container.className = asValidation
    ? "analyze-report-state analyze-internal-validation__state"
    : "analyze-report-state";
  const titleElement = document.createElement("h3");
  titleElement.className = asValidation
    ? "analyze-report-state__title analyze-internal-validation__state-title"
    : "analyze-report-state__title";
  titleElement.textContent = title;

  const messageElement = document.createElement("p");
  messageElement.className = asValidation
    ? "analyze-report-state__message analyze-internal-validation__state-message"
    : "analyze-report-state__message";
  messageElement.textContent = message;

  container.append(titleElement, messageElement);

  return container;
}
function createHistoryBlock(product, key = null) {
  const details = document.createElement("details");
  details.className = "analyze-history";
  markReadingKey(details, key);

  const summary = document.createElement("summary");
  summary.textContent = "History";

  const content = document.createElement("div");
  content.className = "analyze-history__content";
  if (product.historyError) {
    content.append(
      createHistoryState({
        title: "History could not be loaded",
        message: product.historyError,
      })
    );
    details.append(summary, content);
    return details;
  }
  if (!product.history) {
    content.append(
      createHistoryState({
        title: "History unavailable",
        message: `History for ${product.datasetName} was not loaded.`,
      })
    );
    details.append(summary, content);
    return details;
  }
  if (!product.history.endpointAvailable) {
    content.append(
      createHistoryState({
        title: "History unavailable",
        message:
          product.history.availabilityReason ??
          `Product History is not available for ${product.sourceLabel ?? "this source"} yet.`,
      })
    );
    details.append(summary, content);
    return details;
  }
  if (product.history.events.length === 0) {
    content.append(
      createHistoryState({
        title: "No historical changes found",
        message: "No history events were returned for this product.",
      })
    );
  } else {
    content.appendChild(createProductHistorySummary(product.history));
    content.appendChild(
      createProductHistoryEventList(
        product.history.events,
        product.history.attempts ? createHistoryActions : undefined
      )
    );
  }
  if (product.history.attempts) appendWorkspaceHistory(content, product.history);
  details.append(summary, content);

  return details;
}
function createHistoryState(options) {
  const state = createProductHistoryStateMessage(options);
  state.classList.add("analyze-report-state");
  return state;
}

function normalizeDatasetNames(datasetNames) {
  return normalizeAnalyzeDatasetItems(datasetNames).map((item) => item.name);
}

function dispatchAnalyzeDatasetToggle(target, id, enabled) {
  target.dispatchEvent(
    new CustomEvent("pc-analyze-dataset-toggle", {
      bubbles: true,
      detail: {
        id,
        enabled,
      },
    })
  );
}
function dispatchAnalyzeDatasetRemove(target, id) {
  target.dispatchEvent(
    new CustomEvent("pc-analyze-dataset-remove", {
      bubbles: true,
      detail: {
        id,
      },
    })
  );
}
function formatInternalValidationReportContent(report) {
  if (report.format === "json" || isJsonLike(report.content)) {
    try {
      return JSON.stringify(
        typeof report.content === "string" ? JSON.parse(report.content) : report.content,
        null,
        2
      );
    } catch {
      return String(report.content ?? "").trim();
    }
  }

  if (report.format === "xml") {
    return formatXml(report.content);
  }

  return String(report.content ?? "").trim();
}
function formatXml(xml) {
  const text = String(xml ?? "").trim();

  try {
    const parser = new DOMParser();
    const documentXml = parser.parseFromString(text, "application/xml");

    if (documentXml.getElementsByTagName("parsererror").length > 0) {
      return text;
    }

    return new XMLSerializer().serializeToString(documentXml).replace(/></g, ">\n<");
  } catch {
    return text;
  }
}

function hasReportContent(content) {
  if (isJsonLike(content)) {
    return true;
  }
  return hasText(content);
}

function isJsonLike(value) {
  return value !== null && typeof value === "object";
}

function hasText(value) {
  return String(value ?? "").trim().length > 0;
}

function createEmptyProductCatalogState() {
  return {
    products: [],
    loading: false,
    error: null,
  };
}
