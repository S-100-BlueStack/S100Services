import { buildReviewUrl } from "../../review/routing/reviewRoute.js";
import { buildAnalyzeUrl } from "../../analyze/routing/analyzeRoute.js";
import { launchWorkspaceUrl } from "../../../app/routing/workspaceNavigation.js";
import { changeFreezeState, uploadProduct } from "../../data/api/productApi.js";
import { exportRollback } from "../../data/api/exportApi.js";
import { getSendToIcEncCapability } from "../../data/stores/capabilityStore.js";
import {
  noticeApiFailure,
  noticeApiSuccess,
  noticeUnexpectedApiError,
} from "../../notices/services/apiNoticeService.js";
import {
  noticeError,
  noticeInfo,
  noticeSuccess,
  noticeWarning,
} from "../../notices/services/noticeService.js";
import { createSendToIcEncCapabilityAvailability } from "../../products/domain/productActionAvailability.js";
import {
  PRODUCT_OPERATION_TYPE,
  beginProductOperation,
  endProductOperation,
  getProductOperationState,
} from "../../products/state/productOperationState.js";
import {
  synchronizeActiveProductJobs,
  synchronizeProductJobTracking,
} from "../../products/services/productJobService.js";
import { openProductHistoryPanel as dispatchProductHistoryOpen } from "../../timeline/events/productHistoryEvents.js";
import { confirmAction } from "../../../shared/ui/confirm/services/confirmService.js";
import { beginPopupExportAction, endPopupExportAction } from "./popupExportState.js";
import { validateExportDispatch } from "./popupExportContract.js";

export function openAnalyzePage(datasetName) {
  if (!datasetName) {
    noticeError("Cannot analyze product", "The selected feature does not have a datasetName.");
    return;
  }

  const analyzeUrl = buildAnalyzeUrl([datasetName]);
  if (!analyzeUrl) {
    noticeError(
      "Workspace link unavailable",
      "Product names containing commas cannot be shared in a workspace URL."
    );
    return;
  }
  const result = launchWorkspaceUrl(analyzeUrl, "analyze");

  if (!result.opened) {
    noticeError("Analyze page was blocked", "Allow popups for this site and try again.");
  }
}

export function openReviewPage(datasetName) {
  if (!datasetName) {
    noticeError("Cannot review product", "The selected feature does not have a datasetName.");
    return;
  }
  const url = buildReviewUrl([datasetName]);
  if (!url) {
    noticeError(
      "Workspace link unavailable",
      "Product names containing commas cannot be shared in a workspace URL."
    );
    return;
  }
  if (!launchWorkspaceUrl(url, "review").opened) {
    noticeError("Review page was blocked", "Allow popups for this site and try again.");
  }
}

export function openProductHistory(datasetName, { productContext, graphic } = {}) {
  if (!datasetName) {
    noticeError("Cannot open history", "The selected feature does not have a datasetName.");
    return;
  }

  dispatchProductHistoryOpen(datasetName, {
    source: "popup",
    productContext,
    graphic,
  });
}

export async function triggerFreeze(datasetName, state, anchorElement, { afterResult } = {}) {
  if (!datasetName) {
    noticeError("Cannot change freeze state", "The selected feature does not have a datasetName.");
    return null;
  }
  const operationType = state ? PRODUCT_OPERATION_TYPE.FREEZE : PRODUCT_OPERATION_TYPE.UNFREEZE;
  const operationLabel = state ? "Freezing" : "Unfreezing";
  const actionLabel = state ? "freezing" : "unfreezing";
  return runConfirmedProductOperation({
    datasetName,
    confirm: {
      title: `${state ? "Freeze" : "Unfreeze"} ${datasetName}`,
      message:
        `Are you sure you want to ${state ? "freeze" : "unfreeze"} ${datasetName}? ` +
        "Freezing a product will prevent IC-ENC send actions until it is unfrozen.",
      confirmText: "Confirm",
      cancelText: "Cancel",
      anchorElement,
    },
    operation: {
      type: operationType,
      label: operationLabel,
    },
    execute: () => changeFreezeState(datasetName, state),
    onSuccess: () => {
      noticeApiSuccess(`Product ${datasetName} ${state ? "frozen" : "unfrozen"} successfully`);
    },
    failureNotice: {
      networkTitle: `Network error while ${actionLabel} ${datasetName}`,
      failureTitle: `Failed to ${state ? "freeze" : "unfreeze"} ${datasetName}`,
    },
    unexpectedErrorTitle: `Unexpected error while ${actionLabel} ${datasetName}`,
    afterResult,
  });
}

