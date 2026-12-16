import { apiRequest } from "../../../shared/api/apiClient.js";
import { getApiResultErrorMessage } from "../../../shared/api/apiResult.js";
import { noticeError } from "../../notices/services/noticeService.js";
import { field, sameName, validId, unavailable } from "../../products/domain/schedulerJob.js";
import { createSessionJobs } from "./sessionJobs.js";

/** Only the current standalone status may grant commands. ExportId can also be a pending export job ID. */
export function createDatasetActionSession({
  datasetName,
  specification,
  onChange,
  isCurrent,
  request = apiRequest,
  onError = noticeError,
}) {
  const abort = new AbortController();
  const name = encodeURIComponent(datasetName);
  const query = `?productSpecification=${encodeURIComponent(specification)}`;
  let actions = [];
  let actionSnapshot;
  let busy = false;
  let reading;
  let revision = 0;
  let ticking = false;
  const current = () =>
    specification === "S-102" && !abort.signal.aborted && isCurrent?.() !== false;
  const publish = () => {
    if (current()) onChange?.();
  };
  const jobs = createSessionJobs({
    request,
    current,
    publish,
    reconcile: () => {
      revision++;
      actions = [];
      if (!busy && !ticking) void refresh();
    },
  });

  function available(action) {
    return (
      current() && !busy && actions.includes(action) && (action !== "Publish" || !jobs.blocked())
    );
  }

  function refresh() {
    if (!current() || busy) return Promise.resolve(false);
    if (!reading) {
      const expected = revision;
      reading = load(expected).finally(() => {
        reading = null;
        if (expected !== revision && current() && !busy) return refresh();
      });
    }
    return reading;
  }

  async function load(expected) {
    actions = [];
    publish();
    try {
      const response = await request(`products/${name}/status${query}`, {
        method: "GET",
        cache: "no-store",
        signal: abort.signal,
        timeoutMs: 15000,
      });
      if (!current() || expected !== revision || !response.success) return false;
      const data = field(response.data, "data");
      const names = field(data, "availableActions");
      const exportId = field(data, "revisionId") ?? field(data, "exportId");
      if (
        !sameName(field(data, "datasetName"), datasetName) ||
        (field(data, "productSpecification") ?? specification) !== specification ||
        field(data, "packageId") ||
        (exportId != null && !validId(exportId)) ||
        !Array.isArray(names)
      ) {
        jobs.stop();
        return false;
      }
      actionSnapshot = field(data, "actionSnapshot");
      jobs.attach({ datasetName, exportId });
      actions = names.filter((action) =>
        ["Publish", "Discard", "Hold", "Release", "Export", "CatalogueDataset"].includes(action)
      );
      return true;
    } catch {
      return false;
    } finally {
      publish();
    }
  }

  async function tick() {
    if (!current() || busy || ticking) return;
    ticking = true;
    try {
      await jobs.tick();
      if (current()) await refresh();
    } finally {
      ticking = false;
    }
  }

  async function invoke(action) {
    if (!available(action)) return false;
    busy = true;
    actions = [];
    publish();
    try {
      const command = {
        Publish: [`datasets/${name}/publications${query}`, "POST"],
        Export: [`datasets/${name}/exports${query}`, "POST"],
        CatalogueDataset: [`catalogue/${name}${query}`, "POST"],
        Discard: [`products/${name}/discard${query}`, "PUT"],
        Hold: [`products/${name}/hold${query}`, "PUT"],
        Release: [`products/${name}/hold${query}`, "DELETE"],
      }[action];
      const result = await request(command[0], {
        method: command[1],
        ...(["Publish", "Discard", "CatalogueDataset"].includes(action) && actionSnapshot
          ? { headers: { "X-Action-Snapshot": actionSnapshot } }
          : {}),
        signal: abort.signal,
        timeoutMs: 15000,
      });
      if (!current()) return false;
      if (!result.success)
        onError(
          "Dataset action failed",
          getApiResultErrorMessage(result, "The action was rejected.")
        );
      if (action === "Publish") {
        const accepted = jobs.follow(result);
        if (!accepted && result.success)
          onError(unavailable, "Refresh the dataset before retrying.");
        return accepted;
      }
      if (result.success)
        globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
      return result.success;
    } catch {
      if (current() && action === "Publish") {
        jobs.follow(null);
        onError(unavailable, "Refresh the dataset before retrying.");
      }
      return false;
    } finally {
      busy = false;
      if (current()) await refresh();
    }
  }

  function destroy() {
    abort.abort();
    jobs.stop();
    actions = [];
  }
  return {
    refresh,
    tick,
    available,
    invoke,
    destroy,
    jobMessage: jobs.message,
    jobIssue: jobs.issue,
  };
}
