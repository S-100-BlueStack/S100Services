import { VISIBLE_FOCUS_EVENT } from "../focus/visibleFocus.js";
import { bindHelpTooltip, normalizeHelpText } from "./helpTooltip.js";

// Preserve established wording for compact controls with limited visible context.
const COMPACT_CONTROL_HELP = {
  "#filter-button": "Filters",
  "#data-sources-button": "Data sources",
  "#refresh-button": "Refresh products",
  "#notification-button": "Notifications",
  "#documentation-button": "Help",
  "#preferences-button, #settings-button, [data-preferences-button]": "Preferences",
  "#main-map-product-search-button": "Search products",
  "#main-map-locator-button": "Search locations",
  ".pc-product-picker__button": "Add product",
  ".pc-dashboard-refresh-button": "Refresh activity",
};
const SCALE_SLIDER = "calcite-slider[data-filter-range]";
const SEMANTIC_CONTROLS = [
  "a",
  "button",
  "calcite-action",
  "calcite-button",
  "calcite-link",
  "[role='button']",
  "[role='link']",
  "[role='menuitem']",
].join(", ");
const NAMED_FIELDS = "input, select, textarea, calcite-input, calcite-combobox";
const HELP_CANDIDATES = [
  ...Object.keys(COMPACT_CONTROL_HELP),
  SCALE_SLIDER,
  "[title]",
  "[aria-label]",
  "[data-app-original-title]",
].join(", ");

let helpTooltipsInitialized = false;
let helpTooltipObserver = null;
let pendingApply = false;
let activeAnchor = null;
let activeBinding = null;
let pointerDownTarget = null;

/** Register one delegated, application-owned tooltip system across the whole app. */
export function initGlobalHelpTooltips() {
  if (helpTooltipsInitialized) return;
  helpTooltipsInitialized = true;

  const start = () => {
    applyGlobalHelpTooltips();
    document.addEventListener("pointerover", onPointerOver, true);
    document.addEventListener("pointerout", onPointerOut, true);
    document.addEventListener("pointerdown", onPointerDown, true);
    // Let target focus handlers publish the visible-focus class before evaluating it.
    document.addEventListener("focusin", onFocusIn);
    document.addEventListener(VISIBLE_FOCUS_EVENT, onFocusIn);
    document.addEventListener("focusout", onFocusOut, true);
    document.addEventListener("click", onExplicitHelpClick, true);
    observeTooltipTargets();
  };

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", start, { once: true });
    return;
  }
  start();
}

/** Convert authored help to one custom surface and remove ordinary label repetitions. */
export function applyGlobalHelpTooltips(root = document) {
  if (!root?.querySelectorAll) return;
  if (pointerDownTarget?.isConnected === false) pointerDownTarget = null;
  for (const element of root.querySelectorAll(HELP_CANDIDATES)) {
    if (element !== activeAnchor) prepareHelpElement(element);
  }
  if (!activeAnchor) return;
  const text = activeAnchor.isConnected && prepareHelpElement(activeAnchor);
  if (text) activeBinding.update(text);
  else clearActiveBinding();
}

function prepareHelpElement(element) {
  if (element.hasAttribute("data-popup-help") || !isApplicationTarget(element)) return "";

  const authored = normalizeHelpText(
    element.getAttribute("title") ?? element.getAttribute("data-app-original-title")
  );
  const accessibleName = normalizeHelpText(element.getAttribute("aria-label"));
  const visibleText = getVisibleText(element);
  const field = element.matches(NAMED_FIELDS);
  const iconOnly = !visibleText && element.matches(SEMANTIC_CONTROLS);
  const compactHelp = Object.entries(COMPACT_CONTROL_HELP).find(([selector]) =>
    element.matches(selector)
  )?.[1];
  const text = resolveHelpText(element, {
    authored,
    accessibleName,
    visibleText,
    field,
    iconOnly,
    compactHelp,
  });

  // Preserve a title-derived name when removing the browser's native tooltip.
  if (!accessibleName && !element.hasAttribute("aria-labelledby") && (iconOnly || field)) {
    const name = authored || (iconOnly && (element.text || element.label || text));
    if (name) element.setAttribute("aria-label", name);
  }
  if (text && authored && element.hasAttribute("title")) {
    // Store exact producer text for consumers such as Last updated.
    element.setAttribute("data-app-original-title", element.getAttribute("title"));
  } else if (!text || (element.hasAttribute("title") && !authored)) {
    element.removeAttribute("data-app-original-title");
  }
  element.removeAttribute("title");
  element.toggleAttribute("data-app-help", Boolean(text));
  return text;
}

