import { restoreReviewPickerInteraction } from "./reviewPickerInteraction.js";

const PRODUCT_LIST_SELECTOR = ".pc-review-product-list__items";
const CONTENT_TOGGLE_SELECTOR = "[data-review-product-id][data-review-content-type]";
const PRODUCT_ACTION_SELECTOR = "[data-review-product-id][data-review-product-action]";

export function captureReviewProductListInteraction({
  page = document.getElementById("product-review-page"),
  activeElement = document.activeElement,
  removedProductId = null,
} = {}) {
  const list = page?.querySelector(PRODUCT_LIST_SELECTOR);

  if (!list) {
    return null;
  }

  const focusedControl = list.contains(activeElement) ? activeElement : null;
  const productId = focusedControl?.dataset?.reviewProductId ?? "";
  const contentType = focusedControl?.dataset?.reviewContentType ?? "";
  const action = focusedControl?.dataset?.reviewProductAction ?? "";
  let focus = null;
  if (productId) {
    if (action === "show" || action === "remove") focus = { productId, action };
    else if (contentType) focus = { productId, contentType };
  }

  let removeFallbackIds = null;
  if (focus?.action === "remove" && productId === removedProductId) {
    const removeButtons = [...list.querySelectorAll(PRODUCT_ACTION_SELECTOR)].filter(
      (control) => control.dataset.reviewProductAction === "remove"
    );
    const index = removeButtons.indexOf(focusedControl);
    if (index !== -1) {
      // Only an explicit removal may transfer focus to a different Product.
      // Prefer following rows, then preceding rows in reverse order.
      removeFallbackIds = [
        ...removeButtons.slice(index + 1),
        ...removeButtons.slice(0, index).reverse(),
      ].map((control) => control.dataset.reviewProductId);
    }
  }

  return { scrollTop: list.scrollTop, focus, removeFallbackIds };
}

export function restoreReviewProductListInteraction(
  interaction,
  { page = document.getElementById("product-review-page") } = {}
) {
  if (!interaction || !page) {
    return;
  }

  const list = page.querySelector(PRODUCT_LIST_SELECTOR);
  if (list) list.scrollTop = interaction.scrollTop;

  const { focus, removeFallbackIds } = interaction;
  if (!focus) {
    return;
  }

  // A synchronous render may already have restored another control or acquired
  // new focus through a browser event. Do not override that interaction.
  const ownerDocument = page.ownerDocument;
  if (ownerDocument?.activeElement && ownerDocument.activeElement !== ownerDocument.body) {
    return;
  }

  const selector = focus.action ? PRODUCT_ACTION_SELECTOR : CONTENT_TOGGLE_SELECTOR;
  const controls = [...(list?.querySelectorAll(selector) ?? [])];
  const replacement = controls.find(
    (control) =>
      !control.disabled &&
      control.dataset.reviewProductId === focus.productId &&
      (focus.action
        ? control.dataset.reviewProductAction === focus.action
        : control.dataset.reviewContentType === focus.contentType)
  );
  if (replacement) {
    replacement.focus({ preventScroll: true });
    return;
  }

  if (focus.action !== "remove" || !removeFallbackIds) return;

  for (const productId of removeFallbackIds) {
    const next = controls.find(
      (control) =>
        !control.disabled &&
        control.dataset.reviewProductId === productId &&
        control.dataset.reviewProductAction === "remove"
    );
    if (next) {
      next.focus({ preventScroll: true });
      return;
    }
  }

  if (!list) {
    // The last removal returns keyboard entry to Add product without opening
    // its overlay; the existing click, typing and ArrowDown behavior can reopen it.
    restoreReviewPickerInteraction(page, { draft: null, committed: true });
  }
}
