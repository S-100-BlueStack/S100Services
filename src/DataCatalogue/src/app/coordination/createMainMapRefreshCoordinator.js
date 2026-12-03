export const DEFAULT_REFRESH_INTERVAL_MS = 2 * 60 * 1000;

// Adapted from ProductCatalogue's active data-source refresh coordinator.
export function createMainMapRefreshCoordinator({
  refresh,
  canRefresh,
  refreshIntervalMs = DEFAULT_REFRESH_INTERVAL_MS,
  timer = globalThis.window,
  documentRef = globalThis.document,
  now = Date.now,
}) {
  let alive = true;
  let active = false;
  let dueAt = null;
  let timeout = null;
  let automaticOperation = null;

  function clearTimer() {
    if (timeout !== null) timer.clearTimeout(timeout);
    timeout = null;
  }

  function schedule() {
    clearTimer();
    if (!active || dueAt === null) return;
    if (documentRef.hidden || documentRef.visibilityState === "hidden") return;
    timeout = timer.setTimeout(runAutoRefresh, Math.max(0, dueAt - now()));
  }

  function runAutoRefresh() {
    timeout = null;
    if (!active || documentRef.hidden || documentRef.visibilityState === "hidden") return;
    // A missed or busy slot never queues another read behind the current operation.
    dueAt = now() + refreshIntervalMs;
    schedule();
    if (automaticOperation || !canRefresh()) return;
    const operation = refresh();
    automaticOperation = operation;
    void operation.finally(() => {
      if (automaticOperation === operation) automaticOperation = null;
    });
  }

  function setActive(next) {
    if (!alive || next === active) return;
    active = next;
    if (active) {
      documentRef.addEventListener("visibilitychange", schedule);
      // Give navigation and the panel-open reuse policy first access to the Store.
      schedule();
    } else {
      // The Store retires the visit's read. A canceled transport must not hold
      // the gate for a later visit if its promise takes longer to settle.
      automaticOperation = null;
      clearTimer();
      documentRef.removeEventListener("visibilitychange", schedule);
    }
  }

  return {
    setActive,
    catalogueSettled({ loadedAt }) {
      if (!alive) return;
      dueAt = (loadedAt ?? now()) + refreshIntervalMs;
      schedule();
    },
    destroy() {
      setActive(false);
      alive = false;
    },
  };
}
