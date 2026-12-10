import assert from "node:assert/strict";
import test from "node:test";

import { applyGlobalHelpTooltips } from "./globalHelpTooltips.js";

test("replaces the generic Locator action tooltip with geographic hover help", () => {
  const attributes = new Map([
    ["aria-label", "Locator"],
    ["title", "Locator"],
  ]);
  const locatorAction = {
    dataset: {},
    tagName: "CALCITE-ACTION",
    textContent: "",
    getAttribute(name) {
      return attributes.get(name) ?? null;
    },
    setAttribute(name, value) {
      attributes.set(name, String(value));
    },
    removeAttribute(name) {
      attributes.delete(name);
    },
    matches(selector) {
      return selector
        .split(",")
        .some((part) => ["#main-map-locator-button", "calcite-action"].includes(part.trim()));
    },
    closest() {
      return null;
    },
    toggleAttribute(name, state) {
      if (state) attributes.set(name, "");
      else attributes.delete(name);
    },
    hasAttribute(name) {
      return attributes.has(name);
    },
  };
  const root = {
    querySelectorAll(selector) {
      return selector.includes("#main-map-locator-button") ? [locatorAction] : [];
    },
  };

  applyGlobalHelpTooltips(root);

  assert.equal(locatorAction.getAttribute("aria-label"), "Locator");
  assert.equal(locatorAction.hasAttribute("title"), false);
  assert.equal(locatorAction.getAttribute("data-app-original-title"), "Locator");
  assert.equal(locatorAction.hasAttribute("data-app-help"), true);
});

test("global help does not restore native titles on application-owned popup controls", () => {
  const attributes = new Map([
    ["data-popup-help", ""],
    ["aria-label", "Discard"],
  ]);
  const popupControl = {
    tagName: "BUTTON",
    textContent: "",
    dataset: {},
    getAttribute(name) {
      return attributes.get(name) ?? null;
    },
    hasAttribute(name) {
      return attributes.has(name);
    },
    setAttribute(name, value) {
      attributes.set(name, String(value));
    },
  };
  applyGlobalHelpTooltips({
    querySelectorAll(selector) {
      return selector.includes("[aria-label]") ? [popupControl] : [];
    },
  });
  assert.equal(popupControl.hasAttribute("title"), false);
  assert.equal(popupControl.getAttribute("aria-label"), "Discard");
});

test("Product search help belongs to the navbar action, not the search input", () => {
  const attributes = new Map([["aria-label", "Search products"]]);
  const action = {
    dataset: {},
    tagName: "CALCITE-ACTION",
    textContent: "",
    getAttribute(name) {
      return attributes.get(name) ?? null;
    },
    setAttribute(name, value) {
      attributes.set(name, String(value));
    },
    removeAttribute(name) {
      attributes.delete(name);
    },
    matches(selector) {
      return selector
        .split(",")
        .some((part) =>
          ["#main-map-product-search-button", "calcite-action"].includes(part.trim())
        );
    },
    closest() {
      return null;
    },
    toggleAttribute(name, state) {
      if (state) attributes.set(name, "");
      else attributes.delete(name);
    },
    hasAttribute(name) {
      return attributes.has(name);
    },
  };
  const searchInputAttributes = new Map([["aria-label", "Find product on map"]]);
  const searchInput = {
    ...action,
    tagName: "INPUT",
    getAttribute: (name) => searchInputAttributes.get(name) ?? null,
    hasAttribute: (name) => searchInputAttributes.has(name),
    removeAttribute: (name) => searchInputAttributes.delete(name),
    matches: (selector) => selector === "input, select, textarea, calcite-input, calcite-combobox",
    toggleAttribute(name, state) {
      if (state) searchInputAttributes.set(name, "");
      else searchInputAttributes.delete(name);
    },
  };
  applyGlobalHelpTooltips({
    querySelectorAll(selector) {
      if (selector.includes("#main-map-product-search-button")) return [action, searchInput];
      return [];
    },
  });
  assert.equal(action.getAttribute("aria-label"), "Search products");
  assert.equal(action.hasAttribute("data-app-help"), true);
  assert.equal(searchInput.hasAttribute("title"), false);
  assert.equal(searchInput.hasAttribute("data-app-help"), false);
});
