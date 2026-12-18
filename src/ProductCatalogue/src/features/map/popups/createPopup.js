import { createCanonicalPackageArtifacts } from "./canonicalPackageArtifacts.js";
import { createCanonicalPackageActionSession } from "./canonicalPackageActionSession.js";
import { startPackageMapPopupRefresh } from "./packageMapPopupRefresh.js";
import {
  lifecycleLabel,
  packageLifecycleLabel,
} from "../../dataSources/domain/packageLifecycle.js";
import { showSessionJob } from "./sessionJobs.js";
import { createValidationViewerAction } from "../../validationViewer/ui/validationViewerAction.js";
import {
  createPackagePopupPresentation,
  isCurrentPackagePopupContext,
} from "./packagePopupPresentation.js";
import { createPackageActionSession } from "./packageActionSession.js";
import { updatePackagePopupWorkflow } from "./packagePopupWorkflow.js";
import { createPackagePopupSnapshotSynchronization } from "./packagePopupSnapshot.js";
import { projectEncPackageMapState } from "../../dataSources/domain/encPackageMapState.js";
import { createPopupErrorDetails } from "./popupErrorDetails.js";
import {
  getEncPackageStatusLabel,
  normalizePackageDisplayStatus,
} from "../../dataSources/domain/encPackageStatus.js";
import {
  packageStatusColorConfig,
  statusColorConfig,
} from "../../../shared/config/colorsConfig.js";
import { applyPopupProductStatusCell } from "./popupProductStatusCell.js";
import {
  formatElectronicProductStatus,
  resolveElectronicProductDisplayStatus,
} from "../attributes/attributeDisplay.js";
import { fetchProductPropertiesByDatasetName } from "../../data/api/productApi.js";
import { getStatusName, getStatusIdByName, getAllStatuses } from "../../data/stores/statusStore.js";
import { noticeError } from "../../notices/services/noticeService.js";
import { resolveProductContext } from "../../products/domain/productContext.js";
import { attributesSupportLayerCapability } from "../config/layerDefinitions.js";
import { applyGraphicAttributes } from "../state/featureState.js";
import { createPopupActionBar, updatePopupActionBar } from "./popupActionBar.js";
import {
  fetchPopupProductRefresh,
  initializePopupBackendSynchronization,
  mergePopupProductRefreshAttributes,
} from "./popupBackendSync.js";
import { onPopupExportStateChanged } from "./popupExportState.js";
import { onProductOperationStateChanged } from "../../products/state/productOperationState.js";
import { watchActiveProductJobs } from "../../products/services/productJobService.js";
import {
  registerPopupRefreshHandler,
  requestPopupSourceStatusRefresh,
} from "./popupRefreshBridge.js";
import { createPopupProductMetadataColumns } from "./popupProductMetadata.js";
import { detectPackagePopupStatusDrift } from "./popupSourceStatusDrift.js";

const GENERIC_POPUP_EXCLUDED_FIELDS = new Set([
  "featureKey",
  "layerId",
  "layerKind",
  "sourceId",
  "sourceLabel",
  "productKey",
  "productIdentityKey",
  "productType",
  // Internal Analyze/report fields should not leak into generic map popups.
  "aoiGeometry",
  "errorMessage",
  "isMock",
  "loadError",
  "raw",
  "xml",
  "exportMetadata",
]);

