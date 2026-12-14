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

export function showSessionJob(container, message) {
  let line = container.querySelector(".popup-job-status");
  if (!message) {
    line?.remove();
    return;
  }
  if (!line) {
    line = document.createElement("small");
    line.className = "popup-job-status popup-label";
    line.setAttribute("role", "status");
    container.appendChild(line);
  }
  if (line.textContent !== message) line.textContent = message;
}