export async function sendImmediately(datasetName, anchorElement, { afterResult } = {}) {
  if (!datasetName) {
    noticeError("Cannot simulate IC-ENC send", "The selected feature does not have a datasetName.");
    return null;
  }

  const capabilityAvailability = createSendToIcEncCapabilityAvailability(
    getSendToIcEncCapability()
  );
  if (capabilityAvailability.disabled) {
    noticeError("IC-ENC send unavailable", capabilityAvailability.disabledReason);
    return createSkippedActionResult("send-to-icenc-disabled");
  }

  return runConfirmedProductOperation({
    datasetName,
    confirm: {
      title: `Simulate IC-ENC send for ${datasetName}`,
      message:
        `Run the IC-ENC send simulation for ${datasetName}? ` +
        "The normal background-job flow will be tested, but no data will be sent to IC-ENC " +
        "and the Product workflow will record the simulated acceptance.",
      confirmText: "Start simulation",
      cancelText: "Cancel",
      anchorElement,
    },
    operation: {
      type: PRODUCT_OPERATION_TYPE.SEND,
      label: "Simulating IC-ENC send",
    },
    execute: () =>
      uploadProduct(datasetName, {
        onAccepted: () => {
          noticeInfo("IC-ENC send simulation started.", "No data will be delivered.");
        },
      }),
    onSuccess: (result) => {
      noticeSuccess(
        "IC-ENC send simulation completed",
        result.data?.message ?? "Simulation completed. No data was sent to IC-ENC."
      );
    },
    failureNotice: {
      networkTitle: `Network error while simulating IC-ENC send for ${datasetName}`,
      failureTitle: `IC-ENC send simulation failed for ${datasetName}`,
    },
    unexpectedErrorTitle: `Unexpected error during IC-ENC send simulation for ${datasetName}`,
    afterResult,
  });
}

export async function triggerRollback(datasetName, anchorElement, { afterResult } = {}) {
  if (!datasetName) {
    noticeError("Cannot cancel export", "The selected feature does not have a datasetName.");
    return null;
  }
  return runConfirmedProductOperation({
    datasetName,
    confirm: {
      title: `Cancel Export ${datasetName}`,
      message:
        `Are you sure you want to cancel the current export for ${datasetName}? ` +
        "The current candidate will be discarded if it is still eligible.",
      confirmText: "Confirm",
      cancelText: "Cancel",
      anchorElement,
    },
    operation: {
      type: PRODUCT_OPERATION_TYPE.ROLLBACK,
      label: "Canceling export",
    },
    execute: () => exportRollback(datasetName),
    onSuccess: (result) => {
      const warning = result.data?.warning;
      if (warning) {
        noticeWarning(`Cancel Export completed for ${datasetName} with a warning`, warning.message);
        return;
      }

      noticeApiSuccess(`Cancel Export completed for ${datasetName}`);
    },
    failureNotice: {
      networkTitle: `Network error while canceling export for ${datasetName}`,
      failureTitle: `Failed to cancel export for ${datasetName}`,
    },
    unexpectedErrorTitle: `Unexpected error while canceling export for ${datasetName}`,
    afterResult,
  });
}

export async function triggerExport({
  productContext,
  datasetName,
  actionId,
  target,
  exportType,
  presentationLabel,
  implemented,
  request,
  anchorElement,
  confirm,
  afterResult,
}) {
  const exportLabel = createExportPresentationLabel({ presentationLabel, exportType });
  const dispatchValidation = validateExportDispatch({
    productContext,
    actionId,
    target,
    exportType,
    implemented,
    request,
  });
  if (!dispatchValidation.allowed) {
    noticeError("Export is not available", `${exportLabel} is not an enabled export action.`);
    return createSkippedActionResult(dispatchValidation.reason);
  }

  if (!datasetName) {
    noticeError("Cannot export product", "The selected feature does not have a datasetName.");
    return null;
  }

  return runConfirmedExportOperation({
    datasetName,
    scope: target,
    exportType,
    exportLabel,
    request,
    confirm: {
      title: confirm?.title ?? `Export ${exportLabel} for ${datasetName}`,
      message:
        confirm?.message ??
        `Are you sure you want to export ${exportLabel.toLowerCase()} for ${datasetName}?`,
      confirmText: confirm?.confirmText ?? "Export",
      cancelText: confirm?.cancelText ?? "Cancel",
      anchorElement,
    },
    afterResult,
  });
}