export function createPopup({ readOnly = false, readOnlyActions = null } = {}) {
  return {
    title: (event) => {
      return getPopupTitle(event.graphic?.attributes);
    },
    content: (event) => {
      const graphic = event.graphic;
      const container = document.createElement("div");
      container.className = readOnly
        ? "popup-container"
        : "popup-container popup-container--with-action-bar";
      let currentAttributes = {
        ...(graphic.attributes ?? {}),
      };
      const errorDetails = createPopupErrorDetails();
      let latestRefreshId = 0;
      let disposed = false;
      const productContext = resolveProductContext({
        graphic,
        attributes: currentAttributes,
      });
      if (readOnly) {
        // Analyze graphics have no live AOI source snapshot. Keep the metadata
        // renderer read-only and delegate optional actions to the page owner.
        renderPopupContent(container, currentAttributes, {
          graphic,
          productContext,
          errorDetails,
          readOnly: true,
        });
        let releaseJobs;
        let disposeActionSubscription = null;
        function updateReadOnlyActions() {
          if (disposed || !readOnlyActions) return;
          showSessionJob(getOrCreatePopupSection(container), readOnlyActions.jobIssue?.(graphic));
          const descriptors = readOnlyActions.actionsForGraphic?.(graphic) ?? [];
          // Never grant popup lifetime to an action that survived selection change.
          const providedActions = descriptors.map((descriptor) => ({
            ...descriptor,
            isCurrent: () =>
              !disposed && container.isConnected && descriptor.isCurrent?.() !== false,
            onClick: (options) =>
              !disposed && container.isConnected && descriptor.isCurrent?.() !== false
                ? descriptor.onClick?.(options)
                : false,
          }));
          const existing = getDirectChildByClass(container, "popup-action-bar");
          if (existing) {
            if (
              !updatePopupActionBar(existing, { graphic, productContext, providedActions })
                .supported
            )
              existing.remove();
          } else if (providedActions.length) {
            const bar = createPopupActionBar({ graphic, productContext, providedActions });
            if (bar) container.insertBefore(bar, getOrCreatePopupSection(container));
          }
          container.className = getDirectChildByClass(container, "popup-action-bar")
            ? "popup-container popup-container--with-action-bar"
            : "popup-container";
        }
        updateReadOnlyActions();
        if (readOnlyActions?.subscribe) {
          disposeActionSubscription = readOnlyActions.subscribe(updateReadOnlyActions);
        }
        cleanupWhenDisconnected(
          container,
          () => {
            disposed = true;
            disposeActionSubscription?.();
            releaseJobs?.();
            const bar = getDirectChildByClass(container, "popup-action-bar");
            if (bar) updatePopupActionBar(bar, { graphic, productContext, providedActions: [] });
            errorDetails.destroy();
          },
          () => {
            releaseJobs = readOnlyActions?.observeGraphic?.(
              graphic,
              () => !disposed && container.isConnected
            );
          }
        );
        return container;
      }
      const popupDatasetName =
        productContext?.datasetName ??
        readDatasetName(currentAttributes) ??
        readDatasetName(graphic?.attributes);
      let backendSync = {
        enabled: false,
        stopWatchingActiveJobs: null,
        stopRefreshingPopup: null,
      };

      async function refreshAfterPackageRetirement() {
        if (disposed || !container.isConnected || !packageSnapshot?.isCurrent()) {
          return false;
        }
        // The backend retired the old candidates; never keep their detail in the open popup.
        latestRefreshId += 1;
        currentAttributes = applyGraphicAttributes(graphic, { exportMetadata: null });
        render();
        return refreshAndRender({ showFailureNotice: false, syncSourceOnDrift: false });
      }

      const canonicalPackageMap = currentAttributes.workUnitStatus?.lifecycleStatus !== undefined;
      const canonicalActions =
        canonicalPackageMap &&
        productContext?.workUnit?.kind === "package" &&
        graphic.layer?.appSourceDefinition?.layerDefinitions?.some(
          (layer) => layer.capabilities?.supportsPopupActions === true
        )
          ? createCanonicalPackageActionSession({
              sourceId: productContext.sourceId,
              datasetName: popupDatasetName,
              identityKey: productContext.identityKey,
              packageId: currentAttributes.packageId,
              getMembers: () => Object.values(graphic.attributes.workUnitMetadata?.members ?? {}),
              isCurrent: () => !disposed && packageSnapshot?.isCurrent() === true,
              onChange: () => render(),
              onSourceMembers: (members) => artifacts?.retain(members),
              onArtifactDetail: (members, options) => artifacts?.observe(members, options),
            })
          : null;
      const artifacts = canonicalActions
        ? createCanonicalPackageArtifacts({
            isCurrent: () => !disposed && packageSnapshot?.isCurrent() === true,
            onChange: () => render(),
          })
        : null;
      const packageActions =
        canonicalActions ??
        (!canonicalPackageMap && productContext?.workUnit?.kind === "package"
          ? createPackageActionSession({
              observe: true,
              sourceName: productContext.datasetName,
              identityKey: productContext.identityKey,
              hasActivePackage: () => graphic.attributes?.hasActivePackage === true,
              memberNames: () =>
                Object.fromEntries(
                  Object.entries(currentAttributes.workUnitMetadata?.members ?? {}).map(
                    ([key, value]) => [key, value.datasetName]
                  )
                ),
              isCurrent: () =>
                !disposed &&
                container.isConnected &&
                isCurrentPackagePopupContext(productContext, currentAttributes, graphic),
              onChange: () => render(),
              onDiscardSucceeded: refreshAfterPackageRetirement,
              onAcknowledgeSucceeded: refreshAfterPackageRetirement,
            })
          : null);
      const packageSnapshot =
        productContext?.workUnit?.kind === "package"
          ? createPackagePopupSnapshotSynchronization({
              graphic,
              productContext,
              isConnected: () => !disposed && container.isConnected,
              getAttributes: () => currentAttributes,
              onSourcePublication: () => {
                latestRefreshId += 1;
                if (canonicalActions) canonicalActions.sourcePublished();
                else void packageActions?.refresh();
              },
              publish: (attributes) => {
                currentAttributes = attributes;
                render();
              },
              onInvalid: invalidatePackagePresentation,
            })
          : null;

      function invalidatePackagePresentation() {
        disposed = true;
        latestRefreshId += 1;
        backendSync.stopRefreshingPopup?.();
        packageActions?.destroy();
        artifacts?.destroy();
        const actionBar = getDirectChildByClass(container, "popup-action-bar");
        // Clear this session's dropdown through the established action-bar cleanup.
        if (actionBar) updatePopupActionBar(actionBar);
        errorDetails.destroy();
        container.replaceChildren();
      }

      function render() {
        if (disposed) return;
        if (
          packageSnapshot &&
          ((container.isConnected && !packageSnapshot.isCurrent()) ||
            !createPackagePopupPresentation({ productContext, attributes: currentAttributes }))
        ) {
          invalidatePackagePresentation();
          return;
        }
        renderPopupContent(container, currentAttributes, {
          graphic,
          productContext,
          refreshAndRender,
          errorDetails,
          packageActions,
        });
        if (artifacts) {
          renderCandidateArtifacts(
            container,
            artifacts.projection(),
            createPopupProductMetadataColumns(currentAttributes, productContext)
          );
        }
      }

      async function refreshAndRender({ showFailureNotice = true, syncSourceOnDrift = true } = {}) {
        if (packageSnapshot && !packageSnapshot.isCurrent()) {
          invalidatePackagePresentation();
          return false;
        }
        const refreshId = ++latestRefreshId;
        const datasetName =
          productContext?.datasetName ??
          readDatasetName(currentAttributes) ??
          readDatasetName(graphic?.attributes);

        if (!backendSync.enabled) {
          return false;
        }
        if (!shouldRenderProductContent(currentAttributes)) {
          return false;
        }
        if (!datasetName) {
          return false;
        }

        const refreshRequest = await fetchPopupProductRefresh({
          productContext,
          datasetName,
          fetchProduct: fetchProductPropertiesByDatasetName,
        });
        if (!refreshRequest.dispatched) {
          return false;
        }
        const result = refreshRequest.result;

        // The same generation rejects older detail after a source publication
        // as well as after a newer action refresh.
        if (
          disposed ||
          !container.isConnected ||
          refreshId !== latestRefreshId ||
          (packageSnapshot && !packageSnapshot.isCurrent())
        ) {
          if (packageSnapshot && !packageSnapshot.isCurrent()) {
            invalidatePackagePresentation();
          }
          return false;
        }
        if (!result.success) {
          if (showFailureNotice) {
            noticeError("Selected product could not be refreshed", result.errorMessage);
          }

          return false;
        }

        const drift =
          syncSourceOnDrift && packageSnapshot
            ? detectPackagePopupStatusDrift({
                productContext,
                attributes: graphic.attributes,
                detail: result.data,
              })
            : null;
        currentAttributes = applyGraphicAttributes(
          graphic,
          mergePopupProductRefreshAttributes(productContext, result.data)
        );
        render();
        if (drift && !disposed && packageSnapshot?.isCurrent()) {
          void requestPopupSourceStatusRefresh(drift);
        }
        void packageActions?.refresh();

        return true;
      }

      const unsubscribeFromExportState = onPopupExportStateChanged(({ datasetName }) => {
        rerenderWhenDatasetMatches(datasetName);
      });
      const unsubscribeFromProductOperationState = onProductOperationStateChanged(
        ({ datasetName }) => {
          rerenderWhenDatasetMatches(datasetName);
        }
      );
      cleanupWhenDisconnected(
        container,
        combineCleanups(
          () => {
            const actionBar = getDirectChildByClass(container, "popup-action-bar");
            if (actionBar) updatePopupActionBar(actionBar);
            errorDetails.destroy();
            packageActions?.destroy();
            artifacts?.destroy();
            disposed = true;
            latestRefreshId += 1;
          },
          unsubscribeFromExportState,
          unsubscribeFromProductOperationState,
          () => backendSync.stopWatchingActiveJobs?.(),
          () => backendSync.stopRefreshingPopup?.()
        ),
        () => {
          if (disposed) return;
          void packageActions?.start?.();
          if (canonicalPackageMap) {
            const unregister = registerPopupRefreshHandler({
              datasetName: popupDatasetName,
              refresh: packageSnapshot?.synchronize,
            });
            const stopPolling = startPackageMapPopupRefresh({
              sourceId: productContext.sourceId,
              datasetName: popupDatasetName,
              isCurrent: () => packageSnapshot?.isCurrent() === true,
              ...(canonicalActions ? { request: () => canonicalActions.refresh() } : {}),
            });
            backendSync.stopRefreshingPopup = combineCleanups(unregister, stopPolling);
            return;
          }
          backendSync = initializePopupBackendSynchronization({
            productContext,
            datasetName: popupDatasetName,
            refresh: refreshAndRender,
            watchActiveProductJobs,
            registerPopupRefreshHandler,
            syncFromGraphic: packageSnapshot?.synchronize,
          });
          if (backendSync.enabled) {
            if (backendSync.start) {
              void backendSync.start();
            } else {
              void refreshAndRender({ showFailureNotice: false });
            }
          }
        }
      );

      function rerenderWhenDatasetMatches(datasetName) {
        if (disposed || !container.isConnected) return;
        const currentDatasetName =
          productContext?.datasetName ??
          readDatasetName(currentAttributes) ??
          readDatasetName(graphic?.attributes);
        if (!isSameDatasetName(datasetName, currentDatasetName)) {
          return;
        }

        render();
      }

      render();

      return container;
    },
    visibleElements: {
      collapseButton: false,
      featureNavigation: false,
    },
  };
}

