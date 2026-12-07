import { validatePackageEditDraft } from "../../shared/api/packageEditor.js";

export function createPackageEditorSession({
  service,
  onChange,
  onConfirmed,
  onReadback,
  onReview,
}) {
  let alive = true;
  let state = null;
  let readRequest = null;

  function publish(patch) {
    state = { ...state, ...patch };
    onChange(state);
  }

  function snapshot() {
    if (!state) return null;
    const { changes, errors } = validatePackageEditDraft(state.base, state.draft);
    return {
      ...state,
      changes,
      errors,
      dirty: Object.keys(changes).length > 0 || Object.keys(errors).length > 0,
    };
  }

  async function read() {
    if (!alive || !state || state.pending || readRequest) return;
    const controller = new AbortController();
    const id = state.id;
    readRequest = controller;
    publish({ loading: true, readError: "", fresh: null });
    try {
      const current = await service.read(id, { signal: controller.signal });
      if (readRequest !== controller || !alive) return;
      if (current?.id !== id || !current.editContext)
        throw new Error("Edit context is unavailable.");
      if (state.review) publish({ fresh: current });
      else publish({ base: current });
      onReadback?.(current, state.review);
    } catch (error) {
      if (alive && readRequest === controller) publish({ readError: error.message });
    } finally {
      if (readRequest === controller) {
        readRequest = null;
        publish({ loading: false });
      }
    }
  }

  function close() {
    if (!state || state.pending) return false;
    readRequest?.abort();
    readRequest = null;
    state = null;
    onChange(null);
    return true;
  }

  async function save() {
    const current = snapshot();
    if (
      !alive ||
      !current ||
      current.loading ||
      current.pending ||
      current.review ||
      !current.base?.editContext?.editRevision ||
      current.base.editContext.readOnlyReason !== null ||
      !Object.keys(current.changes).length ||
      Object.keys(current.errors).length
    )
      return false;
    publish({ pending: true, message: "" });
    let receipt;
    try {
      receipt = await service.save(current.base, current.changes);
    } catch (error) {
      if (!alive) return false;
      const status = error.status;
      if ([400, 401, 403, 415].includes(status)) {
        publish({ pending: false, message: error.message });
        return false;
      }
      const uncertain = status !== 404 && status !== 409;
      publish({
        pending: false,
        review: uncertain ? "uncertain" : "conflict",
        message: uncertain
          ? "The server may have saved this edit. Current values do not identify who saved them. Review before taking another action."
          : error.reason === "staleRevision"
            ? "The Package revision changed. Review the current values before reapplying your draft."
            : error.message,
      });
      onReview?.(current.base, state.review);
      await read();
      return false;
    }
    if (!alive) return false;
    publish({ pending: false, draft: {} });
    onConfirmed?.(receipt);
    close();
    return true;
  }

  return {
    snapshot,
    open(id) {
      if (!alive || state) return;
      publish({ id, base: null, draft: {}, pending: false, review: null });
      void read();
    },
    set(field, value) {
      if (
        !state?.base?.editContext.editableFields.includes(field) ||
        state.pending ||
        state.loading ||
        state.review
      )
        return;
      const draft = { ...state.draft };
      if (value === state.base.editContext.current[field]) delete draft[field];
      else draft[field] = value;
      publish({ draft, message: "" });
    },
    reapply() {
      if (
        !state?.review ||
        state.pending ||
        state.loading ||
        state.fresh?.editContext?.readOnlyReason !== null
      )
        return false;
      const { errors } = validatePackageEditDraft(state.fresh, state.draft);
      // A prohibited field must be resolved by discarding this draft. Invalid
      // input in an otherwise editable field can be corrected after review.
      if (
        Object.keys(errors).some((field) => !state.fresh.editContext.editableFields.includes(field))
      )
        return false;
      publish({
        base: state.fresh,
        fresh: null,
        review: null,
        message: "Draft reapplied. Review it and select Save changes to submit.",
      });
      return true;
    },
    read,
    save,
    close,
    destroy() {
      alive = false;
      readRequest?.abort();
      readRequest = null;
      state = null;
    },
  };
}
