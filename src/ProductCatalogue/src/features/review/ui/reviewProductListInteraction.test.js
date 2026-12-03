import assert from "node:assert/strict";
import test from "node:test";
import {
  captureReviewProductListInteraction,
  restoreReviewProductListInteraction,
} from "./reviewProductListInteraction.js";

const CONTENT_TYPES = ["history", "ic-enc-reports", "internal-validation-reports"];

test("Review content toggles preserve Product-list scroll and focus", () => {
  for (const contentType of CONTENT_TYPES) {
    const original = createHarness({ contentType, scrollTop: 680 });
    const interaction = captureReviewProductListInteraction({
      page: original.page,
      activeElement: original.toggle,
    });
    const replacement = createHarness({ contentType, scrollTop: 0 });

    restoreReviewProductListInteraction(interaction, { page: replacement.page });

    assert.equal(replacement.list.scrollTop, 680);
    assert.equal(replacement.toggle.focusCount, 1);
    assert.deepEqual(replacement.toggle.focusOptions, { preventScroll: true });
  }
});

test("repeated Review content toggles restore only their current snapshot", () => {
  const first = createHarness({ contentType: "history", scrollTop: 120 });
  const firstInteraction = captureReviewProductListInteraction({
    page: first.page,
    activeElement: first.toggle,
  });
  const second = createHarness({ contentType: "history", scrollTop: 0 });
  restoreReviewProductListInteraction(firstInteraction, { page: second.page });

  second.list.scrollTop = 360;
  const secondInteraction = captureReviewProductListInteraction({
    page: second.page,
    activeElement: second.toggle,
  });
  const third = createHarness({ contentType: "history", scrollTop: 0 });
  restoreReviewProductListInteraction(secondInteraction, { page: third.page });

  assert.equal(second.list.scrollTop, 360);
  assert.equal(second.toggle.focusCount, 1);
  assert.equal(third.list.scrollTop, 360);
  assert.equal(third.toggle.focusCount, 1);
});

function createHarness({ contentType, scrollTop }) {
  const toggle = {
    dataset: {
      reviewProductId: "product-8",
      reviewContentType: contentType,
    },
    focusCount: 0,
    focusOptions: null,
    focus(options) {
      this.focusCount += 1;
      this.focusOptions = options;
    },
  };
  const list = {
    clientHeight: 180,
    scrollHeight: 900,
    scrollTop,
    contains(element) {
      return element === toggle;
    },
    querySelectorAll() {
      return [toggle];
    },
  };
  const page = {
    querySelector(selector) {
      return selector === ".pc-review-product-list__items" ? list : null;
    },
  };

  return { list, page, toggle };
}

test("Review Show and Remove retain the exact Product control on a replacement list", () => {
  for (const action of ["show", "remove"]) {
    const original = createActionHarness(["A", "B", "C"], 340);
    const focused = original.action("B", action);
    const interaction = captureReviewProductListInteraction({
      page: original.page,
      activeElement: focused,
    });
    const replacement = createActionHarness(["B", "A", "C"]);

    restoreReviewProductListInteraction(interaction, { page: replacement.page });

    assert.equal(replacement.list.scrollTop, 340);
    assert.equal(replacement.document.activeElement, replacement.action("B", action));
    assert.deepEqual(replacement.action("B", action).focusOptions, { preventScroll: true });
  }
});

test("explicit removal focuses the next surviving Remove control, then the previous one", () => {
  for (const { removed, remaining, expected } of [
    { removed: "A", remaining: ["B", "C"], expected: "B" },
    { removed: "B", remaining: ["A", "C"], expected: "C" },
    { removed: "D", remaining: ["A", "B", "C"], expected: "C" },
    { removed: "B", remaining: ["A", "D"], expected: "D" },
  ]) {
    const original = createActionHarness(["A", "B", "C", "D"], 180);
    const replacement = createActionHarness(remaining);
    const interaction = captureReviewProductListInteraction({
      page: original.page,
      activeElement: original.action(removed, "remove"),
      removedProductId: removed,
    });

    restoreReviewProductListInteraction(interaction, { page: replacement.page });

    assert.equal(replacement.document.activeElement, replacement.action(expected, "remove"));
    assert.equal(replacement.list.scrollTop, 180);
  }
});

test("removing the last focused Product returns to Add product with results closed", () => {
  const original = createActionHarness(["A"]);
  const interaction = captureReviewProductListInteraction({
    page: original.page,
    activeElement: original.action("A", "remove"),
    removedProductId: "A",
  });
  const replacement = createActionHarness([]);

  restoreReviewProductListInteraction(interaction, { page: replacement.page });

  assert.equal(replacement.document.activeElement, replacement.input);
  assert.equal(replacement.input.dataset.productPickerSuppressResults, "true");
  assert.equal(replacement.input.attributes["aria-expanded"], "false");
  assert.equal(replacement.results.hidden, true);
});