function renderPopupContent(
  container,
  attributes,
  { graphic, productContext, refreshAndRender, errorDetails, packageActions, readOnly = false }
) {
  const section = getOrCreatePopupSection(container);
  if (readOnly) {
    // Reuse the existing Product table, but never create mutation controls or
    // initiate Product refresh requests from an Analyze-only graphic.
    section.replaceChildren();
    if (shouldRenderProductContent(attributes)) {
      renderProductRows(
        section,
        createPopupProductMetadataColumns(attributes, productContext),
        errorDetails,
        attributes,
        productContext
      );
    } else {
      renderGenericRows(section, attributes);
    }
    return;
  }
  const actionBar = getDirectChildByClass(container, "popup-action-bar");

  if (actionBar) {
    const actionBarUpdate = updatePopupActionBar(actionBar, {
      attributes,
      graphic,
      productContext,
      refreshAndRender,
      packageActions,
    });
    if (!actionBarUpdate.supported) {
      actionBar.remove();
    }
  } else {
    const nextActionBar = createPopupActionBar({
      attributes,
      graphic,
      productContext,
      refreshAndRender,
      packageActions,
    });

    if (nextActionBar) {
      container.insertBefore(nextActionBar, section);
    }
  }

  updatePackagePopupWorkflow(
    container,
    createPackagePopupPresentation({
      productContext,
      attributes,
      workflowPresentation: packageActions?.projection(),
      workflowStatusLabels: Object.fromEntries(
        getAllStatuses().map((status) => [status.Id, status.Name])
      ),
    })
  );

  // Job/action updates must not replace focused error controls or selected error text
  // when the metadata itself has not changed.
  const columns = createPopupProductMetadataColumns(attributes, productContext);
  const activity =
    productContext?.workUnit?.kind === "package"
      ? projectEncPackageMapState(graphic.attributes, productContext.workUnit).activity
      : null;
  const signature = JSON.stringify({
    activity,
    columns,
    statuses: columns.map((column) =>
      formatColumnProductStatus(column.item, column, productContext)
    ),
    packageStatus: attributes?.workUnitStatus?.packageStatus,
    lifecycleStatus: attributes?.workUnitStatus?.lifecycleStatus,
    held: attributes?.workUnitStatus?.held,
    packageError: productContext?.workUnit?.kind === "package" ? attributes?.errorMessage : null,
  });
  if (!shouldRenderProductContent(attributes) || section.metadataSignature !== signature) {
    const focusedErrorKey = errorDetails.beforeRender();
    section.replaceChildren();
    section.metadataSignature = null;
    if (shouldRenderProductContent(attributes)) {
      renderProductRows(section, columns, errorDetails, attributes, productContext, activity);
      section.metadataSignature = signature;
    } else {
      renderGenericRows(section, attributes);
    }
    errorDetails.afterRender(focusedErrorKey, section);
  }
  showSessionJob(section, packageActions?.jobIssue(), packageActions?.jobProgress?.());
}

