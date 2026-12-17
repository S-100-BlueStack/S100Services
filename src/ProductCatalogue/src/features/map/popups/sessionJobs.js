import { observeScheduler } from "../../products/services/schedulerObservation.js";
import { publicationId, validId } from "../../products/domain/schedulerJob.js";
import { statusColorConfig } from "../../../shared/config/colorsConfig.js";

// A session supplies the validated owner and keeps its own action snapshot and mutation guards.
export function createSessionJobs({ request, current, publish, reconcile, onTerminal }) {
  let observation;
  let owner;

  function stop() {
    observation?.destroy();
    observation = owner = null;
  }

  function attach(next) {
    if (!next || !current(next)) return;
    if (owner === next || (!next.canonical && JSON.stringify(owner) === JSON.stringify(next)))
      return;
    stop();
    owner = next;
    observation = observeScheduler({
      request,
      owner,
      current: () => current(next),
      onUpdate(state, refresh, first) {
        if (!current(next) || owner !== next) return;
        if (refresh) reconcile?.();
        publish();
        if (state.terminal && current(next) && owner === next) {
          if (first && !next.canonical)
            globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
          if (current(next) && owner === next) onTerminal?.(state.terminal);
        }
      },
    });
  }

  function follow(result, admission) {
    if (!observation || !current(owner)) return false;
    const id = owner.canonical
      ? result?.success && result.status === 202 && validId(result.data?.jobId) && admission
        ? result.data.jobId
        : null
      : publicationId(result, owner);
    if (owner.canonical && !id) return false;
    void observation.follow(id, admission);
    return Boolean(id);
  }

  return {
    attach,
    stop,
    follow,
    blocked: () => observation?.state.blocked ?? false,
    message: () => (observation && current(owner) ? observation.state.message : ""),
    issue: () => (observation && current(owner) ? observation.state.issue : ""),
    tick: () => observation?.tick(),
    ready: () => observation?.ready,
  };
}

// Keep job feedback independent of the authoritative Product status and metadata.
export function showSessionJob(section, issue, progress) {
  showJobRow(section, progress, "popup-job-progress-row", "Job status", "popup-job-progress", 9);
  showJobRow(section, issue, "popup-job-row", "Job issue", "popup-job-status", 8);
}

function showJobRow(section, message, rowClass, caption, valueClass, color) {
  const children = Array.from(section.children);
  let row = children.find((child) => child.classList.contains(rowClass));
  if (!message) {
    row?.remove();
    return;
  }
  if (!row) {
    row = document.createElement("div");
    row.className = `popup-row popup-status-summary ${rowClass}`;
    const label = document.createElement("span");
    label.className = "popup-label";
    label.textContent = caption;
    const value = document.createElement("span");
    value.className = `popup-value ${valueClass}`;
    value.style.setProperty("--pc-popup-status-background", statusColorConfig[color].header);
    value.setAttribute("role", "status");
    row.append(label, value);
    const statusIndex = children.findIndex((child) =>
      child.classList.contains("popup-dataset-status")
    );
    const before =
      (rowClass === "popup-job-progress-row"
        ? children.find((child) => child.classList.contains("popup-job-row"))
        : null) ??
      children.find((child) => child.classList.contains("popup-product-table-wrapper")) ??
      (statusIndex >= 0 ? children[statusIndex + 1] : null) ??
      null;
    section.insertBefore(row, before);
  }
  const value = row.children[1];
  const text = message.replaceAll(" · ", "\n");
  if (value.textContent !== text) value.textContent = text;
}
