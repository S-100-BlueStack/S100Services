import { observeScheduler } from "../../products/services/schedulerObservation.js";
import { publicationId } from "../../products/domain/schedulerJob.js";

// A session supplies the validated owner and keeps its own action snapshot and mutation guards.
export function createSessionJobs({ request, current, publish, reconcile, onTerminal }) {
  let observation;
  let owner;

  function stop() {
    observation?.destroy();
    observation = owner = null;
  }

  function attach(next) {
    if (!current() || !next) return;
    if (JSON.stringify(owner) === JSON.stringify(next)) return;
    stop();
    owner = next;
    observation = observeScheduler({
      request,
      owner,
      current,
      onUpdate(state, refresh, first) {
        if (!current() || owner !== next) return;
        if (refresh) reconcile();
        publish();
        if (state.terminal && current()) {
          if (first)
            globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
          if (current()) onTerminal?.(state.terminal);
        }
      },
    });
  }

  function follow(result) {
    if (!observation || !current()) return false;
    const id = publicationId(result, owner);
    void observation.follow(id);
    return Boolean(id);
  }

  return {
    attach,
    stop,
    follow,
    blocked: () => observation?.state.blocked ?? false,
    message: () => observation?.state.message ?? "",
    tick: () => observation?.tick(),
    ready: () => observation?.ready,
  };
}

export function showSessionJob(section, message) {
  const children = Array.from(section.children);
  let row = children.find((child) => child.classList.contains("popup-job-row"));
  if (!message) {
    row?.remove();
    return;
  }
  if (!row) {
    row = document.createElement("div");
    row.className = "popup-row popup-job-row";
    const label = document.createElement("span");
    label.className = "popup-label";
    label.textContent = "Jobs";
    const value = document.createElement("span");
    value.className = "popup-value popup-job-status";
    value.setAttribute("role", "status");
    row.append(label, value);
    // Keep ENC jobs above the member table and standalone jobs beside Status.
    // Job-only updates reconcile this row without replacing focused metadata.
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
  const text = message.replaceAll(" · ", "\n");
  if (value.textContent !== text) value.textContent = text;
}