function getOrCreatePopupSection(container) {
  const existingSection = getDirectChildByClass(container, "popup-section");

  if (existingSection) {
    return existingSection;
  }

  const section = document.createElement("div");
  section.className = "popup-section";
  section.tabIndex = -1;
  container.appendChild(section);

  return section;
}

function getDirectChildByClass(container, className) {
  return Array.from(container.children).find((child) => {
    return child.classList.contains(className);
  });
}

function renderProductRows(section, columns, errorDetails, attributes, productContext, activity) {
  if (productContext?.workUnit?.kind === "package") {
    section.appendChild(createPackageStatusRow(attributes, errorDetails));
    if (activity) {
      const row = createRow("Activity", activity);
      row.className = "popup-row popup-status-summary popup-activity-row";
      row.children[1].style.setProperty(
        "--pc-popup-status-background",
        statusColorConfig[9].header
      );
      section.appendChild(row);
    }
  }
  const table = createProductMetadataTable(columns, errorDetails, {
    datasetName: productContext?.datasetName,
    isPackage: productContext?.workUnit?.kind === "package",
    productContext,
  });

  if (table) {
    section.appendChild(table);
    return;
  }

  section.appendChild(createRow("Details", "No displayable product attributes."));
}

function createPackageStatusRow(attributes, errorDetails) {
  const row = document.createElement("div");
  row.className = "popup-row popup-status-summary popup-package-status";
  const label = document.createElement("span");
  label.className = "popup-label";
  label.textContent = "Package status";
  const value = document.createElement("span");
  value.className = "popup-value popup-package-status__value";

  const observation = attributes?.workUnitStatus;
  const status = normalizePackageDisplayStatus(observation?.packageStatus);
  const text =
    observation?.lifecycleStatus !== undefined
      ? packageLifecycleLabel(observation)
      : getEncPackageStatusLabel(status);
  const palette = packageStatusColorConfig[status];
  if (palette) value.style.setProperty("--pc-popup-status-background", palette.badge);
  const trigger = errorDetails.createTrigger(attributes?.errorMessage, {
    key: "package-status",
    label: "Package",
    text,
    isError: status === 4,
  });
  if (trigger) value.appendChild(trigger);
  else value.textContent = text;
  row.append(label, value);
  return row;
}

