import { apiRequest } from "../../../shared/api/apiClient.js";
import { getApiResultErrorMessage } from "../../../shared/api/apiResult.js";
import {
  noticeError,
  noticeInfo,
  noticeSuccess,
  noticeWarning,
} from "../../notices/services/noticeService.js";

const REQUEST_TIMEOUT = 15000;
const JOB_POLL_MS = 1000;
const JOB_WAIT_MS = 30000;

// Legacy demo preferences never grant backend send permission.
export function isPackageDemoEnabled(env = import.meta.env) {
  return env?.DEV === true && env?.VITE_PACKAGE_DEMO_ENABLED === "true";
}

/** Popup-owned lifecycle. Never writes to a Graphic, a Product store or the map. */
export function createPackageActionSession({
  sourceName,
  identityKey,
  memberNames,
  hasActivePackage = () => true,
  isCurrent,
  onChange,
  onDiscardSucceeded,
  onAcknowledgeSucceeded,
  request = apiRequest,
  notify = { error: noticeError, info: noticeInfo, success: noticeSuccess, warning: noticeWarning },
  wait = (ms, signal) =>
    new Promise((resolve) => {
      const handle = setTimeout(resolve, ms);
      signal?.addEventListener(
        "abort",
        () => {
          clearTimeout(handle);
          resolve();
        },
        { once: true }
      );
    }),
  demoEnabled = isPackageDemoEnabled(),
} = {}) {
  let disposed = false;
  let started = false;
  let requestId = 0;
  let busy = false;
  let snapshot = null;
  let simulatedAccept = false;
  let hasRetiredPackage = false;
  let restrictionCode = null;
  const abort = new AbortController();
  const path = `products/${encodeURIComponent(sourceName)}`;
  const packagePath = `packages/${encodeURIComponent(sourceName)}`;

  function current() {
    return !disposed && isCurrent?.() !== false;
  }
  function publish() {
    if (current()) onChange?.();
  }

  function validate(payload) {
    const data = payload?.Data ?? payload?.data;
    const pkg = data?.Package ?? data?.package;
    const actions = data?.PackageControl ?? data?.packageControl;
    const availableActions = data?.AvailableActions ?? data?.availableActions;
    const allowed = (action) => Array.isArray(availableActions) && availableActions.includes(action);
    const read = (object, key) => object?.[key] ?? object?.[key[0].toLowerCase() + key.slice(1)];
    const packageId = read(pkg, "PackageId");
    const canonicalSource = read(pkg, "SourceDatasetName");
    const paused = read(actions, "Paused");
    if (
      !/^[0-9a-f-]{36}$/i.test(packageId ?? "") ||
      read(actions, "PackageId") !== packageId ||
      canonicalSource?.toUpperCase() !== sourceName.toUpperCase() ||
      typeof paused !== "boolean"
    )
      return null;

    const resolved = typeof memberNames === "function" ? memberNames() : memberNames;
    const eligibleMembers = ["s101", "s57"].flatMap((key) => {
      const datasetName =
        read(read(pkg, key.toUpperCase()), "DatasetName") ?? read(pkg?.[key], "DatasetName");
      return datasetName && datasetName === resolved?.[key] ? [{ key, datasetName }] : [];
    });
    if (!eligibleMembers.length || eligibleMembers.length !== [read(pkg, "S101"), read(pkg, "S57")].filter(Boolean).length) return null;
    const controlVersion = read(actions, "ControlVersion");
    const validVersion = Number.isSafeInteger(controlVersion) && controlVersion >= 0;
    const rejectedDeliveryIds = read(actions, "RejectedDeliveryIds");
    const canAcknowledge =
      allowed("Acknowledge") && Array.isArray(rejectedDeliveryIds) &&
      rejectedDeliveryIds.length > 0 &&
      rejectedDeliveryIds.length <= 2 &&
      rejectedDeliveryIds.every((id) => /^[0-9a-f-]{36}$/i.test(id));
    return {
      packageId,
      paused,
      controlVersion,
      canPause: validVersion && allowed("Pause"),
      canResume: validVersion && allowed("Resume"),
      canDiscard: allowed("Discard"),
      canAcknowledge,
      rejectedDeliveryIds: canAcknowledge ? rejectedDeliveryIds : [],
      canSend: allowed("Publish"),
      datasetActions: eligibleMembers.flatMap(({ key, datasetName }) => {
        const member = read(pkg, key.toUpperCase()) ?? pkg?.[key];
        const names = read(member, "AvailableActions");
        return ["Hold", "Release", "Discard"].filter((action) => Array.isArray(names) && names.includes(action))
          .map((action) => ({ operation: `${key}:${action}`, action, datasetName, specification: key === "s101" ? "S-101" : "S-57" }));
      }),
      eligibleMembers,
    };
  }

  async function refresh() {
    if (!current() || busy || hasRetiredPackage) return false;
    const id = ++requestId;
    // The AOI/source projection explicitly identifies active package ownership.
    // No package is ordinary; do not probe a mutation-only endpoint for it.
    if (hasActivePackage() !== true) {
      snapshot = null;
      simulatedAccept = false;
      restrictionCode = "PACKAGE_NOT_FOUND";
      publish();
      return false;
    }
    snapshot = null;
    publish();
    try {
      const response = await request(`${path}/status`, {
        method: "GET",
        cache: "no-store",
        signal: abort.signal,
      });
      if (!current() || id !== requestId) return false;
      snapshot = response.success ? validate(response.data) : null;
      const packageMissing =
        response.data?.packageAvailable === false ||
        response.data?.PackageAvailable === false ||
        response.status === 404;
      restrictionCode =
        snapshot?.restrictionCode ??
        (packageMissing ? "PACKAGE_NOT_FOUND" : "PACKAGE_STATE_UNAVAILABLE");
      if (!snapshot) simulatedAccept = false;
      publish();
      return Boolean(snapshot);
    } catch {
      if (!current() || id !== requestId) return false;
      snapshot = null;
      restrictionCode = "PACKAGE_STATE_UNAVAILABLE";
      simulatedAccept = false;
      publish();
      return false;
    }
  }

  async function start() {
    if (started) return;
    started = true;
    await refresh();
  }

  function projection() {
    if (!current() || hasActivePackage() !== true) return null;
    if (!snapshot && !demoEnabled) return null;
    return {
      verified: true,
      liveVerified: Boolean(snapshot),
      identityKey,
      paused: snapshot?.paused ?? false,
      primaryAction: snapshot?.canAcknowledge === true || simulatedAccept ? "accept" : "send",
      eligibleMembers: snapshot?.eligibleMembers ?? [],
      restrictionCode,
      datasetActions: snapshot?.datasetActions ?? [],
      actionEligibility: {
        pause: !busy && !simulatedAccept && snapshot?.canPause === true,
        resume: !busy && !simulatedAccept && snapshot?.canResume === true,
        discard: !busy && !simulatedAccept && snapshot?.canDiscard === true,
        send:
          !busy &&
          snapshot?.canSend === true &&
          !simulatedAccept &&
          !hasRetiredPackage,
        accept: !busy && !hasRetiredPackage && snapshot?.canAcknowledge === true,
        ...Object.fromEntries((snapshot?.datasetActions ?? []).map(({ operation }) => [operation, !busy && !hasRetiredPackage])),
      },
    };
  }

  async function invoke(operation) {
    const state = projection();
    if (!state?.actionEligibility?.[operation] || !current()) return false;
    if (!snapshot) return false;
    busy = true;
    requestId++; // A pending read must not overwrite a completed action.
    publish();
    const currentPackageId = snapshot.packageId;
    try {
      const datasetAction = snapshot.datasetActions.find((item) => item.operation === operation);
      if (datasetAction) {
        const { action, datasetName, specification } = datasetAction;
        const datasetPath = encodeURIComponent(datasetName);
        const query = `?productSpecification=${encodeURIComponent(specification)}`;
        const command = { path: `products/${datasetPath}/${action === "Discard" ? "discard" : "hold"}${query}`, method: action === "Release" ? "DELETE" : "PUT" };
        const result = await request(command.path, { method: command.method, signal: abort.signal, timeoutMs: REQUEST_TIMEOUT });
        snapshot = null;
        if (!result.success) notify.error?.("Dataset action failed", getApiResultErrorMessage(result, "The action was rejected."));
        else globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
        return result.success;
      }
      const command = {
        send: {
          path: `datasets/${encodeURIComponent(sourceName)}/publications?productSpecification=S-101`,
          method: "POST",
          body: { packageId: currentPackageId },
        },
        discard: { path: `${packagePath}/discard`, body: { packageId: currentPackageId } },
        accept: {
          path: `${packagePath}/discard`,
          body: { packageId: currentPackageId, rejectedDeliveryIds: snapshot.rejectedDeliveryIds },
        },
        pause: {
          path: `${packagePath}/pause`,
          body: { packageId: currentPackageId, expectedControlVersion: snapshot.controlVersion },
        },
        resume: {
          path: `${packagePath}/pause`,
          method: "DELETE",
          body: { packageId: currentPackageId, expectedControlVersion: snapshot.controlVersion },
        },
      }[operation];
      const result = await request(command.path, {
        method: command.method ?? "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(command.body),
        signal: abort.signal,
        timeoutMs: REQUEST_TIMEOUT,
      });
      if (!current()) return false;
      if (!result.success) {
        // An unsuccessful acceptance invalidates backend permission until a fresh snapshot.
        snapshot = null;
        notify.error?.(
          "Package action failed",
          getApiResultErrorMessage(result, "The package action was rejected.")
        );
        return false;
      }
      if (operation === "send") {
        const jobId = result.data?.jobId ?? result.data?.JobId;
        // A lost completion response must not leave another send enabled from the old snapshot.
        snapshot = null;
        const completed = Boolean(jobId) && (await waitForSend(jobId, currentPackageId));
        if (!current()) return completed;
        globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
        if (completed)
          notify.success?.(
            "Simulation job completed",
            "Refresh the package to see its current delivery and acceptance status."
          );
        return completed;
      }
      if (operation === "accept") {
        if (result.status !== 204) {
          snapshot = null;
          return false;
        }
        hasRetiredPackage = true;
        snapshot = null;
        simulatedAccept = false;
        let detailsRefreshed = true;
        try {
          detailsRefreshed = (await onAcknowledgeSucceeded?.()) !== false;
        } catch {
          detailsRefreshed = false;
        }
        if (!current()) return true;
        notify.success?.(
          "Package closed",
          "The package was returned to Idle. The received IC-ENC decisions remain in history."
        );
        if (!detailsRefreshed) {
          notify.warning?.(
            "Package details pending",
            "Refresh the map to update the package after acceptance."
          );
        }
        globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
        return true;
      }
      if (operation === "discard") {
        if (result.status !== 204) return false;
        hasRetiredPackage = true;
        snapshot = null;
        simulatedAccept = false;
        let detailsRefreshed = true;
        try {
          detailsRefreshed = (await onDiscardSucceeded?.()) !== false;
        } catch {
          detailsRefreshed = false;
        }
        if (!current()) return true;
        notify.success?.("Package discarded", "The package candidates were discarded.");
        if (!detailsRefreshed) {
          notify.warning?.(
            "Package details pending",
            "Product details could not be refreshed. Refresh the map to update the popup."
          );
        }
        globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
        return true;
      }
      const responseId = result.data?.packageId ?? result.data?.PackageId;
      const paused = result.data?.paused ?? result.data?.Paused;
      if (responseId !== currentPackageId || typeof paused !== "boolean") return false;
      snapshot = null;
      notify.success?.(
        paused ? "Package paused" : "Package resumed",
        paused ? "Delivery is paused; internal processing may continue." : "Delivery pause removed."
      );
      return true;
    } catch {
      if (current())
        notify.error?.("Package action failed", "The package action could not be completed.");
      return false;
    } finally {
      busy = false;
      // Resume changes delivery eligibility even when product metadata and versions are unchanged.
      if (current() && !hasRetiredPackage) await refresh();
      publish();
    }
  }

  /** Polls only this package session's send job and stops publishing after teardown. */
  async function waitForSend(jobId, packageId) {
    for (let elapsed = 0; elapsed <= JOB_WAIT_MS; elapsed += JOB_POLL_MS) {
      if (!current()) return false;
      const response = await request(`jobs/${encodeURIComponent(jobId)}`, {
        method: "GET",
        cache: "no-store",
        signal: abort.signal,
        timeoutMs: REQUEST_TIMEOUT,
      });
      if (!current()) return false;
      const status = response.data?.state ?? response.data?.State;
      const type = response.data?.jobType ?? response.data?.JobType;
      const name = response.data?.packageName ?? response.data?.PackageName;
      const build = response.data?.packageId ?? response.data?.PackageId;
      if (
        !response.success ||
        type !== "PublishDataset" ||
        name?.toUpperCase() !== sourceName.toUpperCase() ||
        build !== packageId ||
        ["Failed", "Cancelled", "Superseded"].includes(status)
      ) {
        notify.warning?.(
          "Send requires attention",
          "Refresh the package and check the Worker before retrying."
        );
        return false;
      }
      if (status === "Succeeded") return true;
      if (elapsed < JOB_WAIT_MS) await wait(JOB_POLL_MS, abort.signal);
    }
    notify.info?.(
      "Simulation queued",
      "The Worker is still processing the package. Refresh to see its result."
    );
    return false;
  }

  function destroy() {
    disposed = true;
    requestId++;
    abort.abort();
    snapshot = null;
  }

  return { start, refresh, projection, invoke, destroy };
}
