import { observeScheduler } from "../../products/services/schedulerObservation.js";
import { publicationId } from "../../products/domain/schedulerJob.js";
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
    if (JSON.stringify(owner) === JSON.stringify(next)) return;
    stop();
    owner = next;
    observation = observeScheduler({
      request,
      owner,
      current: () => current(next),
      onUpdate(state, refresh, first) {
        if (!current(next) || owner !== next) return;
        if (refresh) reconcile();
        publish();
        if (state.terminal && current(next) && owner === next) {
          if (first)
            globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
          if (current(next) && owner === next) onTerminal?.(state.terminal);
        }
      },
    });
  }

  function follow(result) {
    if (!observation || !current(owner)) return false;
    const id = publicationId(result, owner);
    void observation.follow(id);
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

// Routine job progress and success are represented by the authoritative Product statuses.
export function showSessionJob(section, issue) {
  const children = Array.from(section.children);
  let row = children.find((child) => child.classList.contains("popup-job-row"));
  if (!issue) {
    row?.remove();
    return;
  }
  if (!row) {
    row = document.createElement("div");
    row.className = "popup-row popup-status-summary popup-job-row";
    const label = document.createElement("span");
    label.className = "popup-label";
    label.textContent = "Job issue";
    const value = document.createElement("span");
    value.className = "popup-value popup-job-status";
    // An observed job issue calls for attention without changing the authoritative Product status.
    value.style.setProperty("--pc-popup-status-background", statusColorConfig[8].header);
    value.setAttribute("role", "status");
    row.append(label, value);
    // Keep exceptional feedback next to status without replacing focused metadata.
    const statusIndex = children.findIndex((child) =>
      child.classList.contains("popup-dataset-status")
    );
    const before =
      children.find((child) => child.classList.contains("popup-product-table-wrapper")) ??
      (statusIndex >= 0 ? children[statusIndex + 1] : null) ??
      null;
    section.insertBefore(row, before);
  }
  const value = row.children[1];
  const text = issue.replaceAll(" · ", "\n");
  if (value.textContent !== text) value.textContent = text;
}