function renderGenericRows(section, attributes) {
  const entries = Object.entries(attributes ?? {}).filter(([fieldName, value]) => {
    return (
      !GENERIC_POPUP_EXCLUDED_FIELDS.has(fieldName) &&
      hasDisplayableValue(value) &&
      !isComplexValue(value)
    );
  });

  if (entries.length === 0) {
    section.appendChild(createRow("Details", "No displayable attributes."));
    return;
  }

  for (const [fieldName, value] of entries) {
    section.appendChild(createRow(formatFieldLabel(fieldName), formatPopupValue(value)));
  }
}

function createRow(label, value, withCopy = false) {
  const row = document.createElement("div");
  row.className = "popup-row";

  const labelEl = document.createElement("span");
  labelEl.className = "popup-label";
  labelEl.textContent = label;

  const valueEl = document.createElement("span");
  valueEl.className = "popup-value";
  valueEl.textContent = value ?? "";

  row.appendChild(labelEl);
  row.appendChild(valueEl);

  if (withCopy) {
    const copy = document.createElement("calcite-action");
    copy.setAttribute("icon", "copy");
    copy.setAttribute("scale", "s");
    copy.className = "copy-btn";
    copy.dataset.copy = value;
    row.appendChild(copy);
  }

  return row;
}

function getPopupTitle(attributes) {
  return (
    readDatasetName(attributes) ??
    readAttribute(attributes, ["name", "Name"]) ??
    readAttribute(attributes, ["featureKey", "FeatureKey"]) ??
    "Feature"
  );
}

function formatFieldLabel(fieldName) {
  return String(fieldName ?? "")
    .replace(/[_-]+/g, " ")
    .replace(/([a-z])([A-Z])/g, "$1 $2")
    .replace(/\s+/g, " ")
    .trim()
    .replace(/^./, (char) => char.toUpperCase());
}

function formatPopupValue(value) {
  if (value === null || value === undefined) {
    return "";
  }

  return String(value);
}