test("an incidental disappearance does not move focus to another Product or the picker", () => {
  const original = createActionHarness(["A", "B"]);
  for (const ids of [["B"], []]) {
    for (const removedProductId of [null, "B"]) {
      const interaction = captureReviewProductListInteraction({
        page: original.page,
        activeElement: original.action("A", "remove"),
        removedProductId,
      });
      const replacement = createActionHarness(ids);
      restoreReviewProductListInteraction(interaction, { page: replacement.page });
      assert.equal(replacement.document.activeElement, replacement.document.body);
    }
  }
});

test("a nonfocused removal retains the actual focused control", () => {
  const original = createActionHarness(["A", "B", "C"]);
  const interaction = captureReviewProductListInteraction({
    page: original.page,
    activeElement: original.action("C", "show"),
    removedProductId: "B",
  });
  const replacement = createActionHarness(["A", "C"]);
  restoreReviewProductListInteraction(interaction, { page: replacement.page });
  assert.equal(replacement.document.activeElement, replacement.action("C", "show"));
});

test("a removal never selects an unrelated new Product as a fallback", () => {
  const original = createActionHarness(["A", "B"]);
  const interaction = captureReviewProductListInteraction({
    page: original.page,
    activeElement: original.action("A", "remove"),
    removedProductId: "A",
  });
  const replacement = createActionHarness(["UNRELATED"]);
  restoreReviewProductListInteraction(interaction, { page: replacement.page });
  assert.equal(replacement.document.activeElement, replacement.document.body);
});

test("focus outside the list and newer focus acquired during rendering are not stolen", () => {
  const original = createActionHarness(["A", "B"], 260);
  const outside = {};
  const outsideInteraction = captureReviewProductListInteraction({
    page: original.page,
    activeElement: outside,
    removedProductId: "A",
  });
  const replacement = createActionHarness(["B"]);
  replacement.document.activeElement = outside;
  restoreReviewProductListInteraction(outsideInteraction, { page: replacement.page });
  assert.equal(replacement.document.activeElement, outside);
  assert.equal(replacement.list.scrollTop, 260);

  const removalInteraction = captureReviewProductListInteraction({
    page: original.page,
    activeElement: original.action("A", "remove"),
    removedProductId: "A",
  });
  restoreReviewProductListInteraction(removalInteraction, { page: replacement.page });
  assert.equal(replacement.document.activeElement, outside);
});

test("a fresh publication retains the new control rather than replaying a removal fallback", () => {
  const original = createActionHarness(["A", "B", "C"]);
  const interaction = captureReviewProductListInteraction({
    page: original.page,
    activeElement: original.action("A", "remove"),
    removedProductId: "A",
  });
  const replacement = createActionHarness(["B", "C"]);
  restoreReviewProductListInteraction(interaction, { page: replacement.page });
  assert.equal(replacement.document.activeElement, replacement.action("B", "remove"));

  replacement.list.scrollTop = 90;
  replacement.action("C", "show").focus();
  const latest = captureReviewProductListInteraction({
    page: replacement.page,
    activeElement: replacement.document.activeElement,
  });
  const published = createActionHarness(["B", "C"]);
  restoreReviewProductListInteraction(latest, { page: published.page });
  assert.equal(published.document.activeElement, published.action("C", "show"));
  assert.equal(published.list.scrollTop, 90);
});

function createActionHarness(ids, scrollTop = 0) {
  const body = {};
  const document = { body, activeElement: body };
  const controls = ids.flatMap((id) =>
    ["show", "remove"].map((action) => ({
      dataset: { reviewProductId: id, reviewProductAction: action },
      focus(options) {
        this.focusOptions = options;
        document.activeElement = this;
      },
    }))
  );
  const results = { hidden: false };
  const input = {
    dataset: {},
    attributes: {},
    focus() {
      document.activeElement = this;
    },
    closest: () => ({ querySelector: () => results }),
    setAttribute(name, value) {
      this.attributes[name] = value;
    },
  };
  const list = {
    scrollTop,
    contains: (element) => controls.includes(element),
    querySelectorAll: (selector) =>
      selector === "[data-review-product-id][data-review-product-action]" ? controls : [],
  };
  const page = {
    ownerDocument: document,
    querySelector(selector) {
      if (selector === ".pc-review-product-list__items") return ids.length ? list : null;
      if (selector === ".pc-product-picker__input") return input;
      return null;
    },
  };
  return {
    page,
    document,
    list,
    input,
    results,
    action: (id, action) =>
      controls.find(
        (control) =>
          control.dataset.reviewProductId === id && control.dataset.reviewProductAction === action
      ),
  };
}