async function runConfirmedProductOperation({
  datasetName,
  confirm,
  operation,
  execute,
  onSuccess,
  failureNotice,
  unexpectedErrorTitle,
  afterResult,
}) {
  let runningOperation = null;

  try {
    const confirmed = await confirmAction(confirm);
    if (!confirmed) {
      return null;
    }
    const operationStateAvailable = await synchronizeBackendOperationStateOrNotify(datasetName);
    if (!operationStateAvailable) {
      return createSkippedActionResult("operation-status-unavailable");
    }

    synchronizeProductJobTracking();

    runningOperation = beginProductOperation({
      datasetName,
      type: operation.type,
      label: operation.label,
      operationId: operation.operationId,
      allowConcurrentSameType: operation.allowConcurrentSameType,
    });
    if (!runningOperation.started) {
      noticeError(
        "Product operation is already running",
        runningOperation.reason ?? `${operation.label} is already running for ${datasetName}.`
      );
      return createSkippedActionResult("already-running");
    }

    const result = await execute();

    if (result.success) {
      onSuccess?.(result);
    } else {
      noticeApiFailure(result, failureNotice);
    }
    return await finishProductActionResult(result, afterResult);
  } catch (error) {
    noticeUnexpectedApiError(error, {
      title: unexpectedErrorTitle,
    });

    return await finishProductActionResult(
      {
        success: false,
        error,
      },
      afterResult
    );
  } finally {
    if (runningOperation?.started) {
      endProductOperation(runningOperation.key);
    }
  }
}

async function runConfirmedExportOperation({
  datasetName,
  scope,
  exportType,
  exportLabel,
  request,
  confirm,
  afterResult,
}) {
  let runningExport = null;
  let runningOperation = null;

  try {
    const confirmed = await confirmAction(confirm);
    if (!confirmed) {
      return null;
    }
    const operationStateAvailable = await synchronizeBackendOperationStateOrNotify(datasetName);
    if (!operationStateAvailable) {
      return createSkippedActionResult("operation-status-unavailable");
    }

    synchronizeProductJobTracking();
    const operationState = getProductOperationState(datasetName);
    if (operationState.externalOperations.length > 0) {
      noticeError(
        "Product operation is already running",
        operationState.disabledReason ??
          `Another product operation is already running for ${datasetName}.`
      );
      return createSkippedActionResult("already-running");
    }

    runningExport = beginPopupExportAction({
      datasetName,
      scope,
      exportType,
      presentationLabel: exportLabel,
    });
    if (!runningExport.started) {
      noticeError(
        "Export is already running",
        runningExport.reason ?? `${exportLabel} is already running for ${datasetName}.`
      );
      return createSkippedActionResult("already-running");
    }

    runningOperation = beginProductOperation({
      datasetName,
      type: PRODUCT_OPERATION_TYPE.EXPORT,
      label: `Exporting ${exportLabel}`,
      operationId: `${scope}:${exportType}`,
      allowConcurrentSameType: true,
    });
    if (!runningOperation.started) {
      endPopupExportAction(runningExport.key);
      runningExport = null;

      noticeError(
        "Product operation is already running",
        runningOperation.reason ??
          `Another product operation is already running for ${datasetName}.`
      );
      return createSkippedActionResult("already-running");
    }

    const result = await request(datasetName);
    if (result.success) {
      noticeApiSuccess(
        `Export snapshot prepared for ${datasetName}`,
        "Follow the candidate status for compilation and validation results."
      );
    } else {
      noticeApiFailure(result, {
        networkTitle: `Network error while exporting ${exportLabel} for ${datasetName}`,
        failureTitle: `Failed to export ${exportLabel} for ${datasetName}`,
        fallbackMessage: exportLabel,
      });
    }
    return await finishProductActionResult(result, afterResult);
  } catch (error) {
    noticeUnexpectedApiError(error, {
      title: `Unexpected error while exporting ${exportLabel} for ${datasetName}`,
    });

    return await finishProductActionResult(
      {
        success: false,
        error,
      },
      afterResult
    );
  } finally {
    if (runningOperation?.started) {
      endProductOperation(runningOperation.key);
    }
    if (runningExport?.started) {
      endPopupExportAction(runningExport.key);
    }
  }
}

async function synchronizeBackendOperationStateOrNotify(datasetName) {
  const result = await synchronizeActiveProductJobs(datasetName);
  if (result?.success) {
    return true;
  }

  noticeError(
    "Product operation status unavailable",
    result?.errorMessage ??
      result?.data?.message ??
      "The current product operation state could not be verified. Try again."
  );

  return false;
}

async function finishProductActionResult(result, afterResult) {
  if (shouldRunPostAction(result)) {
    await afterResult?.(result);
  }

  return result;
}

function shouldRunPostAction(result) {
  return Boolean(result && result.skipped !== true);
}

function createExportPresentationLabel({ presentationLabel, exportType } = {}) {
  const configuredLabel = String(presentationLabel ?? "").trim();
  if (configuredLabel) {
    return configuredLabel;
  }

  return String(exportType ?? "").trim() || "Export";
}

function createSkippedActionResult(reason) {
  return {
    success: false,
    skipped: true,
    reason,
  };
}
