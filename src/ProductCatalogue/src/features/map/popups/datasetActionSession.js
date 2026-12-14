import { apiRequest } from "../../../shared/api/apiClient.js";
import { getApiResultErrorMessage } from "../../../shared/api/apiResult.js";
import { noticeError } from "../../notices/services/noticeService.js";

/** Owns one standalone popup's action snapshot; never derives permission from presentation status. */
export function createDatasetActionSession({ datasetName, specification, onChange, isCurrent, request = apiRequest, onError = noticeError }) {
  const abort = new AbortController();
  const name = encodeURIComponent(datasetName);
  const query = `?productSpecification=${encodeURIComponent(specification)}`;
  let actions = [];
  let busy = false;
  let generation = 0;
  const current = () => specification === "S-102" && !abort.signal.aborted && isCurrent?.() !== false;
  const publish = () => { if (current()) onChange?.(); };
  const available = (action) => current() && !busy && actions.includes(action);

  async function refresh() {
    if (!current() || busy) return false;
    const id = ++generation;
    actions = [];
    publish();
    try {
      const response = await request(`products/${name}/status${query}`, { cache: "no-store", signal: abort.signal });
      if (!current() || id !== generation) return false;
      const data = response.data?.Data ?? response.data?.data;
      const owner = data?.DatasetName ?? data?.datasetName;
      const names = data?.AvailableActions ?? data?.availableActions;
      if (response.success && owner?.toUpperCase() === datasetName.toUpperCase() && Array.isArray(names))
        actions = names.filter((action) => ["Publish", "Discard", "Hold", "Release", "Export", "RetryRegistration"].includes(action));
      return response.success;
    } catch { return false; }
    finally { publish(); }
  }

  async function invoke(action) {
    if (!available(action)) return false;
    busy = true;
    generation++;
    actions = [];
    publish();
    try {
      const command = action === "Export" ? [`datasets/${name}/exports${query}`, "POST"] :
        action === "RetryRegistration" ? [`datasets/${name}/registration/retry${query}`, "POST"] :
        action === "Publish" ? [`datasets/${name}/publications${query}`, "POST"] :
        [`products/${name}/${action === "Discard" ? "discard" : "hold"}${query}`, action === "Release" ? "DELETE" : "PUT"];
      const result = await request(command[0], { method: command[1], signal: abort.signal });
      if (!result.success && current()) onError("Dataset action failed", getApiResultErrorMessage(result, "The action was rejected."));
      if (result.success && current()) globalThis.window?.dispatchEvent?.(new CustomEvent("pc-package-action-refresh"));
      return result.success;
    } catch { return false; }
    finally { busy = false; if (current()) await refresh(); }
  }

  function destroy() { abort.abort(); generation++; actions = []; }
  return { refresh, available, invoke, destroy };
}
