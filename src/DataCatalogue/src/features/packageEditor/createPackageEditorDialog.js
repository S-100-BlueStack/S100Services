import { bindPackageEditorBackdrop } from "./bindPackageEditorBackdrop.js";
import { createPackageGeometryPanel } from "./createPackageGeometryPanel.js";
import { validateDescriptionDraft } from "../../shared/domain/packageDescriptions.js";
import { createDescriptionEvidence } from "../../shared/ui/createDescriptionEvidence.js";
import { createDescriptionDraftControls } from "./createDescriptionDraftControls.js";
import { createPackageEditorSession } from "./createPackageEditorSession.js";
import {
  comparisonTable,
  editReadOnlyMessage,
  renderPackageEditorContext,
  renderOriginalPackage,
  textElement,
} from "./packageEditorPresentation.js";
import { packageValueLabel } from "../../shared/domain/packageMetadata.js";
import { UNPRIORITIZED_SEVERITY } from "../../shared/domain/severity.js";

export function createPackageEditorDialog({
  host,
  service,
  onConfirmed,
  onReadback,
  onReview,
  onOpenChange,
  createGeometryMap,
  onGeometryOutcome,
  captureGeometryReadback,
  onGeometryReadback,
  onGeometryPreviewUncertain,
}) {
  const combined = typeof service.readGeometry === "function";
  const dialog = document.createElement("dialog");
  dialog.className = "dc-assignment-dialog dc-package-editor";
  dialog.setAttribute("aria-labelledby", "dc-package-editor-title");
  const title = textElement("h2", "Edit package");
  title.id = "dc-package-editor-title";
  title.tabIndex = -1;
  title.setAttribute("autofocus", "");
  const identity = textElement("p", "", "dc-package-editor__identity");
  const notice = textElement("p", "");
  notice.setAttribute("role", "status");
  const detailsStatus = textElement("p", "", "dc-package-editor__details-status");
  detailsStatus.setAttribute("role", "status");
  const fields = document.createElement("div");
  fields.className = "dc-package-editor__body";
  fields.tabIndex = 0;
  fields.setAttribute("role", "region");
  fields.setAttribute("aria-label", "Package context");
  const form = document.createElement("form");
  const actions = document.createElement("div");
  actions.className = "dc-assignment-toolbar dc-package-editor__actions";
  function button(label, action) {
    const control = textElement("button", label);
    control.type = "button";
    control.addEventListener("click", action);
    actions.append(control);
    return control;
  }
  const retry = button("Retry read", () => void editor.read());
  const reapply = button("Reapply draft", () => editor.reapply());
  const discardDescriptions = button("Discard description changes", () => {
    if (window.confirm("Discard the local description changes and keep other edits?")) {
      editor.discardDescriptionDraft();
      (reapply.hidden || reapply.disabled ? cancel : reapply).focus({ preventScroll: true });
    }
  });
  const cancel = button(combined ? "Close" : "Cancel", () => allowClose());
  const save = button(combined ? "Save details" : "Save changes", () => {});
  save.type = "submit";
  form.addEventListener("submit", (event) => {
    event.preventDefault();
    if (!geometry?.busy()) void editor.save();
  });
  form.append(fields, ...(combined ? [detailsStatus] : []), actions);
  const header = document.createElement("header");
  header.className = "dc-package-editor__header";
  header.append(title, identity);
  const geometry = combined
    ? createPackageGeometryPanel({
        createMap: createGeometryMap,
        getEditor: () => editor,
        onInteraction(busy) {
          if (busy) save.disabled = true;
          else updateSave(editor.snapshot());
        },
      })
    : null;
  let choosePanel;
  if (geometry) {
    dialog.classList.add("dc-package-editor--combined");
    header.append(cancel);
    const panels = document.createElement("div");
    panels.className = "dc-package-editor__panes";
    const tabs = document.createElement("div");
    tabs.className = "dc-package-editor__panel-switch dc-assignment-toolbar";
    tabs.setAttribute("role", "group");
    tabs.setAttribute("aria-label", "Editor panels");
    const geometryTab = button("Geometry", () => choosePanel(true));
    const detailsTab = button("Details", () => choosePanel(false));
    tabs.append(geometryTab, detailsTab);
    geometry.element.id = "package-editor-geometry";
    form.id = "package-editor-details";
    form.setAttribute("aria-label", "Details");
    geometryTab.setAttribute("aria-controls", geometry.element.id);
    detailsTab.setAttribute("aria-controls", form.id);
    choosePanel = (showGeometry) => {
      panels.dataset.panel = showGeometry ? "geometry" : "details";
      geometryTab.setAttribute("aria-pressed", String(showGeometry));
      detailsTab.setAttribute("aria-pressed", String(!showGeometry));
    };
    panels.append(geometry.element, form);
    const reviewActions = document.createElement("div");
    reviewActions.className = "dc-package-editor__review dc-assignment-toolbar";
    reviewActions.append(retry, reapply, discardDescriptions);
    dialog.append(header, tabs, notice, reviewActions, panels);
  } else dialog.append(header, notice, form);
  host.append(dialog);
  let opener = null;
  let base = null;
  let review = null;
  let fresh = null;
  let reviewedDraft = null;
  let descriptionControls = null;
  const controls = new Map();

  function addTextField(field, label, value, draftValue, canClear) {
    const input = document.createElement("input");
    input.setAttribute("aria-label", label);
    input.value = value ?? "";
    const initial = input.value;
    input.value = draftValue ?? "";
    input.placeholder = "Unspecified";
    input.addEventListener("input", () => {
      const current = input.value;
      editor.set(field, current === initial ? value : canClear && current === "" ? null : current);
    });
    return { row: input, input, buttons: [] };
  }

  function addSeverity(value) {
    const row = document.createElement("div");
    row.className = "dc-package-editor__field";
    const mode = document.createElement("select");
    const input = document.createElement("input");
    input.inputMode = "numeric";
    input.setAttribute("aria-label", "Custom severity");
    const kinds = [
      ...(value === null ? [["unspecified", "Unspecified"]] : []),
      ["highest", "Highest priority"],
      ["custom", "Custom severity"],
      ["none", "Not prioritized"],
    ];
    for (const [key, caption] of kinds) mode.append(new Option(caption, key));
    mode.setAttribute("aria-label", "Severity");
    row.append(mode, input);
    const reflect = (current) => {
      mode.value =
        current === null
          ? "unspecified"
          : current === "0"
            ? "highest"
            : current === UNPRIORITIZED_SEVERITY
              ? "none"
              : "custom";
      input.hidden = mode.value !== "custom";
      input.value = current ?? "";
    };
    mode.addEventListener("change", () => {
      input.hidden = mode.value !== "custom";
      const next = { unspecified: null, highest: "0", none: UNPRIORITIZED_SEVERITY }[mode.value];
      editor.set("severity", mode.value === "custom" ? input.value : next);
    });
    input.addEventListener("input", () => editor.set("severity", input.value));
    reflect(value);
    return { row, input, buttons: [mode], reflect };
  }

  function updateSave(state) {
    if (!state) return;
    save.disabled = Boolean(
      state.pending ||
      state.loading ||
      state.review ||
      !state.coherent ||
      state.originalLoading ||
      state.base?.editContext.readOnlyReason ||
      !Object.keys(state.changes).length ||
      Object.keys(state.errors).length ||
      geometry?.busy()
    );
  }

  function render(snapshot) {
    if (!snapshot) {
      geometry?.close();
      dialog.close();
      if (opener?.isConnected) opener.focus({ preventScroll: true });
      opener = null;
      onOpenChange(false);
      return;
    }
    const {
      base: item,
      review: decision,
      fresh: latest,
      draft,
      pending,
      loading,
      readError,
      message,
    } = snapshot;
    const state = editor.snapshot();
    const context = item?.editContext;
    const reason = (decision ? latest?.editContext : context)?.readOnlyReason;
    if (
      base !== item ||
      review !== decision ||
      fresh !== latest ||
      (decision && reviewedDraft !== draft)
    ) {
      base = item;
      review = decision;
      fresh = latest;
      reviewedDraft = decision ? draft : null;
      descriptionControls = null;
      controls.clear();
      fields.replaceChildren();
      if (decision && context) {
        const scalars = Object.entries(draft).filter(([field]) => field !== "descriptions");
        if (scalars.length) {
          fields.append(
            comparisonTable(
              ["Originally edited", "Current", "Your draft"],
              scalars.map(([field, value]) => ({
                field,
                changed: Boolean(
                  latest && context.current[field] !== latest.editContext.current[field]
                ),
                values: [
                  packageValueLabel(field, context.current[field]),
                  latest
                    ? packageValueLabel(field, latest.editContext.current[field])
                    : "Unavailable",
                  packageValueLabel(field, value),
                ],
              }))
            )
          );
        }
        if (Object.hasOwn(draft, "descriptions")) {
          const { resolved } = validateDescriptionDraft(
            draft.descriptions,
            context.currentDescriptions,
            context.original?.descriptions
          );
          fields.append(
            textElement("h3", "Description review"),
            createDescriptionEvidence("Originally edited", context.currentDescriptions),
            createDescriptionEvidence("Current", latest?.editContext.currentDescriptions),
            createDescriptionEvidence("Your draft", resolved)
          );
        }
      }
      const displayItem = (decision && latest) || item;
      if (displayItem?.editContext) {
        if (!decision && context.editableFields.includes("descriptions")) {
          descriptionControls = createDescriptionDraftControls(
            context,
            draft.descriptions,
            (value) => editor.set("descriptions", value)
          );
        }
        renderPackageEditorContext(fields, displayItem, {
          reviewedFields: decision ? Object.keys(draft) : [],
          descriptionControl: descriptionControls?.element,
          createControl: decision
            ? null
            : (field, label) => {
                const old = context.current[field];
                const value = Object.hasOwn(draft, field) ? draft[field] : old;
                const control =
                  field === "severity"
                    ? addSeverity(old)
                    : addTextField(field, label, old, value, item.category === "GeneralSubmission");
                if (control.reflect) control.reflect(value);
                const error = textElement("p", "", "dc-package-editor__error");
                error.id = `dc-package-editor-error-${field.replace(".", "-")}`;
                control.input.setAttribute("aria-describedby", error.id);
                controls.set(field, { ...control, error });
                return [control.row, error];
              },
        });
        if (combined) {
          const original = document.createElement("details");
          original.append(textElement("summary", "Original details"));
          const comparison = document.createElement("div");
          renderOriginalPackage(comparison, displayItem);
          original.append(comparison);
          fields.append(original);
        }
      }
    }
    if (item) identity.textContent = item.shortId ?? "";

    for (const [field, control] of controls) {
      control.error.textContent = !state.errors[field]
        ? ""
        : field === "severity"
          ? "Enter a whole number from 0 to 18446744073709551615."
          : "Check this value for blank text or unsupported characters, or shorten it.";
      control.error.hidden = !state.errors[field];
      control.input.setAttribute("aria-invalid", String(Boolean(state.errors[field])));
      for (const input of [control.input, ...control.buttons])
        input.disabled = pending || loading || !state.coherent;
    }
    descriptionControls?.update({
      pending,
      loading: loading || !state.coherent,
      errors: state.errors,
    });
    const messageTarget = combined && !decision ? detailsStatus : notice;
    messageTarget.textContent = [
      pending && (!combined || state.pendingKind === "details")
        ? "Saving Package changes…"
        : loading
          ? "Reading current Package…"
          : !decision && message && /8192|65536|snapshot.*bytes|UTF-16/i.test(message)
            ? "Shorten the changed text or remove a description, then try again."
            : message,
      combined && Object.keys(state.changes).length > 0 && "Unsaved details changes.",
      editReadOnlyMessage(reason),
      state.descriptionReapplyBlocked &&
        "The stored descriptions or editing permissions changed. Discard local description changes before reapplying.",
      readError && `Package details could not be loaded. ${readError}`,
    ]
      .filter(Boolean)
      .join(" ");
    if (combined) (decision ? detailsStatus : notice).textContent = "";
    notice.hidden = !notice.textContent;
    detailsStatus.hidden = !detailsStatus.textContent;
    retry.hidden = !(
      readError ||
      state.geometryReadError ||
      (decision && (!latest || !state.canReview || decision === "pair"))
    );
    retry.disabled = loading || pending;
    reapply.hidden = !decision || decision === "pair" || !latest;
    reapply.disabled =
      loading ||
      Boolean(reason) ||
      state.descriptionReapplyBlocked ||
      state.geometryReapplyBlocked ||
      !state.canReview ||
      Object.keys(draft).some(
        (field) => field !== "descriptions" && !latest?.editContext.editableFields.includes(field)
      );
    discardDescriptions.hidden = !decision || !Object.hasOwn(draft, "descriptions");
    discardDescriptions.disabled = loading || pending;
    cancel.disabled = pending;
    geometry?.render(state);
    updateSave(state);
  }

  const editor = createPackageEditorSession({
    service,
    onChange: render,
    onConfirmed,
    onReadback,
    onReview,
    onGeometryOutcome,
    captureGeometryReadback,
    onGeometryReadback,
    onGeometryPreviewUncertain,
  });

  function allowClose() {
    const state = editor.snapshot();
    if (!state) return true;
    if (state.pending) return false;
    if (state.dirty || state.review || geometry?.unresolved()) {
      const message =
        state.review === "uncertain"
          ? "Discard the editor draft? An interrupted edit may still have been saved on the server."
          : "Discard the local Package editor draft?";
      if (!window.confirm(message)) return false;
    }
    return editor.close();
  }

  bindPackageEditorBackdrop(dialog, allowClose);
  dialog.addEventListener(
    "keydown",
    (event) => {
      if (event.key !== "Escape" || !geometry?.escape()) return;
      event.preventDefault();
      event.stopPropagation();
    },
    { capture: true }
  );
  dialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    if (!geometry?.escape()) allowClose();
  });
  return {
    open(item, trigger) {
      if (editor.snapshot()) return;
      opener = trigger;
      base = null;
      review = null;
      fresh = null;
      fields.replaceChildren();
      controls.clear();
      identity.textContent = item.shortId ?? "";
      dialog.showModal();
      onOpenChange(true);
      choosePanel?.(true);
      geometry?.open();
      editor.open(item.id);
      title.focus({ preventScroll: true });
      fields.scrollTop = 0;
    },
    allowClose,
    isOpen: () => Boolean(editor.snapshot()),
    hasUnresolvedDraft: () => {
      const state = editor.snapshot();
      return Boolean(state?.dirty || state?.review || state?.pending || geometry?.unresolved());
    },
    destroy() {
      geometry?.destroy();
      editor.destroy();
      dialog.remove();
    },
  };
}
