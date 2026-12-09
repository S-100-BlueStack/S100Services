import { GEOMETRY_FIELDS } from "../../shared/api/packageGeometryEvidence.js";
import {
  sameGeometryValue,
  serializeGeometryEdit,
} from "../../shared/api/packageGeometryEditor.js";
import {
  DESCRIPTION_FIELD,
  sameDescriptionSnapshot,
} from "../../shared/domain/packageDescriptions.js";
import { validatePackageEditDraft } from "../../shared/api/packageEditor.js";

function paired(id, details, geometry) {
  return (
    details?.id === id &&
    geometry?.id === id &&
    details.editContext?.editRevision === geometry.context.editRevision
  );
}

function detailsProof(base, fresh) {
  if (!base || !fresh || base.category !== fresh.category) return false;
  const { editRevision: _previous, ...before } = base.editContext;
  const { editRevision: _latest, ...after } = fresh.editContext;
  return sameGeometryValue(before, after);
}

function geometryProof(base, fresh, operations) {
  if (!Object.keys(operations).length) return true;
  if (!base || !fresh || fresh.context.readOnlyReason !== null) return false;
  const calculate = operations.aoi?.mode === "calculate";
  return GEOMETRY_FIELDS.every((field, index) => {
    const operation = operations[field];
    if (!operation && !calculate) return true;
    const before = base.context.fields[index];
    const after = fresh.context.fields[index];
    return (
      sameGeometryValue(base.groups[index], fresh.groups[index]) &&
      sameGeometryValue(before, after) &&
      (!operation || after.allowedModes.includes(operation.mode))
    );
  });
}

