import { SOURCE_STATUS_REFRESH_COOLDOWN_MS } from "../../dataSources/services/sourceStatusRefreshCoordinator.js";
import { requestPopupSourceStatusRefresh } from "./popupRefreshBridge.js";

// Canonical detail is larger than the retired freshness revision. Poll only the
// attached popup, after the previous read settles, using the source cooldown.
export function startPackageMapPopupRefresh({
  sourceId,
  datasetName,
  isCurrent,
  request = requestPopupSourceStatusRefresh,
  documentRef = globalThis.document,
  schedule = globalThis.setTimeout,
  cancel = globalThis.clearTimeout,
}) {
  let stopped = false;
  let timer;
  async function tick() {
    if (stopped || !isCurrent()) return;
    if (!documentRef?.hidden) {
      await request({ sourceId, datasetName });
    }
    if (!stopped && isCurrent()) {
      timer = schedule(tick, SOURCE_STATUS_REFRESH_COOLDOWN_MS);
    }
  }
  void tick();
  return () => {
    stopped = true;
    cancel(timer);
  };
}
