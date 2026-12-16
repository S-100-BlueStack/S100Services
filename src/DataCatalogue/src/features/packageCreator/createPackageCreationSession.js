import { packageReferenceRequest } from "../../shared/api/packageReferences.js";
import { canImport, WORK_ZONE } from "./archiveDraft.js";

export function createPackageCreationSession({
  service,
  archiveService,
  onCatalogueChange,
  onState,
}) {
  let alive = true;
  let request = null;
  let reconciliation = null;
  let state = { status: "draft" };

  function publish(next) {
    state = next;
    if (alive) onState(state);
  }

  function accept(result) {
    if (result.status === "confirmed" || result.status === "unknown") {
      onCatalogueChange({
        membership: result.status === "unknown" || result.item.pipelineIds.length > 0,
      });
    }
    publish(
      result.status === "confirmed" ? { ...result, submittedUri: request.absoluteUri } : result
    );
  }

  return {
    snapshot: () => state,
    selectArchive(file) {
      if (!alive || !state.archive || state.file || state.status !== "draft") return;
      publish({ ...state, file });
    },
    async importArchive(categories, referencedPackageIds = []) {
      if (!alive || !canImport(state, categories)) return;
      const references = packageReferenceRequest(referencedPackageIds);
      const { file } = state;
      let { receipt } = state;
      const draft = { archive: true, file };
      if (!receipt) {
        const uploading = { ...draft, status: "pending", stage: "upload" };
        publish(uploading);
        const upload = await archiveService.upload(file, WORK_ZONE.id);
        if (!alive || state !== uploading) return;
        if (!upload.receipt) {
          publish({ ...uploading, ...upload });
          return;
        }
        receipt = upload.receipt;
      }
      const { category, absoluteUri } = receipt;
      receipt = { category, absoluteUri, ...references };
      const creating = { ...draft, receipt, status: "pending", stage: "create" };
      publish(creating);
      const result = await archiveService.create(receipt);
      if (!alive || state !== creating) return;
      // Only a dispatched Package mutation can affect membership. Recovery reads
      // must not repeat this notification, even if they later reveal bindings.
      if (result.status !== "rejected") {
        onCatalogueChange({
          membership: result.status !== "confirmed" || result.item.pipelineIds.length > 0,
        });
      }
      publish({ ...creating, ...result });
    },
    async submit(payload) {
      if (!alive || state.archive || !["draft", "rejected"].includes(state.status)) return;
      request = payload;
      publish({ status: "pending" });
      let result;
      try {
        result = await service.create(request);
      } catch (error) {
        result = { status: "unknown", message: error.message };
      }
      if (alive) accept(result);
    },
    async reconcile() {
      if (!alive || state.status !== "unknown" || !state.knownId || reconciliation) return;
      const current = state;
      reconciliation = new AbortController();
      const controller = reconciliation;
      publish({ ...current, checking: true });
      try {
        if (current.archive) {
          const item = await archiveService.reconcile(current.knownId, current.receipt, {
            signal: controller.signal,
          });
          if (alive && !controller.signal.aborted) {
            publish({ ...current, status: "confirmed", item, readError: null });
          }
          return;
        }
        const item = await service.reconcile(current.knownId, request, {
          signal: controller.signal,
        });
        if (alive) accept({ status: "confirmed", item });
      } catch (error) {
        if (!alive || controller.signal.aborted) return;
        const message = `Read-only check failed: ${error.message}`;
        publish(current.archive ? { ...current, readError: message } : { ...current, message });
      } finally {
        if (controller === reconciliation) reconciliation = null;
      }
    },
    suspendArchive() {
      if (!state.archive) return;
      // Navigation normally refuses these transitions. Forced teardown must
      // retire a pending upload before it can dispatch the second POST.
      if (state.status === "pending") {
        state = { ...state, status: "unknown", message: "Operation interrupted." };
        if (state.stage === "create") onCatalogueChange({ membership: true });
      }
      if (reconciliation) {
        reconciliation.abort();
        reconciliation = null;
        state = { ...state, checking: false };
      }
    },
    reset({ abandon = false, archive = state.archive } = {}) {
      if (
        !alive ||
        state.status === "pending" ||
        reconciliation ||
        (state.status === "unknown" && !abandon)
      ) {
        return false;
      }
      request = null;
      publish({ status: "draft", archive });
      return true;
    },
    destroy() {
      alive = false;
      reconciliation?.abort();
      // A dispatched create has a deadline and may already be committing on the server.
    },
  };
}