function hasDisplayableValue(value) {
  if (value === null || value === undefined) {
    return false;
  }

  if (typeof value === "string") {
    return value.trim().length > 0;
  }

  return true;
}

function isComplexValue(value) {
  return typeof value === "object" && value !== null;
}

export function cleanupWhenDisconnected(element, cleanup, onConnected) {
  let hasBeenConnected = false;
  const handleConnection = () => {
    if (!hasBeenConnected && element.isConnected) {
      hasBeenConnected = true;
      // ArcGIS may prepare content without showing it. Start backend work only
      // for an attached session, and keep initial freshness failures silent.
      onConnected?.();
    }
  };
  let cleanupHasRun = false;

  const runCleanup = () => {
    if (cleanupHasRun) {
      return;
    }

    cleanupHasRun = true;
    cleanup?.();
  };

  const observer = new MutationObserver(() => {
    if (element.isConnected) {
      handleConnection();
      return;
    }

    // ArcGIS may create popup content before attaching it to the DOM. Only clean
    // up after the element has actually been connected at least once.
    if (!hasBeenConnected) {
      return;
    }

    runCleanup();
    observer.disconnect();
  });

  observer.observe(document.body, {
    childList: true,
    subtree: true,
  });

  handleConnection();
  requestAnimationFrame(handleConnection);
}

function combineCleanups(...cleanups) {
  return () => {
    for (const cleanup of cleanups) {
      cleanup?.();
    }
  };
}

function isSameDatasetName(left, right) {
  return normalizeDatasetName(left) === normalizeDatasetName(right);
}

function normalizeDatasetName(value) {
  return String(value ?? "")
    .trim()
    .toUpperCase();
}

function shouldRenderProductContent(attributes) {
  return (
    attributesSupportLayerCapability(attributes, "supportsProductActions") ||
    looksLikeProductAttributes(attributes)
  );
}

function looksLikeProductAttributes(attributes) {
  if (!attributes || typeof attributes !== "object") {
    return false;
  }

  return Boolean(
    readDatasetName(attributes) ||
    readAttribute(attributes, ["edition", "Edition"]) !== undefined ||
    readAttribute(attributes, ["update", "Update"]) !== undefined ||
    readAttribute(attributes, ["status", "Status"]) !== undefined
  );
}

function readDatasetName(attributes) {
  return readAttribute(attributes, ["datasetName", "DatasetName", "datasetname"]);
}

function createProductMetadataTable(columns, errorDetails, owner) {
  if (columns.length === 0) {
    return null;
  }

  const rows = createProductMetadataRows(columns, errorDetails, owner);
  if (rows.length === 0) {
    return null;
  }

  const container = document.createElement("div");
  container.className = "popup-product-table-wrapper";

  const table = document.createElement("table");
  table.className = "popup-product-table";
  table.appendChild(createProductTableHead(columns));
  table.appendChild(createProductTableBody(columns, rows));

  container.appendChild(table);
  return container;
}

function createProductMetadataRows(columns, errorDetails, owner) {
  const rows = [
    {
      label: "Product",
      getValue: (item) => formatProductTableValue(item?.datasetName),
      shouldShow: () => columns.some((column) => column.presentation?.productIdentity),
    },
    {
      label: "Edition",
      getValue: (item) => formatProductTableValue(item?.edition),
    },
    {
      label: "Update",
      getValue: (item) => formatProductTableValue(item?.update),
    },
    {
      label: "Status",
      decorateCell: (cell, column) => {
        if (column.presentation?.statusCell) {
          applyPopupProductStatusCell(cell, column.item?.status, {
            resolveStatusId: getStatusIdByName,
          });
        }
      },
      getContent: (item, column) => {
        const electronic = hasElectronicProductStatus(column, owner?.productContext);
        const id = electronic ? resolveElectronicProductDisplayStatus(item?.status) : undefined;
        return errorDetails.createTrigger(item?.errorMessage, {
          key: column.key,
          label: column.label,
          text: formatColumnProductStatus(item, column, owner?.productContext) || "Unknown",
          isError: id === 7 || id === 15,
        });
      },
      getValue: (item, column) => formatColumnProductStatus(item, column, owner?.productContext),
    },
    {
      label: "Validation files",
      getContent: (item) =>
        createValidationArtifactLinks(
          item?.validationArtifacts,
          owner?.isPackage ? item?.datasetName : owner?.datasetName
        ),
      shouldShow: () => columns.some((column) => column.item?.validationArtifacts?.length),
    },
  ];

  return rows.filter((row) => {
    return typeof row.shouldShow === "function" ? row.shouldShow() : true;
  });
}

