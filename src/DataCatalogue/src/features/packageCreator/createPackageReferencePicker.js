import {
  isPackageReferenceId,
  PACKAGE_REFERENCE_LIMIT,
} from "../../shared/api/packageReferences.js";

const PAGE_SIZE = 25;
const SEARCH_DELAY_MS = 300;

function packageLabel(item) {
  const name = document.createElement("span");
  name.className = "dc-reference-label";
  const shortId = document.createElement("strong");
  shortId.textContent = item.shortId;
  name.append(shortId);
  if (item.title && item.title !== item.id) {
    const title = document.createElement("span");
    title.textContent = item.title;
    name.append(title);
  }
  return name;
}

export function createPackageReferencePicker({ read, onChange, onOpenChange = () => {} }) {
  const element = document.createElement("fieldset");
  element.className = "dc-creator-group dc-package-reference-picker";
  element.innerHTML = `
    <legend>Package references (optional)</legend>
    <div class="dc-reference-summary-header">
      <calcite-button type="button" kind="neutral" appearance="outline" scale="s" icon-start="plus" data-manage>Add references</calcite-button>
      <span data-count></span>
    </div>
    <ul class="dc-reference-summary" data-summary aria-label="Applied Package references"></ul>`;
  const trigger = element.querySelector("[data-manage]");
  const count = element.querySelector("[data-count]");
  const summary = element.querySelector("[data-summary]");

  const dialog = document.createElement("calcite-dialog");
  dialog.className = "dc-reference-dialog";
  dialog.heading = "Package references";
  dialog.modal = true;
  dialog.width = "l";
  dialog.overlayPositioning = "fixed";
  dialog.outsideCloseDisabled = true;
  dialog.innerHTML = `
    <div class="dc-reference-columns">
      <section aria-label="Available packages">
        <h3>Available packages</h3>
        <label class="dc-reference-search">Search Packages
          <input type="search" maxlength="200" autocomplete="off" placeholder="Short ID, title or reference" />
        </label>
        <p data-status role="status"></p>
        <div data-results class="dc-reference-list"></div>
        <div class="dc-reference-pagination">
          <button type="button" data-prev>Previous</button>
          <span data-page></span>
          <button type="button" data-next>Next</button>
          <button type="button" data-retry hidden>Retry</button>
        </div>
      </section>
      <section aria-label="Selected packages">
        <h3>Selected packages <span data-draft-count aria-live="polite"></span></h3>
        <div data-selected class="dc-reference-list"></div>
        <p data-empty class="dc-creator-help">Select packages from the available list.</p>
      </section>
    </div>
    <div slot="footer-end" class="dc-reference-footer">
      <calcite-button type="button" kind="neutral" appearance="outline" scale="s" data-cancel>Cancel</calcite-button>
      <calcite-button type="button" kind="brand" appearance="solid" scale="s" data-apply>Apply</calcite-button>
    </div>`;
  const get = (selector) => dialog.querySelector(selector);
  const input = get("input");
  const results = get("[data-results]");
  const selected = get("[data-selected]");
  const previous = get("[data-prev]");
  const next = get("[data-next]");
  const retry = get("[data-retry]");
  const status = get("[data-status]");
  const pageLabel = get("[data-page]");
  const draftCount = get("[data-draft-count]");
  const empty = get("[data-empty]");
  const apply = get("[data-apply]");
  const events = new AbortController();
  const listen = (node, type, fn) => node.addEventListener(type, fn, { signal: events.signal });
  let applied = new Map();
  let draft = null;
  let page = null;
  let readOwner = null;
  let searchTimer = null;
  let requestedPage = 0;
  let resultControls = [];
  let enabled = false;
  let closing = false;
  let restoreFocus = false;
  let alive = true;

  function retire() {
    clearTimeout(searchTimer);
    searchTimer = null;
    readOwner?.abort();
    readOwner = null;
  }

  function renderSummary() {
    trigger.iconStart = applied.size ? "pencil" : "plus";
    trigger.textContent = applied.size ? "Manage references" : "Add references";
    trigger.disabled = !enabled || closing || Boolean(draft);
    count.textContent = applied.size ? `${applied.size} selected` : "";
    summary.replaceChildren();
    summary.hidden = !applied.size;
    for (const item of applied.values()) {
      const row = document.createElement("li");
      row.append(packageLabel(item));
      summary.append(row);
    }
  }

  function syncChoices() {
    for (const { id, checkbox } of resultControls) {
      checkbox.checked = Boolean(draft?.has(id));
      checkbox.disabled = !draft || (!checkbox.checked && draft.size >= PACKAGE_REFERENCE_LIMIT);
    }
  }

  function renderSelected() {
    selected.replaceChildren();
    const current = draft;
    for (const item of current?.values() ?? []) {
      const row = document.createElement("div");
      row.className = "dc-reference-choice";
      const remove = document.createElement("button");
      remove.type = "button";
      remove.textContent = "Remove";
      remove.setAttribute("aria-label", `Remove Package ${item.shortId}`);
      remove.addEventListener("click", () => {
        if (draft !== current || !draft?.has(item.id)) return;
        draft.delete(item.id);
        renderSelected();
        syncChoices();
        input.focus();
      });
      row.append(packageLabel(item), remove);
      selected.append(row);
    }
    draftCount.textContent = `${draft?.size ?? 0} / ${PACKAGE_REFERENCE_LIMIT}`;
    empty.hidden = Boolean(draft?.size);
  }

  function renderResults() {
    results.replaceChildren();
    resultControls = [];
    const current = draft;
    const renderedPage = page;
    const seen = new Set();
    for (const item of page?.items ?? []) {
      if (
        !isPackageReferenceId(item.id) ||
        typeof item.shortId !== "string" ||
        !item.shortId.trim() ||
        seen.has(item.id)
      )
        continue;
      seen.add(item.id);
      const row = document.createElement("label");
      row.className = "dc-reference-choice";
      const checkbox = document.createElement("input");
      checkbox.type = "checkbox";
      checkbox.addEventListener("change", () => {
        if (!draft || draft !== current || page !== renderedPage) return;
        if (!checkbox.checked) draft.delete(item.id);
        else if (!draft.has(item.id) && draft.size < PACKAGE_REFERENCE_LIMIT)
          draft.set(item.id, item);
        syncChoices();
        renderSelected();
      });
      row.append(checkbox, packageLabel(item));
      results.append(row);
      resultControls.push({ id: item.id, checkbox });
    }
    syncChoices();
    previous.disabled = !draft || !page || page.page === 0;
    next.disabled = !draft || !page || (page.page + 1) * page.pageSize >= page.total;
    pageLabel.textContent = page
      ? `Page ${page.page + 1} of ${Math.max(1, Math.ceil(page.total / page.pageSize))}`
      : "";
  }

  function clearResults(message) {
    page = null;
    retry.hidden = true;
    renderResults();
    status.textContent = message;
  }

  async function search(index) {
    if (!draft || !enabled) return;
    retire();
    requestedPage = index;
    clearResults("Searching Packages…");
    const owner = new AbortController();
    readOwner = owner;
    try {
      const result = await read({
        q: input.value,
        page: index,
        pageSize: PAGE_SIZE,
        signal: owner.signal,
      });
      if (readOwner !== owner || owner.signal.aborted) return;
      page = result;
      status.textContent = result.total ? `${result.total} matches` : "No matching Packages";
      renderResults();
    } catch (error) {
      if (readOwner === owner && !owner.signal.aborted) {
        status.textContent = `Package search failed: ${error.message}`;
        retry.hidden = false;
      }
    } finally {
      if (readOwner === owner) readOwner = null;
    }
  }

  function begin() {
    if (!alive || !enabled || draft || closing) return;
    draft = new Map(applied);
    input.value = "";
    renderSummary();
    renderSelected();
    dialog.open = true;
    onOpenChange();
    void search(0);
  }

  function retireDraft({ focus = true } = {}) {
    if (!draft) return;
    draft = null;
    closing = true;
    restoreFocus = focus;
    retire();
    clearResults("");
    renderSelected();
    renderSummary();
  }

  function close({ focus = true } = {}) {
    if (draft) {
      retireDraft({ focus });
      dialog.open = false;
    }
    if (!focus) {
      // A hidden or disposed workflow must not depend on a closing animation.
      restoreFocus = false;
      closing = false;
      renderSummary();
    }
  }

  listen(trigger, "click", begin);
  listen(input, "input", () => {
    if (!draft) return;
    retire();
    clearResults("Searching Packages…");
    searchTimer = setTimeout(() => void search(0), SEARCH_DELAY_MS);
  });
  listen(previous, "click", () => {
    if (page && !previous.disabled) void search(page.page - 1);
  });
  listen(next, "click", () => {
    if (page && !next.disabled) void search(page.page + 1);
  });
  listen(retry, "click", () => {
    if (!retry.hidden) void search(requestedPage);
  });
  listen(apply, "click", () => {
    if (!draft || !enabled) return;
    applied = new Map(draft);
    close();
    onChange();
  });
  listen(get("[data-cancel]"), "click", () => close());
  // Native Escape and the dialog's close action discard the temporary selection.
  listen(dialog, "calciteDialogBeforeClose", (event) => {
    if (event.target === dialog) retireDraft();
  });
  listen(dialog, "calciteDialogClose", (event) => {
    if (event.target !== dialog || dialog.open || !alive) return;
    if (draft) retireDraft();
    if (!closing) return;
    closing = false;
    renderSummary();
    if (restoreFocus && enabled) trigger.focus({ preventScroll: true });
    restoreFocus = false;
    onOpenChange();
  });
  listen(dialog, "calciteDialogOpen", (event) => {
    if (event.target === dialog && draft && enabled) input.focus({ preventScroll: true });
  });

  renderSummary();
  return {
    element,
    dialog,
    ids: () => [...applied.keys()],
    isOpen: () => Boolean(draft) || closing,
    sync({ editable, visible }) {
      element.hidden = !visible;
      enabled = alive && editable && visible;
      if (!enabled) close({ focus: false });
      trigger.disabled = !enabled || closing || Boolean(draft);
    },
    reset() {
      close({ focus: false });
      applied.clear();
      renderSummary();
    },
    destroy() {
      if (!alive) return;
      alive = false;
      enabled = false;
      close({ focus: false });
      retire();
      events.abort();
      dialog.remove();
      element.remove();
    },
  };
}
