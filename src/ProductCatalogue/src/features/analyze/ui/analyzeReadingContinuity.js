const KEY_ATTRIBUTE = "data-analyze-reading-key";
const KEY_SELECTOR = `[${KEY_ATTRIBUTE}]`;

function getAnalyzeReadingKey(element) {
  return element?.getAttribute(KEY_ATTRIBUTE) ?? null;
}

// Duplicate identities are not a safe target for disclosure, focus or node reuse.
export function uniqueAnalyzeReadingNodes(elements) {
  const nodes = new Map();
  const duplicates = new Set();
  for (const element of elements) {
    const key = getAnalyzeReadingKey(element);
    if (!key || duplicates.has(key)) continue;
    if (nodes.has(key)) {
      nodes.delete(key);
      duplicates.add(key);
    } else {
      nodes.set(key, element);
    }
  }
  return nodes;
}

export function captureAnalyzeReading(root) {
  const nodes = uniqueAnalyzeReadingNodes(root.querySelectorAll(KEY_SELECTOR));
  const entries = new Map();
  for (const [key, element] of nodes) {
    entries.set(key, {
      open: element.tagName === "DETAILS" ? element.open : undefined,
      scroll: element.hasAttribute("data-analyze-reading-scroll") ? readScroll(element) : null,
    });
  }
  const active = root.ownerDocument.activeElement;
  const focus = [];
  if (root.contains(active)) {
    for (let element = active; element && element !== root; element = element.parentElement) {
      const key = getAnalyzeReadingKey(element);
      if (key && nodes.get(key) === element) {
        if (element === active) focus.push({ key, summary: false });
        if (element.tagName === "DETAILS") focus.push({ key, summary: true });
      }
    }
  }
  return { entries, focus, scroll: readScroll(root), anchor: captureAnchor(root, nodes) };
}

export function restoreAnalyzeReading(
  root,
  current,
  pending = null,
  { preferCurrentViewport = false } = {}
) {
  if (!current && !pending) return;
  const nodes = uniqueAnalyzeReadingNodes(root.querySelectorAll(KEY_SELECTOR));
  // During a full load, the Product DOM is absent but the live Products list can
  // still be edited. Its latest state takes precedence over the pre-load snapshot.
  const entries = new Map([...(pending?.entries ?? []), ...(current?.entries ?? [])]);
  for (const [key, element] of nodes) {
    const entry = entries.get(key);
    if (element.tagName === "DETAILS" && entry?.open !== undefined && element.open !== entry.open) {
      element.open = entry.open;
    }
  }
  // Open the ancestors first; a hidden region has no usable scroll extent.
  for (const [key, element] of nodes) {
    const scroll = entries.get(key)?.scroll;
    if (scroll) writeScroll(element, scroll);
  }
  const viewport = preferCurrentViewport && current ? current : (pending ?? current);
  writeScroll(root, viewport.scroll);
  const anchor = viewport.anchor;
  const summary = anchor && getSummary(nodes.get(anchor.key));
  if (summary?.getClientRects().length) {
    root.scrollTop +=
      summary.getBoundingClientRect().top - root.getBoundingClientRect().top - anchor.offset;
  }
}

export function restoreAnalyzeFocus(root, focus, { fallback = true } = {}) {
  if (!focus?.length || root.ownerDocument.activeElement !== root.ownerDocument.body) return;
  const nodes = uniqueAnalyzeReadingNodes(root.querySelectorAll(KEY_SELECTOR));
  for (const { key, summary } of focus) {
    const element = nodes.get(key);
    const target = summary ? getSummary(element) : element;
    if (focusVisible(target) || root.ownerDocument.activeElement !== root.ownerDocument.body) {
      return;
    }
  }
  if (fallback) focusVisible(root.querySelector(".analyze-dataset-list__summary"));
}

function focusVisible(element) {
  if (!element || element.disabled || !element.getClientRects().length) return false;
  element.focus({ preventScroll: true });
  return element.ownerDocument.activeElement === element;
}

function getSummary(element) {
  return element?.firstElementChild?.tagName === "SUMMARY" ? element.firstElementChild : null;
}

function readScroll(element) {
  return { top: element.scrollTop, left: element.scrollLeft };
}

function writeScroll(element, scroll) {
  if (element.scrollTop !== scroll.top) element.scrollTop = scroll.top;
  if (element.scrollLeft !== scroll.left) element.scrollLeft = scroll.left;
}

function captureAnchor(root, nodes) {
  if (!root.scrollTop) return null;
  const viewport = root.getBoundingClientRect();
  // Anchor the outer scroller to a visible disclosure, not to content in a
  // separately scrolling report list. Numeric offsets are the fallback.
  for (const [key, element] of nodes) {
    if (element.tagName !== "DETAILS") continue;
    const summary = getSummary(element);
    if (
      !summary?.getClientRects().length ||
      summary.closest(".analyze-internal-validation__content--scrollable")
    ) {
      continue;
    }
    const bounds = summary.getBoundingClientRect();
    if (bounds.bottom > viewport.top && bounds.top < viewport.bottom) {
      return { key, offset: bounds.top - viewport.top };
    }
  }
  return null;
}
