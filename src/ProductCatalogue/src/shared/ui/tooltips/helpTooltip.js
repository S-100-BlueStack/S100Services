import { VISIBLE_FOCUS_CLASS, VISIBLE_FOCUS_EVENT } from "../focus/visibleFocus.js";

let nextHelpId = 0;
let activeHelp = null;

/** Shared, non-interactive help for application-owned controls, including the map popup. */
export function bindHelpTooltip(
  anchor,
  initialText = "",
  { popup = false, delegated = false } = {}
) {
  const id = `pc-help-tooltip-${++nextHelpId}`;
  let text = normalizeHelpText(initialText);
  let hovered = false;
  let focused = false;
  let pointerFocus = false;
  let dismissed = false;
  let disposed = false;
  let help = null;
  let pointerPosition = null;

  const controller = { hide };

  function show({ reopen = false } = {}) {
    if (reopen) dismissed = false;
    if (
      disposed ||
      dismissed ||
      help ||
      !text ||
      !anchor.isConnected ||
      document.body?.getAttribute?.("data-pc-onboarding-active") != null
    )
      return;
    activeHelp?.hide();
    const element = document.createElement("div");
    element.id = id;
    element.className = "pc-help-tooltip popup-action-help popup-package-action-help";
    element.setAttribute("role", "tooltip");
    element.textContent = text;
    document.body.appendChild(element);
    help = element;
    activeHelp = controller;
    const previousDescription = anchor.getAttribute("aria-describedby");
    anchor.setAttribute("aria-describedby", [previousDescription, id].filter(Boolean).join(" "));
    positionHelp(anchor, element, hovered ? pointerPosition : null);
    document.addEventListener("keydown", onEscape, true);
    document.addEventListener("pc-onboarding-start", hide);
    document.addEventListener("scroll", hide, true);
    window.addEventListener("resize", hide);
  }

  function hide() {
    if (!help) return;
    help.remove();
    help = null;
    const describedBy = String(anchor.getAttribute("aria-describedby") ?? "")
      .split(/\s+/)
      .filter((value) => value && value !== id);
    if (describedBy.length) anchor.setAttribute("aria-describedby", describedBy.join(" "));
    else anchor.removeAttribute("aria-describedby");
    if (activeHelp === controller) activeHelp = null;
    document.removeEventListener("keydown", onEscape, true);
    document.removeEventListener("pc-onboarding-start", hide);
    document.removeEventListener("scroll", hide, true);
    window.removeEventListener("resize", hide);
  }

  function onPointerEnter(event) {
    hovered = true;
    if (!pointerFocus && anchor.contains(document.activeElement)) {
      focused = isVisibleFocus(anchor, document.activeElement);
    }
    dismissed = false;
    pointerPosition = readPointerPosition(event);
    show();
    if (help) positionHelp(anchor, help, pointerPosition);
  }

  function onPointerMove(event) {
    if (!help || !hovered) return;
    const nextPosition = readPointerPosition(event);
    if (!nextPosition) return;
    pointerPosition = nextPosition;
    positionHelp(anchor, help, pointerPosition);
  }

  function onPointerLeave() {
    hovered = false;
    pointerPosition = null;
    if (!focused) hide();
    else if (help) positionHelp(anchor, help);
  }

  function onFocus(event) {
    if (event?.relatedTarget && anchor.contains(event.relatedTarget)) return;
    if (event?.type === VISIBLE_FOCUS_EVENT) {
      if (!anchor.contains(document.activeElement)) return;
      pointerFocus = false;
    }
    // A native text field may match :focus-visible even after a pointer press.
    focused = !pointerFocus && isVisibleFocus(anchor, event?.target);
    if (!focused) {
      if (!hovered) hide();
      return;
    }
    dismissed = false;
    show();
  }

  function onPointerDown() {
    pointerFocus = true;
    focused = false;
    if (!hovered) hide();
  }

  function onBlur(event) {
    if (event?.relatedTarget && anchor.contains(event.relatedTarget)) return;
    pointerFocus = false;
    focused = false;
    if (!hovered) hide();
  }

  function onEscape(event) {
    if (event.key !== "Escape") return;
    // Explicit help should dismiss before its surrounding keyboard-controlled panel.
    // Ordinary hover help keeps the existing non-consuming Escape behavior.
    if (
      anchor.hasAttribute?.("data-app-help-on-click") &&
      anchor.contains?.(document.activeElement)
    ) {
      event.preventDefault();
    }
    if (popup) {
      event.preventDefault();
      // Preserve the Tools menu's own Escape handling.
      if (!anchor.closest?.(".popup-action-dropdown")) event.stopPropagation();
    }
    dismissed = true;
    hide();
  }

  const directListeners = {
    pointerdown: onPointerDown,
    pointerenter: onPointerEnter,
    pointerleave: onPointerLeave,
    focus: onFocus,
    focusin: onFocus,
    [VISIBLE_FOCUS_EVENT]: onFocus,
    blur: onBlur,
    focusout: onBlur,
  };
  if (!delegated) {
    for (const [type, handle] of Object.entries(directListeners)) {
      anchor.addEventListener(type, handle);
    }
  }
  anchor.addEventListener("pointermove", onPointerMove);
  if (popup) anchor.setAttribute("data-popup-help", "");

  return {
    show,
    onPointerEnter,
    onPointerLeave,
    onPointerDown,
    onFocus,
    onBlur,
    update(nextText) {
      const previousText = text;
      text = normalizeHelpText(nextText);
      // A browser-native title must never coexist with application-owned help.
      anchor.removeAttribute("title");
      if (!text) hide();
      else if (help && text !== previousText) {
        help.textContent = text;
        positionHelp(anchor, help, hovered ? pointerPosition : null);
      }
    },
    hide,
    destroy() {
      if (disposed) return;
      disposed = true;
      hide();
      if (!delegated) {
        for (const [type, handle] of Object.entries(directListeners)) {
          anchor.removeEventListener(type, handle);
        }
      }
      anchor.removeEventListener("pointermove", onPointerMove);
      if (popup) anchor.removeAttribute("data-popup-help");
    },
  };
}