function createProductTableHead(columns) {
  const head = document.createElement("thead");
  const row = document.createElement("tr");
  const attributeHeader = createProductTableHeaderCell("");
  attributeHeader.className = "popup-product-table__attribute";
  attributeHeader.setAttribute("aria-label", "Attribute");
  row.appendChild(attributeHeader);

  for (const column of columns) {
    row.appendChild(createProductTableHeaderCell(column.label));
  }

  head.appendChild(row);
  return head;
}

function createProductTableBody(columns, rows) {
  const body = document.createElement("tbody");
  body.className = "popup-product-body";

  for (const config of rows) {
    body.appendChild(createProductTableRow(config, columns));
  }

  return body;
}

function createProductTableRow({ label, getValue, getContent, decorateCell }, columns) {
  const row = document.createElement("tr");
  const labelCell = document.createElement("th");
  labelCell.scope = "row";
  labelCell.className = "popup-product-table__attribute";
  labelCell.textContent = label;
  row.appendChild(labelCell);

  for (const column of columns) {
    const cell = document.createElement("td");
    const content = getContent?.(column.item, column);
    if (content instanceof Node) {
      cell.appendChild(content);
    } else {
      cell.textContent = getValue?.(column.item, column) ?? "";
    }
    decorateCell?.(cell, column);
    row.appendChild(cell);
  }

  return row;
}

function renderCandidateArtifacts(container, groups, columns) {
  const body = container.querySelector(".popup-product-body");
  if (!body) return;
  let row = body.querySelector(".popup-candidate-artifacts");
  if (!groups.length) {
    row?.remove();
    return;
  }
  if (!row) {
    row = createProductTableRow({ label: "Artifacts" }, columns);
    row.className = "popup-candidate-artifacts";
    body.appendChild(row);
  }
  columns.forEach(({ item }, index) => {
    const cell = row.children[index + 1];
    const group = groups.find(({ member }) => member.datasetName === item?.datasetName);
    const signature = JSON.stringify(group);
    if (cell.artifactSignature === signature) return;
    cell.artifactSignature = signature;
    cell.replaceChildren();
    cell.textContent = "";
    if (!group) return;
    const { state, member, artifacts } = group;
    if (state !== "ready" || !artifacts.length) {
      cell.textContent =
        state === "loading"
          ? "Loading…"
          : state === "unavailable"
            ? "Artifacts unavailable"
            : "No artifacts yet";
      return;
    }
    const menu = document.createElement("div");
    menu.className = "popup-artifact-download";
    const trigger = document.createElement("button");
    trigger.type = "button";
    trigger.textContent = "Download";
    trigger.setAttribute("aria-label", `Download artifacts for ${member.datasetName}`);
    const panel = document.createElement("div");
    panel.className = "popup-artifact-list";
    panel.popover = "auto";
    trigger.popoverTargetElement = panel;
    menu.append(trigger, panel);
    panel.addEventListener("beforetoggle", (event) => {
      const opening = event.newState === "open";
      trigger.setAttribute("aria-expanded", String(opening));
      if (!opening) return;
      // The top layer escapes the ArcGIS scroll container without resizing the table.
      let previousBounds;
      const place = () => {
        const { left, top, bottom } = trigger.getBoundingClientRect();
        const bounds = [left, top, bottom, window.innerWidth, window.innerHeight];
        if (previousBounds?.every((value, i) => value === bounds[i])) return;
        previousBounds = bounds;
        const width = Math.min(352, window.innerWidth - 24);
        const below = window.innerHeight - bottom - 16;
        const above = top - 16;
        const up = below < 220 && above > below;
        panel.style.width = `${width}px`;
        panel.style.left = `${Math.max(12, Math.min(left, window.innerWidth - width - 12))}px`;
        panel.style.top = up ? "auto" : `${bottom + 4}px`;
        panel.style.bottom = up ? `${window.innerHeight - top + 4}px` : "auto";
        panel.style.maxHeight = `${Math.max(0, Math.min(320, up ? above : below))}px`;
      };
      place();
      const follow = () => {
        if (!panel.isConnected || !panel.matches(":popover-open")) return;
        place();
        window.requestAnimationFrame(follow);
      };
      window.requestAnimationFrame?.(follow);
    });
    menu.addEventListener("keydown", (event) => {
      if (event.key !== "Escape" || !panel.matches(":popover-open")) return;
      event.stopPropagation();
      event.preventDefault();
      panel.hidePopover();
      trigger.focus();
    });
    for (const artifact of artifacts) {
      const view = createValidationViewerAction(artifact, member.datasetName);
      if (view) {
        view.title = artifact.fileName;
        cell.appendChild(view);
        continue;
      }
      const link = document.createElement("a");
      link.className = "popup-validation-file__download";
      link.href = artifact.url;
      link.download = artifact.fileName;
      link.textContent = artifact.fileName;
      link.addEventListener("click", () => {
        panel.hidePopover();
        trigger.focus();
      });
      panel.appendChild(link);
    }
    if (panel.childElementCount) cell.appendChild(menu);
  });
}

