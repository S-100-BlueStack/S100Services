import { createPackageGeometryReceipts } from "./createPackageGeometryReceipts.js";

// One lifecycle owns Package HTTP reads, SDK preparation, focus, and publication.
// Replacing the previous Package only after the next one is ready avoids an empty-map flash.
export function createPackageGeometryOverlay({
  source,
  renderer,
  onStatus = () => {},
  onReceiptReconciled = () => {},
  onAoiEvidence,
  receipts = createPackageGeometryReceipts(),
}) {
  let alive = true;
  let generation = 0;
  let request = null;
  let selectedId = null;
  let prepared = null;
  let displayedId = null;
  let displayedState = null;
  let focusPending = false;
  let currentState = { status: "empty", hasGeometry: false, hasAoi: false, detailCount: 0 };

  const isCurrent = (generationId, signal) =>
    alive && generationId === generation && !signal?.aborted;
  function publish(state) {
    currentState = state;
    if (alive) onStatus(state);
  }

  async function focus() {
    if (!alive || !selectedId) return false;
    focusPending = true;
    if (!prepared || (currentState.status !== "ready" && !currentState.retained)) return false;
    focusPending = false;
    const current = generation;
    try {
      return (
        (await renderer.focus(prepared, { shouldApply: () => alive && current === generation })) !==
        false
      );
    } catch (error) {
      if (alive && current === generation && error?.name !== "AbortError") {
        publish({
          ...currentState,
          navigationError: "Package geometry could not be focused. Try again.",
        });
      }
      return false;
    }
  }

  function clearDisplayedGeometry() {
    renderer.clear();
    prepared = null;
    displayedId = null;
    displayedState = null;
  }

  function publishError(error, retained = false) {
    focusPending = false;
    onAoiEvidence?.(selectedId, "unavailable");
    publish({
      hasGeometry: false,
      hasAoi: false,
      detailCount: 0,
      ...(retained && displayedState),
      status: "error",
      retained,
      message: error?.message || "Package geometry could not be displayed.",
    });
  }

  const unsubscribe = receipts.onDenied((id, error) => {
    if (!alive) return;
    if (id === selectedId) {
      // Retire pending SDK work as well as requests in a sibling map.
      generation++;
      request?.abort();
      renderer.stop();
      clearDisplayedGeometry();
      publishError(error);
    } else if (id === displayedId) {
      clearDisplayedGeometry();
    }
  });

  async function setPackage(packageId, { reload = false, autoFocus = false, receipt } = {}) {
    if (!alive) return currentState;
    const id = packageId || null;
    if (!receipt && !reload && selectedId === id) {
      if (autoFocus) await focus();
      return currentState;
    }
    selectedId = id;
    const current = ++generation;
    request?.abort();
    renderer.stop();
    if (displayedId !== id) prepared = null;
    focusPending = autoFocus;
    if (!id) {
      onAoiEvidence?.(id, "empty");
      clearDisplayedGeometry();
      publish({ status: "empty", hasGeometry: false, hasAoi: false, detailCount: 0 });
      return currentState;
    }
    if (receipt) receipts.remember(id, receipt);
    const evidence = receipts.capture(id);
    const retainedReceipt = evidence?.receipt;
    request = new AbortController();
    const { signal } = request;
    const canPublish = () => {
      const currentEvidence = receipts.capture(id);
      return (
        isCurrent(current, signal) &&
        (currentEvidence === evidence || (!currentEvidence?.receipt && !currentEvidence?.denied))
      );
    };
    function useNewerReceipt() {
      const currentReceipt = receipts.get(id);
      return isCurrent(current, signal) && currentReceipt && currentReceipt !== retainedReceipt
        ? setPackage(id, { receipt: currentReceipt, autoFocus: focusPending })
        : currentState;
    }
    publish({ status: "loading", hasGeometry: false, hasAoi: false, detailCount: 0 });
    if (!receipt) onAoiEvidence?.(id, "pending");
    let reading = !receipt;
    try {
      const geometry =
        receipt ??
        (await source.load(id, { signal, ...(onAoiEvidence && { includeAoiEvidence: true }) }));
      reading = false;
      if (!canPublish()) return useNewerReceipt();
      const next = await renderer.prepare(geometry, { shouldApply: canPublish });
      if (!canPublish()) return useNewerReceipt();
      renderer.replace(next);
      prepared = next;
      displayedId = id;
      const hasGeometry = Boolean(next.graphics.length);
      displayedState = {
        status: hasGeometry ? "ready" : "empty",
        hasGeometry,
        hasAoi: Boolean(geometry.aoi),
        detailCount: next.detailCount,
      };
      publish(displayedState);
      if (canPublish()) {
        onAoiEvidence?.(id, "ready", receipt ? geometry.aoi : geometry.rawAoi);
      }
      if (!receipt && receipts.capture(id) === evidence && isCurrent(current, signal)) {
        receipts.reconcile(id, evidence);
        if (retainedReceipt) onReceiptReconciled(id, retainedReceipt, geometry);
      }
      if (focusPending && hasGeometry) await focus();
      return currentState;
    } catch (error) {
      if (!isCurrent(current, signal)) return currentState;
      if (reading && [401, 403, 404].includes(error?.status)) {
        if (receipts.deny(id, evidence, error)) return currentState;
        if (receipts.get(id)) return useNewerReceipt();
        // Another surface verified a newer snapshot after this read started.
        // Leave that evidence intact and expose this surface's failed read.
        clearDisplayedGeometry();
        publishError(error);
        return currentState;
      }
      if (!canPublish()) return useNewerReceipt();
      // Preserve authorized stale graphics on transient failure without
      // turning the failure into a successful read.
      let retained = displayedId === id && Boolean(prepared);
      const canRestore = () => isCurrent(current, signal) && receipts.capture(id) === evidence;
      if (!retained && retainedReceipt && canRestore()) {
        try {
          const last = await renderer.prepare(retainedReceipt, { shouldApply: canRestore });
          if (!canPublish()) return useNewerReceipt();
          if (canRestore()) {
            renderer.replace(last);
            prepared = last;
            displayedId = id;
            displayedState = {
              hasGeometry: Boolean(last.graphics.length),
              hasAoi: Boolean(retainedReceipt.aoi),
              detailCount: last.detailCount,
            };
            retained = true;
          }
        } catch {
          if (!canPublish()) return useNewerReceipt();
        }
      }
      if (!retained) clearDisplayedGeometry();
      publishError(error, retained);
      return currentState;
    }
  }

  return {
    setPackage,
    focus,
    getState: () => ({ ...currentState }),
    destroy() {
      alive = false;
      unsubscribe();
      generation++;
      request?.abort();
      prepared = null;
      renderer.stop();
      renderer.destroy();
    },
  };
}

export function packageGeometryMessage(state) {
  if (state.status === "loading") return "Loading selected Package geometry…";
  if (state.status === "error") {
    const prefix = state.retained
      ? "Showing previously verified Package geometry. The current read failed"
      : "Package geometry unavailable";
    return `${prefix}: ${state.message}`;
  }
  if (state.status === "empty") return "No Package geometry is available for this selection.";
  return [
    "Selected Package AOI displayed as a dashed outline.",
    state.detailCount
      ? `${state.detailCount} detailed Feature geometry ${state.detailCount === 1 ? "item" : "items"} displayed.`
      : "No detailed Feature geometry is available.",
    state.navigationError,
  ]
    .filter(Boolean)
    .join(" ");
}