function resolveHelpText(
  element,
  { authored, accessibleName, visibleText, field, iconOnly, compactHelp }
) {
  // Visible titles, ordinary choices and the separate selectable error overlay own their own UX.
  if (
    element.matches(
      ".navbar-title-link, .pc-dashboard-summary-card, .pc-dashboard-activity-table__product, " +
        ".pc-review-product-list__item-name, .main-map-product-search__option, " +
        ".popup-product-error"
    ) ||
    element.closest(".pc-review-workspace-content__toggle, .pc-review-product-list__content-type")
  ) {
    return "";
  }
  const disabled =
    element.disabled ||
    element.hasAttribute("disabled") ||
    element.getAttribute("aria-disabled") === "true";
  const repeatsVisibleText = authored && authored.toLowerCase() === visibleText.toLowerCase();
  const repeatsFieldName =
    field && [accessibleName, normalizeHelpText(element.placeholder)].includes(authored);
  if (authored && !repeatsVisibleText && (!repeatsFieldName || disabled)) {
    // A compact control can replace generic icon wording, but never a disabled reason.
    return iconOnly && compactHelp && !disabled && authored === accessibleName
      ? compactHelp
      : authored;
  }
  if (element.matches(SCALE_SLIDER)) return "Display scale";
  if (iconOnly) {
    return normalizeHelpText(compactHelp || accessibleName || element.text || element.label);
  }
  return "";
}

function getVisibleText(element) {
  if (element.tagName.toLowerCase() === "calcite-action") {
    return element.textEnabled || element.hasAttribute("text-enabled")
      ? normalizeHelpText(element.text ?? element.getAttribute("text"))
      : "";
  }
  return normalizeHelpText(element.textContent);
}

function isApplicationTarget(element) {
  if (element.closest(".popup-error-details")) return false;
  // ArcGIS map chrome owns its own help. These hosts contain application controls.
  return (
    !element.closest("#viewDiv") ||
    Boolean(
      element.closest(
        ".popup-container, .popup-action-dropdown, .main-map-product-search, .main-map-locator, .product-collection-tray, .overlap-picker"
      )
    )
  );
}

function onPointerOver(event) {
  if (isTooltipTarget(event.target)) return;
  if (activateHelp(event.target) && !activeAnchor.contains(event.relatedTarget)) {
    activeBinding.onPointerEnter(event);
  }
}

function onPointerDown(event) {
  pointerDownTarget = event.target;
  activeBinding?.onPointerDown();
  // Prepare the target before its default focus action, including first interaction.
  activateHelp(event.target);
}

function onFocusIn(event) {
  if (event.type === VISIBLE_FOCUS_EVENT) {
    if (!event.target?.contains(document.activeElement)) return;
    pointerDownTarget = null;
  }
  if (activateHelp(event.target)) activeBinding.onFocus(event);
}

function onExplicitHelpClick(event) {
  const anchor = event.target?.closest?.("[data-app-help-on-click]");
  if (anchor && activateHelp(anchor)) activeBinding.show({ reopen: true });
}

function activateHelp(start) {
  const target = findHelpTarget(start);
  if (!target) return false;
  const { anchor, text } = target;
  if (anchor !== activeAnchor) {
    clearActiveBinding();
    activeAnchor = anchor;
    activeBinding = bindHelpTooltip(anchor, text, { delegated: true });
    if (pointerDownTarget && anchor.contains(pointerDownTarget)) activeBinding.onPointerDown();
  } else {
    activeBinding.update(text);
  }
  return true;
}

function onPointerOut(event) {
  if (!activeAnchor?.contains(event.target) || isTooltipTarget(event.relatedTarget)) return;
  if (!activeAnchor.contains(event.relatedTarget)) activeBinding.onPointerLeave();
}

function isTooltipTarget(target) {
  return Boolean(target?.closest?.(".pc-help-tooltip"));
}

function onFocusOut(event) {
  if (pointerDownTarget && event.target?.contains?.(pointerDownTarget)) pointerDownTarget = null;
  if (!activeAnchor?.contains(event.target)) return;
  if (!activeAnchor.contains(event.relatedTarget)) activeBinding.onBlur();
}

function clearActiveBinding() {
  activeBinding?.destroy();
  activeBinding = null;
  activeAnchor = null;
}

function findHelpTarget(start) {
  let anchor = start?.nodeType === 3 ? start.parentElement : start;
  while (anchor?.getAttribute && anchor !== document.documentElement) {
    // The popup binds its own help, but shares the same visual tooltip surface.
    if (anchor.matches(".popup-product-error, [data-popup-help]")) return null;
    if (anchor.matches(HELP_CANDIDATES)) {
      const text = prepareHelpElement(anchor);
      if (text) return { anchor, text };
      if (anchor === activeAnchor) clearActiveBinding();
    }
    anchor = anchor.parentElement;
  }
  return null;
}

function observeTooltipTargets() {
  if (helpTooltipObserver || !document.documentElement) return;
  helpTooltipObserver = new MutationObserver(scheduleTooltipApply);
  helpTooltipObserver.observe(document.documentElement, {
    childList: true,
    characterData: true,
    attributes: true,
    attributeFilter: [
      "title",
      "data-app-original-title",
      "aria-label",
      "text",
      "text-enabled",
      "placeholder",
      "disabled",
      "aria-disabled",
    ],
    subtree: true,
  });
}

function scheduleTooltipApply() {
  if (pendingApply) return;
  pendingApply = true;
  window.requestAnimationFrame(() => {
    pendingApply = false;
    applyGlobalHelpTooltips();
  });
}
