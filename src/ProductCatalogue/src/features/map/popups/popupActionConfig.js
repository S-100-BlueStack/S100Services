import {
  createPackagePopupPresentation,
  isCurrentPackagePopupContext,
} from "./packagePopupPresentation.js";
import { createPopupWorkflowActions } from "./popupWorkflowActions.js";
import {
  PRODUCT_OPERATION_CAPABILITY,
  productContextSupportsCapability,
  resolveProductContext,
} from "../../products/domain/productContext.js";
import { openAnalyzePage, openReviewPage, openProductHistory } from "./popupProductActions.js";
import { confirmAction } from "../../../shared/ui/confirm/services/confirmService.js";

/** All Products expose the same popup controls; only verified owners may dispatch. */
export function createPopupActionGroups({
  attributes,
  graphic,
  productContext,
  packageActions,
  confirmDiscard = confirmAction,
  confirmAcknowledge = confirmDiscard,
} = {}) {
  const context = productContext ?? resolveProductContext({ graphic, attributes });
  if (!context) return [];

  const selectedGraphic = graphic ?? context.graphic;
  const resolvedAttributes = attributes ?? selectedGraphic?.attributes ?? {};
  const isPackage = context.workUnit?.kind === "package";
  const actionState = isPackage ? packageActions?.projection() : null;
  const packagePresentation = isPackage
    ? createPackagePopupPresentation({
        productContext: context,
        graphic: selectedGraphic,
        attributes: resolvedAttributes,
        workflowPresentation: actionState,
      })
    : null;

  // A structurally invalid package is not allowed to fall back to standalone actions.
  if (isPackage && !packagePresentation) return [];

  const actions = packagePresentation?.actions ?? createPopupWorkflowActions();
  const selectedSource = selectedGraphic?.layer?.appSourceDefinition;
  const isCurrent = () => {
    if (!selectedGraphic) return true;
    if (selectedGraphic.layer?.appSourceDefinition !== selectedSource) return false;
    if (isPackage) {
      return isCurrentPackagePopupContext(context, selectedGraphic.attributes, selectedGraphic);
    }
    if (selectedGraphic.visible === false || selectedGraphic.layer?.visible === false) return false;
    const latest = resolveProductContext({ graphic: selectedGraphic });
    return latest?.identityKey === context.identityKey;
  };

  for (const action of actions) {
    action.isCurrent = isCurrent;
    const enabled =
      isPackage &&
      (resolvedAttributes.workUnitStatus?.lifecycleStatus === undefined ||
        actionState?.canonical === true) &&
      action.availability.backendAuthorized === true &&
      typeof packageActions?.invoke === "function";
    if (isPackage && actionState && !enabled) {
      action.disabledReason = getUnavailableActionReason(action.operation, actionState);
    }
    if (enabled && isCurrent()) {
      action.controlKind = "live-package";
      action.disabled = false;
      action.disabledReason = null;
      action.availability = { ...action.availability, dispatchImplemented: true };
      action.onClick = async ({ anchorElement } = {}) => {
        if (action.operation === "discard" || action.operation === "accept") {
          const acceptingResults = action.operation === "accept";
          const canonical = actionState?.canonical === true;
          const confirmed = await (acceptingResults ? confirmAcknowledge : confirmDiscard)({
            title: acceptingResults
              ? canonical
                ? "Acknowledge rejection?"
                : "Accept IC-ENC results?"
              : "Discard package?",
            message: acceptingResults
              ? canonical
                ? "Close the rejected package and retire all current candidates? This cannot be undone."
                : "Acknowledge the IC-ENC rejection? Rejected candidates will be retired; accepted and delivered peers remain protected. This cannot be undone."
              : "Discard the package candidates? This cannot be undone.",
            confirmText: acceptingResults
              ? canonical
                ? "Acknowledge rejection"
                : "Accept"
              : "Discard",
            anchorElement,
          });
          if (!confirmed) return false;
        }
        // A confirmation may outlive the selected popup or a backend status refresh.
        if (
          !isCurrent() ||
          packageActions.projection()?.actionEligibility?.[action.operation] !== true
        )
          return false;
        return actionState?.canonical
          ? packageActions.invoke(action.operation, actionState.snapshotKey)
          : packageActions.invoke(action.operation);
      };
    }
  }

  const tools = createToolsAction({ context, attributes: resolvedAttributes, graphic });
  if (tools) {
    tools.isCurrent = isCurrent;
    tools.items = tools.items.map((item) => ({
      ...item,
      onClick: (options) => {
        if (options?.anchorElement?.isConnected && isCurrent()) item.onClick(options);
      },
    }));
  }
  return [[...actions, ...(tools ? [tools] : [])]];
}

function getUnavailableActionReason(operation, state) {
  if (!state.liveVerified) {
    return state.restrictionCode === "PACKAGE_NOT_FOUND"
      ? `No ENC package is available to ${operation}.`
      : `Unable to ${operation} this package right now.`;
  }
  if (state.primaryAction === "accept" && operation !== "accept") {
    return state.canonical
      ? "Acknowledge the rejection before continuing."
      : "Accept the results before continuing.";
  }
  if (["MEMBER_TRACK_MISSING", "MEMBERS_NOT_READY"].includes(state.restrictionCode)) {
    return `This package is not ready to ${operation}.`;
  }
  if (operation === "send" && state.paused)
    return state.canonical
      ? "Release the package before sending."
      : "Resume the package before sending.";
  return `Unable to ${operation} this package right now.`;
}

function createToolsAction({ context, attributes, graphic }) {
  const items = [];

  if (productContextSupportsCapability(context, PRODUCT_OPERATION_CAPABILITY.ANALYZE)) {
    items.push({
      id: "analyze",
      label: "Analyze",
      icon: "magnifying-glass",
      onClick: () => openAnalyzePage(context.datasetName ?? attributes?.datasetName),
    });
  }
  if (
    !isAnalyzeRoute() &&
    productContextSupportsCapability(context, PRODUCT_OPERATION_CAPABILITY.REVIEW)
  ) {
    items.push({
      id: "review",
      label: "Review",
      icon: "list",
      onClick: () => openReviewPage(context.datasetName ?? attributes?.datasetName),
    });
  }
  if (
    !isAnalyzeRoute() &&
    productContextSupportsCapability(context, PRODUCT_OPERATION_CAPABILITY.HISTORY)
  ) {
    items.push({
      id: "history",
      label: "History",
      icon: "clock",
      onClick: () =>
        openProductHistory(context.datasetName ?? attributes?.datasetName, {
          productContext: context,
          graphic: graphic ?? context.graphic,
        }),
    });
  }
  return {
    id: "tools",
    label: "Tools",
    ariaLabel: "Tools",
    icon: "wrench",
    textEnabled: false,
    disabled: items.length === 0,
    disabledReason: items.length ? null : "No tools are available for this product.",
    className: "popup-action-bar__action--dropdown popup-action-bar__action--workflow",
    items,
  };
}

function isAnalyzeRoute() {
  return Boolean(globalThis.document?.body?.classList?.contains("pc-analyze-route"));
}
