import { createPackageEditorSession } from "./createPackageEditorSession.js";
import {
  comparisonTable,
  editReadOnlyMessage,
  renderPackageEditorContext,
  textElement,
} from "./packageEditorPresentation.js";
import { PACKAGE_FIELD_LABELS, packageValueLabel } from "../../shared/domain/packageMetadata.js";
import { UNPRIORITIZED_SEVERITY } from "../../shared/domain/severity.js";

export function createPackageEditorDialog({
  host,
  service,
  onConfirmed,
  onReadback,
  onReview,
  onOpenChange,
}) {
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
  const fields = document.createElement("div");
  fields.className = "dc-package-editor__body";
  fields.tabIndex = 0;
  fields.setAttribute("role", "region");
  fields.setAttribute("aria-label", "Package context");
  const form = document.createElement("form");
  const summary = textElement("p", "");
  summary.setAttribute("aria-live", "polite");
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
  const cancel = button("Cancel", () => allowClose());
  const save = button("Save changes", () => {});
  save.type = "submit";
  form.addEventListener("submit", (event) => {
    event.preventDefault();
    void editor.save();
  });
  form.append(fields, summary, actions);
  dialog.append(title, identity, notice, form);
  host.append(dialog);
  let opener = null;
  let base = null;
  let review = null;
  let fresh = null;
  const controls = new Map();

  function writeText(field, value, input) {
    editor.set(field, value);
    input.value = value ?? "";
  }

  function addTextField(field, value, canClear) {
    const row = document.createElement("div");
    row.className = "dc-package-editor__field";
    const label = textElement("label", PACKAGE_FIELD_LABELS[field]);
    const input = document.createElement("input");
    input.value = value ?? "";
    input.placeholder = "Unspecified";
    input.addEventListener("input", () => editor.set(field, input.value));
    label.append(input);
    row.append(label);
    const buttons = [];
    if (canClear) {
      const clear = textElement("button", "Clear");
      clear.type = "button";
      clear.setAttribute("aria-label", `Clear ${PACKAGE_FIELD_LABELS[field]}`);
      clear.addEventListener("click", () => writeText(field, null, input));
      buttons.push(clear);
    }
    const reset = textElement("button", "Reset");
    reset.type = "button";
    reset.setAttribute("aria-label", `Reset ${PACKAGE_FIELD_LABELS[field]}`);
    reset.addEventListener("click", () => writeText(field, value, input));
    buttons.push(reset);
    row.append(...buttons);
    return { row, input, buttons };
  }

  function addSeverity(value) {
    const row = document.createElement("div");
    row.className = "dc-package-editor__field";
    const label = textElement("label", "Severity");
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
    label.append(mode);
    row.append(label, input);
    const reset = textElement("button", "Reset");
    reset.type = "button";
    reset.setAttribute("aria-label", "Reset Severity");
    row.append(reset);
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
    reset.addEventListener("click", () => {
      reflect(value);
      editor.set("severity", value);
    });
    mode.addEventListener("change", () => {
      input.hidden = mode.value !== "custom";
      const next = { unspecified: null, highest: "0", none: UNPRIORITIZED_SEVERITY }[mode.value];
      editor.set("severity", mode.value === "custom" ? input.value : next);
    });
    input.addEventListener("input", () => editor.set("severity", input.value));
    reflect(value);
    return { row, input, buttons: [mode, reset], reflect };
  }

  function render(snapshot) {
    if (!snapshot) {
      const restore = dialog.contains(document.activeElement);
      dialog.close();
      if (restore && opener?.isConnected && document.activeElement === document.body)
        opener.focus({ preventScroll: true });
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
    if (base !== item || review !== decision || fresh !== latest) {
      base = item;
      review = decision;
      fresh = latest;
      controls.clear();
      fields.replaceChildren();
      if (decision && context) {
        fields.append(
          comparisonTable(
            ["Originally edited", "Current", "Your draft"],
            Object.entries(draft).map(([field, value]) => ({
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
      const displayItem = (decision && latest) || item;
      if (displayItem?.editContext) {
        renderPackageEditorContext(fields, displayItem, {
          reviewedFields: decision ? Object.keys(draft) : [],
          createControl: decision
            ? null
            : (field) => {
                const old = context.current[field];
                const value = Object.hasOwn(draft, field) ? draft[field] : old;
                const control =
                  field === "severity"
                    ? addSeverity(old)
                    : addTextField(field, old, item.category === "GeneralSubmission");
                if (control.reflect) control.reflect(value);
                else control.input.value = value ?? "";
                const error = textElement("p", "", "dc-package-editor__error");
                error.id = `dc-package-editor-error-${field.replace(".", "-")}`;
                control.input.setAttribute("aria-describedby", error.id);
                controls.set(field, { ...control, error });
                return [control.row, error];
              },
        });
      }
    }
    if (item) identity.textContent = item.shortId ?? "";
    const changed = Object.keys(state.changes).map((field) => PACKAGE_FIELD_LABELS[field]);
    for (const [field, control] of controls) {
      control.error.textContent = state.errors[field] || "";
      control.error.hidden = !state.errors[field];
      control.input.setAttribute("aria-invalid", String(Boolean(state.errors[field])));
      for (const input of [control.input, ...control.buttons]) input.disabled = pending || loading;
    }
    notice.textContent = [
      pending ? "Saving Package changes…" : loading ? "Reading current Package…" : message,
      editReadOnlyMessage(reason),
      readError && `Package edit context unavailable. ${readError}`,
    ]
      .filter(Boolean)
      .join(" ");
    summary.textContent =
      changed.length && !decision ? `Changed fields: ${changed.join(", ")}` : "";
    retry.hidden = !(readError || (decision && !latest));
    retry.disabled = loading || pending;
    reapply.hidden = !decision || !latest;
    reapply.disabled =
      loading ||
      Boolean(reason) ||
      Object.keys(draft).some((field) => !latest?.editContext.editableFields.includes(field));
    cancel.disabled = pending;
    cancel.textContent = state.dirty || decision ? "Discard editor draft" : "Cancel";
    save.disabled = Boolean(
      pending ||
      loading ||
      decision ||
      reason ||
      !changed.length ||
      Object.keys(state.errors).length
    );
  }

  const editor = createPackageEditorSession({
    service,
    onChange: render,
    onConfirmed,
    onReadback,
    onReview,
  });

  function allowClose() {
    const state = editor.snapshot();
    if (!state) return true;
    if (state.pending) return false;
    if (state.dirty || state.review) {
      const message =
        state.review === "uncertain"
          ? "Discard the editor draft? An interrupted edit may still have been saved on the server."
          : "Discard the local Package editor draft?";
      if (!window.confirm(message)) return false;
    }
    return editor.close();
  }

  dialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    allowClose();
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
      editor.open(item.id);
      title.focus({ preventScroll: true });
      fields.scrollTop = 0;
    },
    allowClose,
    isOpen: () => Boolean(editor.snapshot()),
    hasUnresolvedDraft: () => {
      const state = editor.snapshot();
      return Boolean(state?.dirty || state?.review || state?.pending);
    },
    destroy() {
      editor.destroy();
      dialog.remove();
    },
  };
}