function isVisibleFocus(anchor, target) {
  // Native keyboard focus and the app's public programmatic focus indicator.
  return (
    anchor.matches?.(":focus-visible") ||
    target?.matches?.(":focus-visible") ||
    anchor.classList?.contains(VISIBLE_FOCUS_CLASS)
  );
}

export function hideActiveHelpTooltip() {
  activeHelp?.hide();
}

export function normalizeHelpText(value) {
  return String(value ?? "")
    .replace(/\s+/g, " ")
    .trim()
    .replace(/\.+$/, "")
    .trim();
}

function readPointerPosition(event) {
  return Number.isFinite(event?.clientX) && Number.isFinite(event?.clientY)
    ? { x: event.clientX, y: event.clientY }
    : null;
}

function positionHelp(anchor, help, pointerPosition = null) {
  const margin = 8;
  const width = help.offsetWidth;
  const height = help.offsetHeight;

  if (pointerPosition) {
    // Follow the pointer, without ever intercepting pointer events from menu items.
    const preferredLeft = pointerPosition.x + 14;
    const left =
      preferredLeft + width <= window.innerWidth - margin
        ? preferredLeft
        : pointerPosition.x - width - 14;
    const preferredTop = pointerPosition.y + 18;
    const top =
      preferredTop + height <= window.innerHeight - margin
        ? preferredTop
        : pointerPosition.y - height - 12;
    help.style.left = `${Math.max(margin, Math.min(left, window.innerWidth - width - margin))}px`;
    help.style.top = `${Math.max(margin, Math.min(top, window.innerHeight - height - margin))}px`;
    return;
  }

  // Keyboard focus has no pointer coordinates; keep help adjacent to the focused control.
  const rect = anchor.getBoundingClientRect();
  const anchorWidth = Number.isFinite(rect.width)
    ? rect.width
    : Number.isFinite(rect.right)
      ? rect.right - rect.left
      : 0;
  const centered = rect.left + anchorWidth / 2 - width / 2;
  const left = Math.max(margin, Math.min(centered, window.innerWidth - width - margin));
  const below = rect.bottom + height <= window.innerHeight - margin;
  const top = below ? rect.bottom : Math.max(margin, rect.top - height);
  help.style.left = `${left}px`;
  help.style.top = `${top}px`;
}
