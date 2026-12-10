import { previewAoiKey } from "../../../shared/api/bindingPreview.js";

const WAITING = { status: "loading", message: "Checking Workspace matches…" };
const WAITING_AOI = { status: "loading", message: "Waiting for current Package AOI…" };
const UNAVAILABLE = {
  status: "unavailable",
  message:
    "Expected Workspace matches are unavailable. Retry the Assignment map to verify the Package AOI.",
};
const REOPEN = { status: "unavailable", message: "Preview available after reopening the Package." };
const RECONCILE = {
  status: "unavailable",
  message: "Preview available after saved bindings are verified.",
};
const DISPLAY_ERROR = {
  status: "error",
  message: "Expected Workspace matches are unavailable. Retry the Assignment map if needed.",
};

function requestError(error) {
  const messages = {
    400: "The API rejected the Workspace preview request.",
    401: "Access to the Workspace preview was denied.",
    403: "Access to the Workspace preview was denied.",
    404: "The Package or Workstream is unavailable for preview.",
    409: "The Package is unavailable for preview. Check its saved assignment status.",
  };
  return {
    status: "error",
    message:
      messages[error?.status] ??
      (error?.name === "BindingRequestTimeoutError"
        ? "The Workspace preview timed out."
        : error?.kind === "contract"
          ? "The API returned invalid or unsupported Workspace preview data."
          : "Expected Workspace matches are unavailable."),
  };
}

