import { noticeError, noticeWarning } from "../../notices/services/noticeService.js";
import { createMainMapProductNavigation } from "../interactions/mainMapProductNavigation.js";

const PRODUCT_SEARCH_RESULT_LIMIT = 10;

export function initMainMapProductSearch({
  view,
  productSearchIndex,
  host,
  isGraphicAllowed,
  subscribeFilterChanges,
  navigation = createMainMapProductNavigation({
    view,
    isGraphicAllowed: isGraphicAllowed ?? undefined,
  }),
  resolveResult = (id) => productSearchIndex.resolve(id),
  onDismiss,
  onProductOpened,
} = {}) {
  if (!(host instanceof HTMLElement) || !productSearchIndex) return createNoopSearch();
  const form = document.createElement("form");
  form.className = "main-map-product-search__form";
  form.setAttribute("role", "search");
  const input = document.createElement("input");
  input.className = "main-map-product-search__input";
  input.type = "text";
  input.autocomplete = "off";
  input.spellcheck = false;
  input.placeholder = "Find product";
  input.setAttribute("aria-label", "Find product on map");
  input.setAttribute("aria-autocomplete", "list");
  input.setAttribute("aria-expanded", "false");
  const results = document.createElement("div");
  results.className = "main-map-product-search__results";
  results.hidden = true;
  const optionsList = document.createElement("div");
  optionsList.className = "main-map-product-search__list";
  optionsList.setAttribute("role", "listbox");
  optionsList.setAttribute("aria-label", "Matching products");
  const filteredSummary = document.createElement("div");
  filteredSummary.className = "main-map-product-search__filtered-summary";
  filteredSummary.setAttribute("role", "status");
  filteredSummary.title = "Products hidden by current map filters";
  filteredSummary.hidden = true;
  results.append(optionsList, filteredSummary);

  form.append(input, results);
  host.replaceChildren(form);

  let isOpen = false;
  let selectedResultId = null;
  let selectedResultLabel = null;
  let destroyed = false;
  const cancelPendingSelection = () => navigation.cancel("search");
  const isResultVisible = (result) =>
    Boolean(result?.graphic) &&
    (typeof isGraphicAllowed !== "function" ||
      isGraphicAllowed(result.graphic, result.graphic.layer));
  function renderResults() {
    optionsList.replaceChildren();
    // Filter before applying the visible-result limit so hidden Products cannot
    // consume every suggestion slot.
    const matches = productSearchIndex.search(input.value, {
      limit: Number.MAX_SAFE_INTEGER,
    });
    const visibleMatches = matches.filter(isResultVisible);
    const filteredCount = matches.length - visibleMatches.length;
    filteredSummary.hidden = filteredCount === 0;
    filteredSummary.textContent = filteredCount ? `${filteredCount} filtered out` : "";

    if (visibleMatches.length === 0) {
      optionsList.appendChild(
        createStateMessage(
          matches.length > 0
            ? "No visible matching products."
            : productSearchIndex.getEntries().length === 0
              ? "No active products are loaded."
              : "No matching products."
        )
      );
      return;
    }
    const suggestions = visibleMatches.slice(0, PRODUCT_SEARCH_RESULT_LIMIT);
    const duplicateLabels = getDuplicateLabels(suggestions);
    for (const match of suggestions) {
      optionsList.appendChild(
        createProductOption(
          match,
          () => {
            focusProduct(match.id);
          },
          { showSource: duplicateLabels.has(normalizeResultLabel(match.label)) }
        )
      );
    }
  }

  function openResults() {
    renderResults();
    results.hidden = false;
    isOpen = true;
    input.setAttribute("aria-expanded", "true");
  }
  function closeResults() {
    if (!isOpen) return false;
    results.hidden = true;
    isOpen = false;
    input.setAttribute("aria-expanded", "false");
    return true;
  }
  function focusProduct(resultId, intent) {
    if (destroyed) return;
    const selection = intent ?? navigation.begin("search");
    void selection.select(() => resolveResult(resultId), {
      onUnavailable({ missing }) {
        if (missing) selectedResultId = null;
        input.focus();
        openResults();
      },
      onResolved(result) {
        selectedResultId = result.id;
        selectedResultLabel = result.label;
        input.value = result.label;
        closeResults();
        input.blur();
      },
      onOpened: onProductOpened,
    });
  }
  function handleInputKeydown(event) {
    if (event.key === "Escape") {
      cancelPendingSelection();
      if (onDismiss) {
        onDismiss();
        event.preventDefault();
        event.stopPropagation();
        return;
      }
      const closed = closeResults();
      input.blur();
      if (closed) {
        event.preventDefault();
        event.stopPropagation();
      }
      return;
    }

    if (event.key === "ArrowDown" && !results.hidden) {
      getResultOptions(results)[0]?.focus();
      event.preventDefault();
    }
  }
  function handleResultsKeydown(event) {
    if (event.key === "Escape") {
      cancelPendingSelection();
      if (onDismiss) {
        onDismiss();
        event.preventDefault();
        event.stopPropagation();
        return;
      }
      closeResults();
      input.blur();
      event.preventDefault();
      event.stopPropagation();
      return;
    }
    const options = getResultOptions(results);
    const currentIndex = options.indexOf(document.activeElement);
    if (event.key === "ArrowUp") {
      const previous = options[currentIndex - 1];
      if (previous) previous.focus();
      else input.focus();
      event.preventDefault();
    } else if (event.key === "ArrowDown") {
      options[currentIndex + 1]?.focus();
      event.preventDefault();
    }
  }
  function handleSubmit(event) {
    event.preventDefault();
    const intent = navigation.begin("search");
    selectedResultId = null;
    const query = input.value.trim();
    if (!query) {
      intent.finish();
      input.focus();
      openResults();
      return;
    }
    const exactMatches = productSearchIndex
      .search(query, { limit: Number.MAX_SAFE_INTEGER })
      .filter(
        (entry) => entry.label.localeCompare(query, undefined, { sensitivity: "base" }) === 0
      );
    const visibleMatches = exactMatches.filter(isResultVisible);
    if (exactMatches.length > 0 && visibleMatches.length === 0) {
      noticeWarning(
        "Product hidden by filters",
        "Adjust the map filters to make this product visible before opening its popup."
      );
      intent.finish();
      input.focus();
      openResults();
      return;
    }
    if (exactMatches.length === 0) {
      noticeError("Product not found", `${query} was not found in the active loaded data sources.`);
      intent.finish();
      input.focus();
      openResults();
      return;
    }
    if (exactMatches.length > 1) {
      noticeWarning(
        "Choose a product",
        "More than one active result has that name. Choose the intended source-aware result."
      );
      intent.finish();
      input.focus();
      openResults();
      return;
    }
    focusProduct(visibleMatches[0].id, intent);
  }

  function handleInput() {
    cancelPendingSelection();
    selectedResultId = null;
    selectedResultLabel = null;
    openResults();
  }

  function handleInputFocus() {
    cancelPendingSelection();
    openResults();
  }

  input.addEventListener("focus", handleInputFocus);
  input.addEventListener("input", handleInput);
  input.addEventListener("keydown", handleInputKeydown);
  results.addEventListener("keydown", handleResultsKeydown);
  form.addEventListener("submit", handleSubmit);
  form.addEventListener("focusout", handleFocusOut);

  function handleFocusOut() {
    window.setTimeout(() => {
      if (!destroyed && !form.contains(document.activeElement)) closeResults();
    }, 0);
  }
  const unsubscribeFilterChanges = subscribeFilterChanges?.(() => {
    if (destroyed) return;
    cancelPendingSelection();
    if (isOpen) renderResults();
  });
  const unsubscribe = productSearchIndex.subscribe(() => {
    if (destroyed) return;
    if (selectedResultId && !productSearchIndex.resolve(selectedResultId)) {
      cancelPendingSelection();
      selectedResultId = null;
      // Do not erase typing that happened after the previous Product selection.
      if (input.value === selectedResultLabel) input.value = "";
      selectedResultLabel = null;
    }
    if (isOpen) renderResults();
  });
  return {
    close: closeResults,
    focusInput() {
      if (!destroyed) input.focus({ preventScroll: true });
    },
    cancelPendingSelection,
    clearSelection() {
      cancelPendingSelection();
      selectedResultId = null;
      input.value = "";
      closeResults();
    },
    destroy() {
      if (destroyed) return;
      destroyed = true;
      cancelPendingSelection();
      unsubscribe();
      unsubscribeFilterChanges?.();
      input.removeEventListener("focus", handleInputFocus);
      input.removeEventListener("input", handleInput);
      input.removeEventListener("keydown", handleInputKeydown);
      results.removeEventListener("keydown", handleResultsKeydown);
      form.removeEventListener("submit", handleSubmit);
      form.removeEventListener("focusout", handleFocusOut);
      host.replaceChildren();
    },
  };
}
function createProductOption(result, onClick, { showSource = false } = {}) {
  const option = document.createElement("button");
  option.type = "button";
  option.className = "main-map-product-search__option";
  option.setAttribute("role", "option");
  option.dataset.searchResultId = result.id;
  option.textContent =
    showSource && result.sourceLabel ? `${result.label} · ${result.sourceLabel}` : result.label;
  option.addEventListener("click", onClick, { once: true });
  return option;
}
function getDuplicateLabels(results) {
  const counts = new Map();
  for (const result of results) {
    const key = normalizeResultLabel(result.label);
    counts.set(key, (counts.get(key) ?? 0) + 1);
  }
  return new Set([...counts].filter(([, count]) => count > 1).map(([key]) => key));
}

function normalizeResultLabel(value) {
  return String(value ?? "")
    .trim()
    .toLocaleLowerCase();
}
function createStateMessage(message) {
  const state = document.createElement("div");
  state.className = "main-map-product-search__state";
  state.textContent = message;
  return state;
}

function getResultOptions(container) {
  return [...container.querySelectorAll(".main-map-product-search__option")].filter(
    (option) => !option.disabled
  );
}

function createNoopSearch() {
  return {
    close: () => false,
    focusInput() {},
    cancelPendingSelection() {},
    clearSelection() {},
    destroy() {},
  };
}
