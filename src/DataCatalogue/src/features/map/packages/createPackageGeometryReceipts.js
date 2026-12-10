// The selected geometry workflows share receipt identity across MapView lifetimes.
// A denial retires only evidence that was current when that read started.
export function createPackageGeometryReceipts() {
  const evidenceByPackage = new Map();
  const denialListeners = new Set();

  function capture(id) {
    return evidenceByPackage.get(id);
  }

  return {
    capture,
    get: (id) => capture(id)?.receipt,
    remember(id, receipt) {
      if (capture(id)?.receipt !== receipt) evidenceByPackage.set(id, { receipt });
    },
    reconcile(id, evidence) {
      if (evidence && capture(id) === evidence) evidenceByPackage.set(id, {});
    },
    deny(id, evidence, error) {
      if (capture(id) !== evidence) return false;
      const denied = { denied: true };
      evidenceByPackage.set(id, denied);
      for (const listener of [...denialListeners]) {
        if (capture(id) !== denied) break;
        if (denialListeners.has(listener)) listener(id, error);
      }
      return true;
    },
    onDenied(listener) {
      denialListeners.add(listener);
      return () => denialListeners.delete(listener);
    },
  };
}
