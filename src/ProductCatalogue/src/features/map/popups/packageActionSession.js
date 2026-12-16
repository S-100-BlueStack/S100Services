import { createSessionJobs } from "./sessionJobs.js";
import { field, sameName, validId, unavailable } from "../../products/domain/schedulerJob.js";
import { apiRequest } from "../../../shared/api/apiClient.js";
import { getApiResultErrorMessage } from "../../../shared/api/apiResult.js";
import {
  noticeError,
  noticeInfo,
  noticeSuccess,
  noticeWarning,
} from "../../notices/services/noticeService.js";

const REQUEST_TIMEOUT = 15000;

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
  observe = false,
  onTerminal,
  demoEnabled = isPackageDemoEnabled(),
} = {}) {
  let disposed = false;
  let started = false;
  let requestId = 0;
  let busy = false;
  let snapshot = null;
  let simulatedAccept = false;
  let hasRetiredPackage = false;
  const acknowledgedDeliveries = new Set();
  let restrictionCode = null;
  const abort = new AbortController();
  const path = `products/${encodeURIComponent(sourceName)}`;

  function current() {
    return !disposed && isCurrent?.() !== false;
  }
  function publish() {
    if (current()) onChange?.();
  }

  let selection = 0;
  let selected = observe;
  let visible = () => true;
  const jobs = createSessionJobs({
    request,
    current: (owner) =>
      current() &&
      selected &&
      visible() &&
      !hasRetiredPackage &&
      (!owner.packageId || hasActivePackage() === true),
    publish,
    reconcile: () => {
      if (!busy) void refresh();
    },
    onTerminal: (message) => {
      notify.info?.(message, sourceName);
      onTerminal?.();
    },
  });

  function select(value, isVisible = () => true) {
    selection++;
    visible = isVisible;
    selected = value;
    if (!selected) jobs.stop();
    else if (!busy) {
      // Analyze can hold a loaded Product long before its Graphic is selected.
      void refresh();
      return;
    }
    publish();
  }

  function validate(payload) {
    const data = payload?.Data ?? payload?.data;
    const pkg = data?.Package ?? data?.package;
    const actions = data?.PackageControl ?? data?.packageControl;
    const availableActions = data?.AvailableActions ?? data?.availableActions;
    const allowed = (action) =>
      Array.isArray(availableActions) && availableActions.includes(action);
    const read = (object, key) => object?.[key] ?? object?.[key[0].toLowerCase() + key.slice(1)];
    const packageId = read(pkg, "PackageId");
    const canonicalSource = read(pkg, "SourceDatasetName");
    const paused = read(actions, "Paused");
    if (
      !validId(packageId) ||
      read(pkg, "HasActivePackage") === false ||
      !Array.isArray(availableActions) ||
      read(actions, "PackageId") !== packageId ||
      canonicalSource?.toUpperCase() !== sourceName.toUpperCase() ||
      typeof paused !== "boolean"
    )
      return null;

    const resolved = typeof memberNames === "function" ? memberNames() : memberNames;
    const members = ["s101", "s57"].flatMap((key) => {
      const datasetName =
        read(read(pkg, key.toUpperCase()), "DatasetName") ?? read(pkg?.[key], "DatasetName");
      return datasetName && datasetName === resolved?.[key] ? [{ key, datasetName }] : [];
    });
    if (
      !members.length ||
      members.length !== [read(pkg, "S101"), read(pkg, "S57")].filter(Boolean).length
    )
      return null;
    const revisions = {};
    for (const { key } of members) {
      const revision = read(read(pkg, key.toUpperCase()), "RevisionId");
      if (revision != null && !validId(revision)) return null;
      revisions[key] = revision ?? null;
    }
    // Publication may target a subset; job ownership must still include every package member.
    const publicationNames = read(actions, "PublicationDatasetNames");
    const hasPublicationNames =
      Object.hasOwn(actions, "PublicationDatasetNames") ||
      Object.hasOwn(actions, "publicationDatasetNames");
    const validPublicationNames =
      Array.isArray(publicationNames) &&
      new Set(publicationNames).size === publicationNames.length &&
      publicationNames.every((name) => members.some(({ datasetName }) => datasetName === name));
    // Older action snapshots omit the list. An explicit but invalid list must not authorize Send.
    const eligibleMembers = !hasPublicationNames
      ? members
      : validPublicationNames
        ? members.filter(({ datasetName }) => publicationNames.includes(datasetName))
        : [];
    const controlVersion = read(actions, "ControlVersion");
    const validVersion = Number.isSafeInteger(controlVersion) && controlVersion >= 0;
    const rejectedDeliveryIds = read(actions, "RejectedDeliveryIds");
    const canAcknowledge =
      allowed("Acknowledge") &&
      Array.isArray(rejectedDeliveryIds) &&
      rejectedDeliveryIds.length > 0 &&
      rejectedDeliveryIds.length <= 2 &&
      rejectedDeliveryIds.every(
        (id) => /^[0-9a-f-]{36}$/i.test(id) && !acknowledgedDeliveries.has(id)
      );
    return {
      packageId,
      actionSnapshot: read(data, "ActionSnapshot"),
      owner: {
        packageId,
        packageName: canonicalSource,
        members: Object.fromEntries(members.map(({ key, datasetName }) => [key, datasetName])),
        revisions,
      },
      paused,
      controlVersion,
      canPause: validVersion && allowed("Pause"),
      canResume: validVersion && allowed("Resume"),
      canDiscard: allowed("Discard"),
      canAcknowledge,
      rejectedDeliveryIds: canAcknowledge ? rejectedDeliveryIds : [],
      canSend: allowed("Publish") && eligibleMembers.length > 0,
      canExport: allowed("Export"),
      canValidate: allowed("Validate"),
      canCatalogueDataset: allowed("CatalogueDataset"),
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
      if (selected) jobs.attach({ packageName: sourceName });
      else jobs.stop();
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
      if (hasActivePackage() !== true) return refresh();
      snapshot = response.success ? validate(response.data) : null;
      const pkg = field(field(response.data, "data"), "package");
      const sourceWithoutPackage =
        response.success &&
        field(pkg, "hasActivePackage") === false &&
        field(pkg, "packageId") == null &&
        sameName(field(pkg, "sourceDatasetName"), sourceName);
      const packageMissing =
        sourceWithoutPackage ||
        response.data?.packageAvailable === false ||
        response.data?.PackageAvailable === false ||
        response.status === 404;
      if (sourceWithoutPackage) snapshot = null;
      if (sourceWithoutPackage && selected) jobs.attach({ packageName: sourceName });
      else if (packageMissing || (response.success && !snapshot)) jobs.stop();
      else if (snapshot && selected) jobs.attach(snapshot.owner);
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
    await jobs.ready();
  }

  function projection() {
    if (!current() || !visible() || hasActivePackage() !== true) return null;
    if (!snapshot && !demoEnabled) return null;
    return {
      verified: true,
      liveVerified: Boolean(snapshot),
      identityKey,
      paused: snapshot?.paused ?? false,
      primaryAction:
        snapshot?.canAcknowledge === true || simulatedAccept
          ? "accept"
          : snapshot?.canExport
            ? "export"
            : snapshot?.canValidate
              ? "validate"
              : snapshot?.canCatalogueDataset
                ? "catalogueDataset"
                : "send",
      eligibleMembers: snapshot?.eligibleMembers ?? [],
      restrictionCode,
      actionEligibility: {
        pause: !busy && !simulatedAccept && snapshot?.canPause === true,
        resume: !busy && !simulatedAccept && snapshot?.canResume === true,
        discard: !busy && !simulatedAccept && snapshot?.canDiscard === true,
        send:
          !busy &&
          snapshot?.canSend === true &&
          !jobs.blocked() &&
          !simulatedAccept &&
          !hasRetiredPackage,
        accept: !busy && !hasRetiredPackage && snapshot?.canAcknowledge === true,
        export: !busy && !hasRetiredPackage && snapshot?.canExport === true,
        validate: !busy && !hasRetiredPackage && snapshot?.canValidate === true,
        catalogueDataset: !busy && !hasRetiredPackage && snapshot?.canCatalogueDataset === true,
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
    if (operation === "send" && !selected) {
      selected = true;
      jobs.attach(snapshot.owner);
    }
    const origin = selection;
    const validAction = () =>
      current() &&
      (operation !== "send" || (origin === selection && visible() && hasActivePackage() === true));
    try {
      const command = {
        send: {
          path: `datasets/${encodeURIComponent(sourceName)}/publications?productSpecification=S-101`,
          method: "POST",
          body: { packageId: currentPackageId },
        },
        export: {
          path: `datasets/${encodeURIComponent(sourceName)}/exports?productSpecification=S-101`,
          method: "POST",
        },
        validate: {
          path: `datasets/${encodeURIComponent(sourceName)}/validations?productSpecification=S-101`,
          method: "POST",
        },
        catalogueDataset: {
          path: `catalogue/${encodeURIComponent(sourceName)}?productSpecification=S-101`,
          method: "POST",
        },
        discard: { path: `${path}/discard?productSpecification=S-101` },
        accept: {
          path: `${path}/discard?productSpecification=S-101`,
          body: { rejectedDeliveryIds: snapshot.rejectedDeliveryIds },
        },
        pause: {
          path: `${path}/hold?productSpecification=S-101`,
        },
        resume: {
          path: `${path}/hold?productSpecification=S-101`,
          method: "DELETE",
        },
      }[operation];
      const result = await request(command.path, {
        method: command.method ?? "PUT",
        headers: {
          "Content-Type": "application/json",
          ...(["send", "discard", "validate", "catalogueDataset"].includes(operation) &&
          snapshot.actionSnapshot
            ? { "X-Action-Snapshot": snapshot.actionSnapshot }
            : {}),
        },
        body: JSON.stringify(command.body),
        signal: abort.signal,
        timeoutMs: REQUEST_TIMEOUT,
      });
      if (!validAction()) return false;
      if (!result.success) {
        if (operation === "send") jobs.follow(null);
        // An unsuccessful acceptance invalidates backend permission until a fresh snapshot.
        snapshot = null;
        notify.error?.(
          "Package action failed",
          getApiResultErrorMessage(result, "The package action was rejected.")
        );
        return false;
      }
      if (operation === "send") {
        snapshot = null;
        const accepted = jobs.follow(result);
        if (!accepted) notify.warning?.(unavailable, "Refresh the package before retrying.");
        return accepted;
      }
      if (["catalogueDataset", "validate", "export"].includes(operation)) {
        snapshot = null;
        if (operation === "catalogueDataset" && result.status === 204) {
          globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
          return true;
        }
        if (result.status !== 202 || !(result.data?.jobId ?? result.data?.JobId)) return false;
        if (operation === "export")
          notify.info?.("Export queued", "The retained source observation will be retried.");
        else if (operation === "validate")
          notify.info?.("Validation queued", "The stored exchange set will be checked again.");
        else
          notify.info?.(
            "Catalogue update queued",
            "The accepted candidates will be catalogued without redistribution."
          );
        globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
        return true;
      }
      if (operation === "accept") {
        if (result.status !== 204) {
          snapshot = null;
          return false;
        }
        hasRetiredPackage = true;
        jobs.stop();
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
          "Rejection acknowledged",
          "Rejected candidates were retired. Existing delivery decisions remain in history."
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
        jobs.stop();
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
      if (result.status !== 204) return false;
      const paused = operation === "pause";
      snapshot = null;
      notify.success?.(
        paused ? "Package paused" : "Package resumed",
        paused ? "Delivery is paused; internal processing may continue." : "Delivery pause removed."
      );
      return true;
    } catch {
      if (validAction() && operation === "send") jobs.follow(null);
      if (validAction())
        notify.error?.("Package action failed", "The package action could not be completed.");
      return false;
    } finally {
      busy = false;
      // Resume changes delivery eligibility even when product metadata and versions are unchanged.
      if (current() && !hasRetiredPackage) await refresh();
      publish();
    }
  }

  function destroy() {
    disposed = true;
    jobs.stop();
    requestId++;
    abort.abort();
    snapshot = null;
  }

  return {
    start,
    refresh,
    projection,
    invoke,
    destroy,
    select,
    jobMessage: jobs.message,
    jobIssue: jobs.issue,
  };
}