export function createBindingPreviewOwner({ read, onStatus }) {
  const entries = new Map();
  const running = new Set();
  let active = true;
  let alive = true;
  let packageId = null;
  let targets = new Set();
  let block = null;
  let evidence = { status: "pending" };
  let aoiKey = null;
  const uncertainGeometry = new Set();
  let renderer = null;
  let retryAfterRead = false;

  function publish(entry, status) {
    if (entry.status === status) return;
    entry.status = status;
    onStatus(entry.pipelineId, status);
  }

  function clearPaint(entry) {
    entry.paint?.abort();
    entry.paint = null;
    entry.painted = false;
    renderer?.remove(entry.pipelineId);
  }

  function retire(entry) {
    entries.delete(entry.pipelineId);
    entry.request?.abort();
    clearPaint(entry);
    onStatus(entry.pipelineId, null);
  }

  function resetEntries() {
    for (const entry of entries.values()) retire(entry);
  }

  function isCurrent(entry) {
    return alive && active && entries.get(entry.pipelineId) === entry;
  }

  function paint(entry) {
    if (entry.paint || entry.painted || entry.failure || !entry.result) return;
    if (!renderer) {
      publish(entry, DISPLAY_ERROR);
      return;
    }
    const controller = new AbortController();
    entry.paint = controller;
    const { signal } = controller;
    const currentRenderer = renderer;
    const { workspaces } = entry.result;
    let painting;
    try {
      painting = currentRenderer.set(entry.pipelineId, workspaces, { signal });
    } catch (error) {
      painting = Promise.reject(error);
    }
    void Promise.resolve(painting)
      .then(() => {
        if (!isCurrent(entry) || signal.aborted) return;
        entry.painted = true;
        entry.ready ??= {
          status: "ready",
          names: workspaces.map(({ displayName }) => displayName),
        };
        publish(entry, entry.ready);
      })
      .catch(() => {
        if (!isCurrent(entry) || signal.aborted) return;
        entry.failure = DISPLAY_ERROR;
        publish(entry, DISPLAY_ERROR);
      })
      .finally(() => {
        if (entry.paint === controller) entry.paint = null;
      });
  }

  function start(entry) {
    const controller = new AbortController();
    entry.request = controller;
    const { signal } = controller;
    const id = packageId;
    running.add(entry);
    void Promise.resolve()
      .then(() => {
        signal.throwIfAborted();
        return read(id, entry.pipelineId, { signal });
      })
      .then((result) => {
        if (!isCurrent(entry) || signal.aborted) return;
        if (result.aoiKey !== aoiKey) {
          entry.failure = {
            status: "error",
            message:
              "Preview AOI differs from the current Package AOI. Retry the Assignment map to refresh it.",
          };
        } else {
          entry.result = result;
        }
      })
      .catch((error) => {
        if (!isCurrent(entry) || signal.aborted) return;
        entry.failure = requestError(error);
      })
      .finally(() => {
        running.delete(entry);
        entry.request = null;
        refresh();
      });
  }

  function refresh() {
    if (!active || !alive) return;
    for (const pipelineId of targets) {
      if (!entries.has(pipelineId)) entries.set(pipelineId, { pipelineId });
      const entry = entries.get(pipelineId);
      if (block || uncertainGeometry.has(packageId) || evidence.status !== "ready") {
        publish(
          entry,
          block ??
            (!uncertainGeometry.has(packageId) && evidence.status === "pending"
              ? WAITING_AOI
              : UNAVAILABLE)
        );
        continue;
      }
      if (entry.failure) publish(entry, entry.failure);
      else if (entry.result) paint(entry);
      else {
        publish(entry, WAITING);
        if (!entry.request && running.size < 2) start(entry);
      }
    }
  }

  function setEvidence(next) {
    if (next.status === "pending") {
      // A replacement map must re-establish evidence before cached results are shown.
      if (evidence.status === "ready") {
        for (const entry of entries.values()) clearPaint(entry);
      }
    } else if (next.status === "ready") {
      if (aoiKey !== null && aoiKey !== next.key) resetEntries();
      aoiKey = next.key;
      if (retryAfterRead) {
        for (const entry of entries.values()) {
          if (entry.failure === DISPLAY_ERROR && entry.result) entry.failure = null;
          else if (entry.failure) retire(entry);
        }
        retryAfterRead = false;
      }
    } else {
      aoiKey = null;
      resetEntries();
    }
    evidence = next;
    refresh();
  }

  return {
    sync(state) {
      const id = state.feature?.id ?? null;
      if (id !== packageId) {
        resetEntries();
        packageId = id;
        aoiKey = null;
        evidence = { status: "pending" };
      }
      const relations = state.record?.relations;
      targets = new Set(
        !state.loading && id && relations
          ? (state.draft?.activeIds ?? []).filter(
              (pipelineId) =>
                !Object.hasOwn(relations, pipelineId) || !relations[pipelineId]?.active
            )
          : []
      );
      block =
        state.record?.assignmentStatus === "discarded"
          ? REOPEN
          : state.saving || state.reconciliationRequired || state.pendingDecision
            ? RECONCILE
            : null;
      for (const [pipelineId, entry] of entries) {
        if (!targets.has(pipelineId) || (block && entry.status !== block)) retire(entry);
      }
      refresh();
    },
    observe(id, status, rawAoi) {
      if (!alive || id !== packageId || !id) return;
      if (status !== "ready") {
        setEvidence({ status });
        return;
      }
      try {
        setEvidence({ status, key: previewAoiKey(rawAoi) });
      } catch {
        setEvidence({ status: "unavailable" });
      }
    },
    stageGeometryReadback(id, rawAoi) {
      if (!alive || !active || !id || id !== packageId) return false;
      try {
        if (previewAoiKey(rawAoi) === aoiKey) return false;
      } catch {
        // The map may be able to display it, but it cannot verify a preview against it.
      }
      // Wait for the selected geometry overlay to publish the AOI after drawing it.
      setEvidence({ status: "unavailable" });
      return true;
    },
    setGeometryUncertain(id, uncertain) {
      if (!alive || !id || uncertainGeometry.has(id) === uncertain) return;
      if (uncertain) uncertainGeometry.add(id);
      else uncertainGeometry.delete(id);
      if (id !== packageId) return;
      if (uncertain) setEvidence({ status: "unavailable" });
      else refresh();
    },
    setRenderer(next, { retry = false } = {}) {
      for (const entry of entries.values()) clearPaint(entry);
      renderer = next;
      retryAfterRead = retry;
      setEvidence({ status: "pending" });
    },
    rendererFailed() {
      for (const entry of entries.values()) {
        if (!entry.result) continue;
        clearPaint(entry);
        entry.failure = DISPLAY_ERROR;
      }
      refresh();
    },
    status: (pipelineId) => entries.get(pipelineId)?.status ?? null,
    retry(pipelineId) {
      const entry = entries.get(pipelineId);
      if (
        !entry?.failure ||
        block ||
        uncertainGeometry.has(packageId) ||
        evidence.status !== "ready"
      )
        return;
      retire(entry);
      refresh();
    },
    setActive(value) {
      if (active === value) return;
      active = value;
      if (!active) resetEntries();
      else refresh();
    },
    destroy() {
      alive = false;
      resetEntries();
      renderer = null;
      uncertainGeometry.clear();
    },
  };
}
