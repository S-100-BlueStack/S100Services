import {
  MAX_DESCRIPTION_ENTRIES,
  currentDescriptionReferences,
  equivalentDescriptions,
  originalDescriptionReferences,
  validateDescriptionDraft,
} from "../../shared/domain/packageDescriptions.js";
import {
  editableDescriptionText,
  renderPackageDescriptions,
} from "../assignmentPage/ui/renderPackageDescriptions.js";

function textElement(tag, value) {
  const element = document.createElement(tag);
  element.textContent = value;
  return element;
}

export function createDescriptionDraftControls(context, draft, onInput) {
  const element = document.createElement("fieldset");
  element.className = "dc-description-draft";
  element.setAttribute("aria-label", "Descriptions");
  const list = document.createElement("ol");
  const toolbar = document.createElement("div");
  toolbar.className = "dc-description-draft__actions";
  const error = textElement("p", "");
  error.className = "dc-package-editor__error";
  error.setAttribute("aria-live", "polite");
  element.append(list, error, toolbar);

  const initial = currentDescriptionReferences(context.currentDescriptions);
  const original = originalDescriptionReferences(context.original.descriptions);
  const projections = (context.currentDescriptions ?? []).map(({ description }) =>
    editableDescriptionText(description)
  );
  let entries = draft ?? initial;
  let beforeRestore = null;
  let reorder = false;
  let add;
  let restore;
  const rowFocus = [];

  function button(label, action, accessibleName = label) {
    const control = textElement("button", label);
    control.type = "button";
    control.setAttribute("aria-label", accessibleName);
    control.addEventListener("click", action);
    return control;
  }

  function change(next, index, control) {
    entries = next;
    render();
    onInput(entries);
    const row = rowFocus[index];
    const target = [row?.[control], row?.text, add, toolbar.firstElementChild].find(
      (candidate) => candidate && !candidate.disabled
    );
    target?.focus({ preventScroll: true });
  }

  function updateRestore() {
    if (!restore) return;
    const { resolved, error: validationError } = validateDescriptionDraft(
      entries,
      context.currentDescriptions,
      context.original.descriptions
    );
    restore.hidden =
      !context.modifiedFields?.includes("descriptions") &&
      (Boolean(validationError) || equivalentDescriptions(resolved, context.original.descriptions));
  }

  function render() {
    list.replaceChildren();
    toolbar.replaceChildren();
    rowFocus.length = 0;
    restore = null;
    add = null;
    if (entries.length < 2) reorder = false;
    const restoring = beforeRestore !== null || entries.some((entry) => "originalIndex" in entry);
    if (restoring) {
      const row = document.createElement("li");
      renderPackageDescriptions(row, context.original.descriptions, "No descriptions");
      list.append(row);
      toolbar.append(
        button("Undo restore", () => {
          const previous = beforeRestore ?? initial;
          beforeRestore = null;
          change(previous);
        })
      );
      return;
    }

    entries.forEach((entry, index) => {
      const row = document.createElement("li");
      row.className = "dc-description-draft__row";
      const number = index + 1;
      const retained = context.currentDescriptions?.[entry.currentIndex];
      const projection = projections[entry.currentIndex];
      const language = document.createElement("input");
      language.setAttribute("aria-label", `Language for description ${number}`);
      language.placeholder = "Language";
      language.value = retained?.language ?? "";
      const initialLanguage = language.value;
      if (Object.hasOwn(entry, "language")) language.value = entry.language ?? "";

      const text = document.createElement("textarea");
      text.setAttribute("aria-label", `Description ${number}`);
      text.rows = Math.max(
        2,
        Math.min(6, (entry.text ?? projection?.text ?? "").split("\n").length)
      );
      text.placeholder = "Enter a description";
      text.value = projection?.text ?? "";
      // Read back the native value so textarea newline normalization never makes a dirty draft.
      const initialText = text.value;
      if (Object.hasOwn(entry, "text")) text.value = entry.text;
      const warning = textElement("p", "Editing this text replaces the stored formatting.");
      warning.className = "dc-description-draft__warning";
      warning.id = `dc-description-format-${number}`;
      warning.setAttribute("role", "status");
      text.setAttribute("aria-describedby", warning.id);
      function reflectWarning() {
        warning.hidden = !projection?.formatting || text.value === initialText;
      }
      function changeInput() {
        const command = retained ? { currentIndex: entry.currentIndex } : {};
        if (!retained || language.value !== initialLanguage)
          command.language = language.value || null;
        if (!retained || text.value !== initialText) command.text = text.value;
        entries = entries.map((value, position) => (position === index ? command : value));
        reflectWarning();
        updateRestore();
        onInput(entries);
      }
      language.addEventListener("input", changeInput);
      text.addEventListener("input", changeInput);
      reflectWarning();

      const remove = button(
        "",
        () => {
          const next = entries.filter((_, position) => position !== index);
          change(next, Math.min(index, next.length - 1), "text");
        },
        `Remove description ${number}`
      );
      remove.title = `Remove description ${number}`;
      remove.className = "dc-description-draft__remove";
      const icon = document.createElement("calcite-icon");
      icon.setAttribute("icon", "trash");
      icon.setAttribute("scale", "s");
      icon.setAttribute("aria-hidden", "true");
      remove.append(icon);
      row.append(language, text, remove, warning);

      const focus = { text };
      rowFocus.push(focus);
      if (reorder) {
        const actions = document.createElement("div");
        actions.className = "dc-description-draft__order";
        const move = (offset, control) => {
          const next = [...entries];
          [next[index], next[index + offset]] = [next[index + offset], next[index]];
          change(next, index + offset, control);
        };
        focus.up = button("Move up", () => move(-1, "up"), `Move description ${number} up`);
        focus.down = button("Move down", () => move(1, "down"), `Move description ${number} down`);
        focus.up.disabled = index === 0;
        focus.down.disabled = index === entries.length - 1;
        actions.append(focus.up, focus.down);
        row.append(actions);
      }
      list.append(row);
    });

    add = button("Add description", () =>
      change([...entries, { language: null, text: "" }], entries.length, "text")
    );
    add.disabled = entries.length >= MAX_DESCRIPTION_ENTRIES;
    toolbar.append(add);
    if (entries.length > 1) {
      const toggleOrder = button(reorder ? "Done reordering" : "Reorder", () => {
        reorder = !reorder;
        render();
        (reorder ? rowFocus[0].down : toolbar.children[1])?.focus({ preventScroll: true });
      });
      toggleOrder.className = "dc-description-draft__secondary";
      toolbar.append(toggleOrder);
    }
    restore = button("Restore original descriptions", () => {
      beforeRestore = entries;
      change(original);
    });
    restore.className = "dc-description-draft__secondary";
    toolbar.append(restore);
    updateRestore();
  }

  render();
  return {
    element,
    update({ pending, loading, errors }) {
      element.disabled = pending || loading;
      error.hidden = !errors.descriptions;
      error.textContent = errors.descriptions
        ? /bytes|limit/.test(errors.descriptions)
          ? "Shorten the descriptions or remove an entry, then try again."
          : "Use a short language tag and nonblank description text."
        : "";
    },
  };
}