function createValidationArtifactLinks(artifacts, datasetName) {
  const container = document.createElement("div");
  container.className = "popup-product-table__validation-files";

  const available = (artifacts ?? []).filter((artifact) => artifact?.url);
  const vldCount = available.filter((artifact) => /\.vld$/i.test(artifact.fileName ?? "")).length;
  const zipCount = available.filter((artifact) => /\.zip$/i.test(artifact.fileName ?? "")).length;
  const isSummary = (artifact) =>
    Boolean(datasetName) &&
    typeof artifact.fileName === "string" &&
    artifact.fileName.toUpperCase() === `${datasetName}-validation-summary.json`.toUpperCase();
  const summaryCount = available.filter(isSummary).length;

  for (const artifact of available) {
    const fileName = artifact.fileName || "Validation file";
    const row = document.createElement("div");
    row.className = "popup-validation-file";
    const actions = document.createElement("div");
    actions.className = "popup-validation-file__actions";
    const viewAction = datasetName ? createValidationViewerAction(artifact, datasetName) : null;
    // A single previewable report omits the filename from the visible row.
    if (viewAction && vldCount === 1 && artifact.fileName) viewAction.title = fileName;
    const isZip = /\.zip$/i.test(fileName);
    const link = document.createElement("a");
    link.href = artifact.url;
    link.download = artifact.fileName || "";
    link.className = "popup-validation-file__download";
    link.title = fileName;
    link.setAttribute("aria-label", `Download ${fileName}`);
    if (viewAction) {
      // The member name is already in the metadata table. Keep the two common
      // actions compact, while disambiguating multiple reports by filename.
      link.className += " popup-validation-file__download-icon";
      const icon = document.createElement("calcite-icon");
      icon.icon = "download";
      icon.scale = "s";
      icon.setAttribute("aria-hidden", "true");
      link.appendChild(icon);
      if (vldCount > 1) {
        const label = document.createElement("span");
        label.className = "popup-validation-file__name";
        label.textContent = fileName;
        row.appendChild(label);
      }
      actions.append(viewAction, link);
    } else {
      link.textContent =
        isZip && zipCount === 1
          ? "Download ZIP"
          : isSummary(artifact) && summaryCount === 1
            ? "Download summary"
            : artifact.fileName || "Download validation file";
      actions.appendChild(link);
    }
    row.appendChild(actions);
    container.appendChild(row);
  }

  return container;
}

function createProductTableHeaderCell(label) {
  const cell = document.createElement("th");
  cell.scope = "col";
  cell.textContent = label;
  return cell;
}

function hasElectronicProductStatus(column, productContext) {
  return column.presentation?.statusCell || productContext?.capabilities?.backendProductRefresh;
}

function formatColumnProductStatus(item, column, productContext) {
  const status = item?.status;
  if (item?.lifecycleStatus !== undefined) return lifecycleLabel(item.lifecycleStatus);
  if (hasElectronicProductStatus(column, productContext)) {
    return formatElectronicProductStatus(status);
  }
  return hasDisplayableValue(status) ? getStatusName(status) : "";
}

function formatProductTableValue(value) {
  return hasDisplayableValue(value) ? String(value) : "";
}

function readAttribute(attributes, names) {
  if (!attributes) {
    return undefined;
  }

  for (const name of names) {
    if (Object.prototype.hasOwnProperty.call(attributes, name)) {
      return attributes[name];
    }
  }

  const normalizedNames = new Set(names.map(normalizeAttributeName));
  for (const [name, value] of Object.entries(attributes)) {
    if (normalizedNames.has(normalizeAttributeName(name))) {
      return value;
    }
  }

  return undefined;
}

function normalizeAttributeName(value) {
  return String(value ?? "")
    .trim()
    .replace(/[_\-\s]/g, "")
    .toLowerCase();
}