export function createPackageEditorSession({
  service,
  onChange,
  onConfirmed,
  onReadback,
  onReview,
  onGeometryOutcome,
  captureGeometryReadback,
  onGeometryReadback,
  onGeometryPreviewUncertain,
}) {
  let alive = true;
  let state = null;
  let readRequest = null;
  let originalRequest = null;
  let siblingRequest = null;
  let unfinishedGeometryRecovery = null;
  let canPublishFreshGeometry;
  const combined = typeof service.readGeometry === "function";
  const revision = (item) => item?.editContext?.editRevision;
  const coherent = () =>
    !combined ||
    (!state.readError && !state.geometryReadError && paired(state.id, state.base, state.geometry));
  function retireOriginal() {
    originalRequest?.abort();
    originalRequest = null;
    return { originalOpen: false, original: null, originalError: "", originalLoading: false };
  }

  function publish(patch) {
    state = { ...state, ...patch };
    onChange(state);
  }

  function canReapplyDescriptions() {
    const { changes } = validatePackageEditDraft(state.base, state.draft);
    if (!Object.hasOwn(changes, DESCRIPTION_FIELD)) return true;
    const base = state.base?.editContext;
    const fresh = state.fresh?.editContext;
    return (
      state.fresh?.id === state.id &&
      Boolean(fresh?.editRevision) &&
      fresh.editableFields.includes(DESCRIPTION_FIELD) &&
      sameDescriptionSnapshot(base.currentDescriptions, fresh.currentDescriptions) &&
      sameDescriptionSnapshot(base.original?.descriptions, fresh.original?.descriptions)
    );
  }

  function snapshot() {
    if (!state) return null;
    const { changes, errors } = validatePackageEditDraft(state.base, state.draft);
    return {
      ...state,
      changes,
      errors,
      dirty:
        Object.keys(changes).length > 0 ||
        Object.keys(errors).length > 0 ||
        Object.keys(state.operations).length > 0,
      coherent: coherent(),
      geometryReapplyBlocked:
        Boolean(state.review && state.freshGeometry) &&
        !geometryProof(state.geometry, state.freshGeometry, state.operations),
      canReview: !combined || paired(state.id, state.fresh, state.freshGeometry),
      descriptionReapplyBlocked: Boolean(state.review && state.fresh) && !canReapplyDescriptions(),
    };
  }

  async function callRead(reader, id, signal) {
    return reader(id, { signal });
  }

  async function read({ recoveryAttempt = false } = {}) {
    if (!alive || !state || state.pending || readRequest) return;
    const controller = new AbortController();
    const id = state.id;
    const previousGeometry = state.geometry;
    const recoveryKind = state.recoveryKind;
    const canPublish = combined ? captureGeometryReadback?.(id) : undefined;
    canPublishFreshGeometry = undefined;
    readRequest = controller;
    publish({
      loading: true,
      readError: "",
      geometryReadError: "",
      fresh: null,
      freshGeometry: null,
    });
    const detailsRead = callRead(service.read, id, controller.signal);
    const geometryRead = combined ? callRead(service.readGeometry, id, controller.signal) : null;
    const [details, geometry] = await Promise.allSettled([detailsRead, geometryRead]);
    if (readRequest !== controller || !alive) return;
    readRequest = null;
    const current =
      details.status === "fulfilled" && details.value?.id === id && details.value.editContext
        ? details.value
        : null;
    const currentGeometry =
      geometry.status === "fulfilled" && geometry.value?.id === id ? geometry.value : null;
    const readError = !current && (details.reason?.message ?? "Edit context is unavailable.");
    const geometryReadError =
      combined &&
      !currentGeometry &&
      (geometry.reason?.message ?? "Geometry edit context is unavailable.");
    const mismatch = current && currentGeometry && !paired(id, current, currentGeometry);
    const review = (state.review === "pair" ? null : state.review) || (mismatch ? "pair" : null);
    publish({
      loading: false,
      readError,
      geometryReadError,
      review,
      ...(review
        ? {
            fresh: current,
            freshGeometry: currentGeometry,
            ...(review === "pair" && {
              message: "The Package revision differed between reads. Retry both reads.",
            }),
          }
        : {
            base: current ?? state.base,
            geometry: currentGeometry ?? state.geometry,
            ...retireOriginal(),
          }),
    });
    if (!alive || state?.id !== id) return;
    if (current && !mismatch) onReadback?.(current, review, recoveryKind);
    if (!paired(id, current, currentGeometry)) return;
    if (review) canPublishFreshGeometry = canPublish;
    if (!review || recoveryKind === "geometry") {
      const aoiChanged = Boolean(
        previousGeometry &&
        !sameGeometryValue(previousGeometry.groups[0], currentGeometry.groups[0])
      );
      onGeometryReadback?.(currentGeometry, {
        recoveryKind,
        recoveryAttempt,
        aoiChanged,
        canPublish,
      });
    }
    return currentGeometry;
  }

  function close() {
    if (!state || state.pending) return false;
    // Leaving review must queue unresolved spatial work before workflow navigation.
    unfinishedGeometryRecovery?.();
    readRequest?.abort();
    readRequest = null;
    retireOriginal();
    state = null;
    onChange(null);
    return true;
  }

  async function openOriginal({ retry = false } = {}) {
    if (!alive || !state?.geometry || state.pending || state.loading || state.review) return;
    if (originalRequest) {
      publish({ originalOpen: true });
      return;
    }
    if (state.original || (state.originalError && !retry)) {
      publish({ originalOpen: true });
      return;
    }
    const controller = new AbortController();
    const base = state.geometry;
    originalRequest = controller;
    publish({ originalOpen: true, originalLoading: true, originalError: "" });
    try {
      const result = await service.readGeometry(state.id, {
        signal: controller.signal,
        original: true,
      });
      if (!alive || originalRequest !== controller) return;
      if (
        base.context.editRevision !== result.context.editRevision ||
        !sameGeometryValue(base.groups, result.groups)
      ) {
        publish({
          ...retireOriginal(),
          review: "conflict",
          message: "Original belongs to a different Package revision. Reload current values.",
        });
        return;
      }
      publish({ original: result, originalLoading: false });
    } catch (error) {
      if (alive && originalRequest === controller)
        publish({ originalError: error.message, originalLoading: false });
    } finally {
      if (originalRequest === controller) originalRequest = null;
    }
  }

  async function save(kind = "details") {
    const current = snapshot();
    const spatial = kind === "geometry";
    if (
      !alive ||
      !current ||
      current.loading ||
      current.pending ||
      current.review ||
      originalRequest ||
      !current.coherent ||
      !revision(current.base)
    )
      return false;
    if (spatial) {
      try {
        serializeGeometryEdit(current.geometry, current.operations);
      } catch (error) {
        publish({ geometryMessage: error.message });
        return false;
      }
    } else if (
      current.base.editContext.readOnlyReason !== null ||
      !Object.keys(current.changes).length ||
      Object.keys(current.errors).length
    )
      return false;
    publish({
      pending: true,
      pendingKind: kind,
      ...(spatial ? { geometryMessage: "" } : { message: "" }),
    });
    let receipt;
    let changed;
    try {
      if (spatial)
        ({ receipt, changed } = await service.saveGeometry(current.geometry, current.operations));
      else receipt = await service.save(current.base, current.changes);
    } catch (error) {
      if (!alive) return false;
      const status = error.status;
      if ([400, 401, 403, 413, 415, 422, 429].includes(status)) {
        publish({ pending: false, [spatial ? "geometryMessage" : "message"]: error.message });
        return false;
      }
      const uncertain = status !== 404 && status !== 409;
      publish({
        pending: false,
        review: uncertain ? "uncertain" : "conflict",
        recoveryKind: kind,
        message: uncertain
          ? "The server may have saved this edit. Current values do not identify who saved them. Review before taking another action."
          : error.reason === "staleRevision"
            ? "The Package revision changed. Review the current values before reapplying your draft."
            : error.message,
      });
      if (!spatial) onReview?.(current.base, state.review);
      if (spatial && uncertain) {
        if (current.operations.aoi) onGeometryPreviewUncertain?.(current.id, true);
        const finishRecovery = (verified) => {
          if (!alive || unfinishedGeometryRecovery !== finishRecovery) return;
          unfinishedGeometryRecovery = null;
          const observedAoiChange =
            verified && !sameGeometryValue(current.geometry.groups[0], verified.groups[0]);
          // An unchanged or unknown head may still accept the original write.
          // An advanced head rules out a later commit at the attempted revision.
          const observedRevision = verified?.context.editRevision;
          const mightStillCommit =
            !observedRevision || observedRevision === current.geometry.context.editRevision;
          onGeometryOutcome?.({
            id: current.id,
            uncertain: true,
            current: verified,
            aoiChanged: Boolean(observedAoiChange || (mightStillCommit && current.operations.aoi)),
            observedAoiChange: Boolean(observedAoiChange),
          });
          if (current.operations.aoi && verified && !mightStillCommit) {
            onGeometryPreviewUncertain?.(current.id, false);
          }
        };
        unfinishedGeometryRecovery = finishRecovery;
        finishRecovery(await read({ recoveryAttempt: true }));
      } else {
        await read({ recoveryAttempt: spatial });
      }
      return false;
    }
    if (!alive) return false;
    const receiptRevision = spatial ? receipt.context.editRevision : revision(receipt);
    const advanced = receiptRevision !== revision(current.base);
    if (!combined) {
      publish({ pending: false, draft: {} });
      onConfirmed?.(receipt);
      close();
      return true;
    }
    publish({
      ...(spatial
        ? {
            geometry: receipt,
            operations: {},
            geometryMessage: advanced
              ? "Geometry saved."
              : "Geometry already matches the saved values.",
          }
        : {
            base: receipt,
            draft: {},
            message: advanced ? "Details saved." : "Details already match the saved values.",
          }),
      ...(advanced && retireOriginal()),
    });
    if (!advanced) {
      publish({ pending: false });
      return true;
    }
    if (spatial)
      onGeometryOutcome?.({ id: current.id, receipt, aoiChanged: changed.includes("aoi") });
    else onConfirmed?.(receipt);

    let fresh = null;
    let freshGeometry = null;
    const controller = new AbortController();
    const canPublish = captureGeometryReadback?.(current.id);
    siblingRequest = controller;
    try {
      if (spatial) {
        fresh = await service.read(current.id, { signal: controller.signal });
        freshGeometry = receipt;
      } else {
        fresh = receipt;
        freshGeometry = await service.readGeometry(current.id, { signal: controller.signal });
      }
    } catch {
      // The confirmed side stays visible when its sibling read is unavailable.
    } finally {
      if (siblingRequest === controller) siblingRequest = null;
    }
    if (!alive) return false;
    const matches = paired(current.id, fresh, freshGeometry);
    const safe = spatial
      ? !Object.keys(current.draft).length || detailsProof(current.base, fresh)
      : geometryProof(current.geometry, freshGeometry, current.operations);
    canPublishFreshGeometry = matches && !safe ? canPublish : undefined;
    if (matches && safe) publish({ base: fresh, geometry: freshGeometry, pending: false });
    else
      publish({
        pending: false,
        review: "conflict",
        fresh,
        freshGeometry,
        recoveryKind: kind,
        message:
          "Save confirmed. Review the current Package before continuing with the other panel.",
      });
    return true;
  }

  function setGeometryOperations(changes) {
    if (!state?.geometry || state.pending || state.loading || state.review || !coherent())
      return false;
    const fields = state.geometry.context.fields;
    if (
      Object.entries(changes).some(([field, operation]) => {
        const index = GEOMETRY_FIELDS.indexOf(field);
        return index < 0 || (operation && !fields[index]?.allowedModes.includes(operation.mode));
      })
    )
      return false;
    const operations = { ...state.operations };
    for (const [field, operation] of Object.entries(changes)) {
      if (operation) operations[field] = operation;
      else delete operations[field];
    }
    publish({ operations, geometryMessage: "" });
    return true;
  }

  return {
    snapshot,
    open(id) {
      if (!alive || state) return;
      publish({
        id,
        base: null,
        geometry: null,
        draft: {},
        operations: {},
        pending: false,
        review: null,
      });
      void read();
    },
    setGeometry(field, operation) {
      return setGeometryOperations({ [field]: operation });
    },
    setGeometryOperations,
    discardGeometryDraft(field) {
      if (!state?.review || state.pending || state.loading) return;
      const operations = { ...state.operations };
      delete operations[field];
      publish({ operations });
    },
    openOriginal,
    closeOriginal() {
      if (!state || state.pending) return;
      publish({ originalOpen: false });
    },
    set(field, value) {
      if (
        !state?.base?.editContext.editableFields.includes(field) ||
        state.pending ||
        state.loading ||
        state.review ||
        !coherent()
      )
        return;
      const draft = { ...state.draft };
      if (value === state.base.editContext.current[field]) delete draft[field];
      else draft[field] = value;
      publish({ draft, message: "" });
    },
    discardDescriptionDraft() {
      if (
        !state?.review ||
        state.pending ||
        state.loading ||
        !Object.hasOwn(state.draft, DESCRIPTION_FIELD)
      )
        return false;
      const draft = { ...state.draft };
      delete draft[DESCRIPTION_FIELD];
      publish({
        draft,
        message:
          state.review === "uncertain"
            ? "Local description changes discarded. The server may have saved the earlier edit. Review the current values before continuing."
            : "Local description changes discarded. Review the current values before continuing.",
      });
      return true;
    },
    reapply() {
      if (
        !state?.review ||
        state.pending ||
        state.loading ||
        state.fresh?.editContext?.readOnlyReason !== null ||
        !state.fresh.editContext.editRevision ||
        !canReapplyDescriptions() ||
        (combined &&
          (!paired(state.id, state.fresh, state.freshGeometry) ||
            !geometryProof(state.geometry, state.freshGeometry, state.operations)))
      )
        return false;
      const draft = { ...state.draft };
      const previous = validatePackageEditDraft(state.base, draft);
      if (!Object.hasOwn(previous.changes, DESCRIPTION_FIELD)) delete draft[DESCRIPTION_FIELD];
      const { errors } = validatePackageEditDraft(state.fresh, draft);
      // A prohibited field must be resolved by discarding this draft. Invalid
      // input in an otherwise editable field can be corrected after review.
      if (
        Object.keys(errors).some((field) => !state.fresh.editContext.editableFields.includes(field))
      )
        return false;
      publish({
        base: state.fresh,
        draft,
        ...(combined && { geometry: state.freshGeometry, ...retireOriginal() }),
        fresh: null,
        freshGeometry: null,
        review: null,
        recoveryKind: null,
        readError: "",
        geometryReadError: "",
        message: combined
          ? "Drafts reapplied. Review each panel before saving."
          : "Draft reapplied. Review it and select Save changes to submit.",
      });
      if (combined) onGeometryReadback?.(state.geometry, { canPublish: canPublishFreshGeometry });
      canPublishFreshGeometry = undefined;
      return true;
    },
    read,
    save,
    saveGeometry: () => save("geometry"),
    close,
    destroy() {
      alive = false;
      unfinishedGeometryRecovery = null;
      siblingRequest?.abort();
      siblingRequest = null;
      readRequest?.abort();
      readRequest = null;
      retireOriginal();
      state = null;
    },
  };
}
