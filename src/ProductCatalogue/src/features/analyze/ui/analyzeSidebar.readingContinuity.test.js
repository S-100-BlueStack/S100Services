import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { runInNewContext } from "node:vm";
import test from "node:test";
import * as reading from "./analyzeReadingContinuity.js";
import * as datasets from "../domain/analyzeDatasetList.js";
import * as catalogDomain from "../../products/domain/productCatalog.js";

// Model the native DOM operations used by the sidebar. The isolated browser
// acceptance separately verifies real layout, scroll clamping and focus.
function createDocument() {
  const document = { activeElement: null };
  class Element {
    children = [];
    attributes = {};
    dataset = {};
    className = "";
    textContent = "";
    open = false;
    scrollTop = 0;
    scrollLeft = 0;
    parentElement = null;
    value = "";
    style = { setProperty() {} };
    listeners = {};
    classList = {
      add: (...names) => {
        this.className = [
          ...new Set([...this.className.split(/\s+/).filter(Boolean), ...names]),
        ].join(" ");
      },
      remove: (name) => {
        this.className = this.className
          .split(/\s+/)
          .filter((value) => value !== name)
          .join(" ");
      },
      toggle: (name, force) => {
        if (force) this.classList.add(name);
        else this.classList.remove(name);
      },
    };
    constructor(tag) {
      this.tagName = tag.toUpperCase();
      this.ownerDocument = document;
    }
    get firstElementChild() {
      return this.children[0] ?? null;
    }
    get lastElementChild() {
      return this.children.at(-1) ?? null;
    }
    get isConnected() {
      return this === document.body || Boolean(this.parentElement?.isConnected);
    }
    setAttribute(name, value) {
      this.attributes[name] = String(value);
    }
    getAttribute(name) {
      return this.attributes[name] ?? null;
    }
    hasAttribute(name) {
      return Object.hasOwn(this.attributes, name);
    }
    removeAttribute(name) {
      delete this.attributes[name];
    }
    matches(selector) {
      if (selector.startsWith(".")) return this.className.split(/\s+/).includes(selector.slice(1));
      if (selector.startsWith("#")) return this.id === selector.slice(1);
      if (selector.startsWith("[")) {
        const [, name, value] = selector.match(/^\[([^=\]]+)(?:="([^"]*)")?\]$/);
        return value === undefined ? this.hasAttribute(name) : this.getAttribute(name) === value;
      }
      return this.tagName === selector.toUpperCase();
    }
    querySelectorAll(selector) {
      return this.children.flatMap((child) => [
        ...(child.matches(selector) ? [child] : []),
        ...child.querySelectorAll(selector),
      ]);
    }
    querySelector(selector) {
      return this.querySelectorAll(selector)[0] ?? null;
    }
    closest(selector) {
      if (this.matches(selector)) return this;
      return this.parentElement?.closest(selector) ?? null;
    }
    contains(node) {
      return node === this || this.children.some((child) => child.contains(node));
    }
    remove() {
      if (!this.parentElement) return;
      if (this.contains(document.activeElement)) document.activeElement = document.body;
      this.parentElement.children = this.parentElement.children.filter((child) => child !== this);
      this.parentElement = null;
    }
    insertBefore(child, reference) {
      if (child === reference) return child;
      child.remove();
      const index = reference ? this.children.indexOf(reference) : this.children.length;
      this.children.splice(index, 0, child);
      child.parentElement = this;
      return child;
    }
    appendChild(child) {
      return this.insertBefore(child, null);
    }
    append(...children) {
      children.forEach((child) => this.appendChild(child));
    }
    prepend(child) {
      this.insertBefore(child, this.firstElementChild);
    }
    replaceChildren(...children) {
      [...this.children].forEach((child) => child.remove());
      this.append(...children);
    }
    replaceWith(next) {
      this.parentElement.insertBefore(next, this);
      this.remove();
    }
    addEventListener(name, callback) {
      this.listeners[name] = callback;
    }
    dispatchEvent(event) {
      const parent = this.parentElement;
      this.listeners[event.type]?.(event);
      if (event.bubbles) parent?.dispatchEvent(event);
      return !event.defaultPrevented;
    }
    emit(type, options = {}) {
      const event = {
        type,
        target: this,
        preventDefault() {
          this.defaultPrevented = true;
        },
        ...options,
      };
      this.dispatchEvent(event);
      return event;
    }
    click() {
      this.emit("click");
    }
    getClientRects() {
      if (!this.isConnected || this.hidden) return [];
      for (let node = this; node.parentElement; node = node.parentElement) {
        if (node.parentElement.hidden) return [];
        if (
          node.parentElement.tagName === "DETAILS" &&
          !node.parentElement.open &&
          node.tagName !== "SUMMARY"
        ) {
          return [];
        }
      }
      return [{}];
    }
    getBoundingClientRect() {
      return { top: 0, bottom: 0 };
    }
    focus() {
      if (this.disabled || !this.getClientRects().length || document.activeElement === this) return;
      const previous = document.activeElement;
      document.activeElement = this;
      previous?.emit("focusout", { bubbles: true });
      this.emit("focus");
    }
    setSelectionRange(start, end, direction = "none") {
      this.selectionStart = start;
      this.selectionEnd = end;
      this.selectionDirection = direction;
    }
  }
  document.createElement = (tag) => new Element(tag);
  document.body = new Element("body");
  document.activeElement = document.body;
  document.getElementById = (id) => document.body.querySelector(`#${id}`);
  document.querySelector = (selector) => document.body.querySelector(selector);
  document.body.appendChild(document.createElement("calcite-shell"));
  return document;
}

const source = (await readFile(new URL("./analyzeSidebar.js", import.meta.url), "utf8"))
  .replace(/^import[\s\S]*?from "[^"]+";\s*/gm, "")
  .replace(/^import "[^"]+";\s*/gm, "")
  .replace(/export function/g, "function");

const pickerSource = (
  await readFile(new URL("../../products/ui/productPicker.js", import.meta.url), "utf8")
)
  .replace(/^import[\s\S]*?from "[^"]+";\s*/gm, "")
  .replace(/export function/g, "function");

function harness() {
  const document = createDocument();
  const timeouts = [];
  const createPicker = runInNewContext(`${pickerSource}\ncreateProductPickerForm;`, {
    document,
    CustomEvent,
    window: { setTimeout: (callback) => timeouts.push(callback) },
    ...catalogDomain,
  });
  let pickerOptions;
  const el = (tag, text) => Object.assign(document.createElement(tag), { textContent: text });
  const render = runInNewContext(`${source}\nrenderAnalyzeSidebar;`, {
    document,
    ...reading,
    ...datasets,
    getStatusName: (status) => String(status ?? "Unknown"),
    formatElectronicProductStatus: (status) => String(status),
    resolveElectronicProductDisplayStatus: (status) => status,
    applyProductStatusTone() {},
    createPackageStatusIndicator: (status) => el("span", String(status)),
    createWorkspaceTransferLink: () => null,
    captureWorkspaceTransferFocus: () => null,
    restoreWorkspaceTransferFocus() {},
    createProductHistoryStateMessage: ({ title, message }) => el("p", `${title}: ${message}`),
    createProductHistorySummary: () => el("div", "Summary"),
    createProductHistoryEventList: () => el("div", "History events"),
    createProductPickerForm(options) {
      pickerOptions = options;
      return createPicker(options);
    },
    appendValidationViewerAction: (container) => container.appendChild(el("button", "View report")),
    appendIcEncReportViewerAction: (container) =>
      container.appendChild(el("button", "View report")),
  });
  const catalog = { products: ["A", "B", "C"], loading: false, error: null };
  let owner = {};
  return {
    document,
    pickerOptions: () => pickerOptions,
    flushFocusout() {
      while (timeouts.length) timeouts.shift()();
    },
    results: () => document.querySelector(".pc-product-picker__results"),
    render(products, options = {}) {
      render({
        datasetNames: products.map((product) => product.datasetName),
        products,
        productCatalog: catalog,
        readingState: owner,
        ...options,
      });
    },
    reset() {
      owner = {};
    },
    root: () => document.querySelector(".analyze-sidebar__content"),
    cards: () => document.querySelector(".analyze-products__list")?.children ?? [],
    list: () => document.querySelector(".analyze-dataset-list"),
    picker: () => document.querySelector(".pc-product-picker__input"),
    refresh: () => document.querySelector(".analyze-workspace-refresh"),
  };
}

function report(id, datasetName = "A", kind = "ValidationDiagnostic", revisionId = "r1") {
  const url = `/electronicproducts/${datasetName}/artifacts/${id}`;
  return {
    id,
    title: "Report.vld",
    url,
    summary: "Stored report",
    raw: {
      id,
      url,
      trackId: "track",
      revisionId,
      datasetName,
      productSpecification: "S101",
      kind,
      fileName: "Report.vld",
    },
  };
}
function product(datasetName, source = "enc", extra = {}) {
  return {
    datasetName,
    productContext: { identityKey: JSON.stringify([source, datasetName]) },
    workspaceLoadState: "loaded",
    status: 1,
    edition: 1,
    history: { endpointAvailable: true, events: [] },
    internalValidationReports: [report("a1", datasetName), report("a2", datasetName)],
    ...extra,
  };
}
const section = (card, name) => card.querySelector(`.analyze-${name}`);
const reports = (card) => card.querySelectorAll(".analyze-internal-validation__report");

test("Analyze requests an anchored picker overlay that stays closed after selection", () => {
  const h = harness();
  h.render([product("A")]);
  const options = h.pickerOptions();
  assert.equal(options.overlayResults, true);
  assert.equal(options.suppressResultsOnCommit, true);
  assert.equal(options.requireCatalogMatch, true);
  assert.equal(options.eventName, "pc-analyze-dataset-add");
  assert.deepEqual([...options.excludedProductNames], ["A"]);
});

test("targeted refresh keeps unrelated Product DOM, report nodes, focus and disclosures", () => {
  const h = harness();
  const a = product("A");
  const b = product("B");
  h.render([a, b]);
  const [oldA, oldB] = h.cards();
  const history = section(oldA, "history");
  const validation = section(oldA, "internal-validation");
  const reportCard = reports(oldA)[0];
  reportCard.open = false;
  history.open = true;
  oldB.open = false;
  h.list().open = false;
  const inner = validation.querySelector(".analyze-internal-validation__content");
  inner.scrollTop = 70;
  history.firstElementChild.focus();
  h.render([a, { ...b, edition: 2 }]);
  assert.equal(h.cards()[0], oldA);
  assert.notEqual(h.cards()[1], oldB);
  assert.equal(reports(h.cards()[0])[0], reportCard);
  assert.equal(reportCard.open, false);
  assert.equal(inner.scrollTop, 70);
  assert.equal(h.cards()[1].open, false);
  assert.equal(h.list().open, false);
  assert.equal(h.document.activeElement, history.firstElementChild);
  assert.equal(h.cards()[1].querySelector(".analyze-info-row__value").textContent, 2);
});

test("updated Product restores only matching report identity and renders new ownership", () => {
  const h = harness();
  const a = product("A");
  h.render([a]);
  const old = h.cards()[0];
  const [first, second] = reports(old);
  first.open = false;
  second.open = false;
  section(old, "history").open = true;
  const refreshed = product("A", "enc", {
    status: 9,
    internalValidationReports: [report("a2"), report("a1", "A", "ValidationDiagnostic", "r2")],
  });
  first.firstElementChild.focus();
  h.render([refreshed]);
  const next = h.cards()[0];
  assert.notEqual(next, old);
  assert.equal(section(next, "history").open, true);
  assert.deepEqual(
    reports(next).map((node) => node.open),
    [false, true]
  );
  assert.equal(section(next, "product-card__status").textContent, "9");
  assert.equal(h.document.activeElement, section(next, "internal-validation").firstElementChild);
  const oldLink = first.querySelector("calcite-link");
  assert.equal(oldLink.isConnected, false);
});

test("manual load preserves presentation across repeated loading and uses only new content", () => {
  const h = harness();
  const a = product("A");
  h.render([a]);
  const history = section(h.cards()[0], "history");
  history.open = true;
  section(h.cards()[0], "xml").open = true;
  h.list().open = false;
  h.root().scrollTop = 123;
  h.refresh().focus();
  h.render([a], { loading: true });
  const loading = h.document.querySelector(".analyze-sidebar__loading");
  assert.equal(h.document.activeElement, loading);
  assert.equal(h.cards().length, 0);
  assert.equal(history.isConnected, false);
  h.list().open = true;
  h.render([], { datasetNames: ["A"], loading: true });
  assert.equal(h.document.activeElement, loading);
  h.render([product("A", "enc", { edition: 4, internalValidationReports: [] })]);
  assert.equal(h.document.activeElement, h.refresh());
  assert.equal(h.root().scrollTop, 123);
  assert.equal(h.list().open, true);
  assert.equal(section(h.cards()[0], "history").open, true);
  assert.equal(section(h.cards()[0], "xml").open, true);
  assert.equal(reports(h.cards()[0]).length, 0);
  assert.equal(h.cards()[0].querySelector(".analyze-info-row__value").textContent, 4);
});

test("focus moved outside the sidebar during loading is not reclaimed", () => {
  const h = harness();
  const a = product("A");
  h.render([a]);
  h.refresh().focus();
  h.render([a], { loading: true });
  const outside = h.document.body.appendChild(h.document.createElement("button"));
  outside.focus();
  h.render([product("A")]);
  assert.equal(h.document.activeElement, outside);
});

test("workspace reset while loading discards pending disclosure state", () => {
  const h = harness();
  const a = product("A");
  h.render([a]);
  h.cards()[0].open = false;
  h.list().open = false;
  h.render([a], { loading: true });
  h.reset();
  h.render([], { datasetNames: ["A"], loading: true });
  assert.ok(h.document.querySelector(".analyze-sidebar__loading")?.isConnected);
  h.render([product("A")]);
  assert.equal(h.cards()[0].open, true);
  assert.equal(h.list().open, true);
});

test("package member state is keyed by exact member Product, not slot or display name", () => {
  const h = harness();
  const member = (source, key) => product("A", source, { memberKey: key, memberLabel: key });
  const pkg = (members) =>
    product("A", "enc", { workUnit: { kind: "package", identityKey: "p1" }, members });
  h.render([pkg([member("s101", "primary"), member("s57", "legacy")])]);
  const before = h.cards()[0].querySelectorAll(".analyze-package-member");
  before[0].open = false;
  section(before[1], "history").open = true;
  h.render([pkg([member("other", "primary"), member("s57", "legacy")])]);
  const after = h.cards()[0].querySelectorAll(".analyze-package-member");
  assert.equal(after[0].open, true);
  assert.equal(section(after[1], "history").open, true);
});

test("catalogue replacement preserves focused list toggle, draft and selection", () => {
  const h = harness();
  const a = product("A");
  h.render([a]);
  const toggle = h.list().querySelector("input");
  toggle.focus();
  h.render([a], { productCatalog: { products: ["A", "B"] } });
  assert.notEqual(h.list().querySelector("input"), toggle);
  assert.equal(h.document.activeElement, h.list().querySelector("input"));
  h.picker().value = "Harbour";
  h.picker().setSelectionRange(1, 4);
  h.picker().focus();
  h.render([a], { productCatalog: { products: ["A", "B", "C"] } });
  assert.equal(h.document.activeElement, h.picker());
  assert.equal(h.picker().value, "Harbour");
  assert.equal(h.picker().selectionStart, 1);
  assert.equal(h.picker().selectionEnd, 4);
});

test("composition changes retain surviving disclosures and bulk controls", () => {
  const h = harness();
  const a = product("A");
  const b = product("B");
  h.render([a, b]);
  const oldB = h.cards()[1];
  h.cards()[0].open = false;
  h.render([b]);
  assert.equal(h.cards()[0], oldB);
  h.render([b, a]);
  assert.equal(h.cards()[1].open, true);
  const action = (name) => h.document.querySelector(`[data-analyze-reading-key="${name}"]`);
  action("collapse-all").click();
  assert.ok(h.cards().every((card) => !card.open));
  action("open-all").click();
  assert.ok(h.cards().every((card) => card.open));
});

test("duplicate Product identity cannot reuse an ambiguous card or reading state", () => {
  const h = harness();
  const a = product("A");
  h.render([a, a]);
  const before = [...h.cards()];
  before[0].open = false;
  h.render([a]);
  assert.ok(!before.includes(h.cards()[0]));
  assert.equal(h.cards()[0].open, true);
});

test("Analyze preserves an explicitly dismissed picker draft when replacing the catalog", () => {
  const h = harness();
  const a = product("A");
  h.render([a]);
  const input = h.picker();
  input.value = "Harbour";
  input.setSelectionRange(1, 4);
  input.focus();
  input.dataset.productPickerResultsDismissed = "true";

  for (let count = 0; count < 2; count++) {
    h.render([a], { productCatalog: { products: ["A", "Harbour"] } });
    const next = h.picker();
    assert.equal(h.document.activeElement, next);
    assert.equal(next.value, "Harbour");
    assert.deepEqual([next.selectionStart, next.selectionEnd], [1, 4]);
    assert.equal(next.dataset.productPickerResultsDismissed, "true");
  }
  const outside = h.document.body.appendChild(h.document.createElement("button"));
  outside.focus();
  h.render([a], { productCatalog: { products: ["A", "Harbour"] } });
  assert.equal(h.document.activeElement, outside);
  assert.equal(h.picker().dataset.productPickerResultsDismissed, undefined);
});

for (const selection of ["suggestion", "submit"]) {
  test(`Analyze ${selection} keeps suggestions closed through synchronous and later sidebar renders`, () => {
    const h = harness();
    h.render([]);
    const input = h.picker();
    input.focus();
    input.value = "A";
    input.emit("input");
    assert.equal(h.results().hidden, false);
    const additions = [];
    h.root().addEventListener("pc-analyze-dataset-add", (event) => {
      const names = [...event.detail.productNames];
      additions.push(names);
      // Publish the selected composition before the asynchronous content load,
      // as Analyze does when the Introduction selection requirement becomes ready.
      h.render([], { datasetNames: names, loading: true });
    });

    if (selection === "suggestion") {
      const option = h.results().querySelector(".pc-product-picker__option");
      option.focus();
      option.click();
    } else {
      input.closest(".pc-product-picker").emit("submit");
    }
    h.flushFocusout();
    assert.deepEqual(additions, [["A"]]);
    assert.equal(input.isConnected, false);
    assert.equal(h.list().querySelector(".analyze-dataset-list__item-name").textContent, "A");

    const assertClosed = () => {
      assert.equal(h.document.activeElement, h.picker());
      assert.equal(h.picker().value, "");
      assert.equal(h.picker().getAttribute("aria-expanded"), "false");
      assert.equal(h.results().hidden, true, "suggestions must not cover Manage Products");
    };
    assertClosed();
    for (let count = 0; count < 2; count++) {
      const previous = h.picker();
      h.render([product("A")], { productCatalog: { products: ["A", "B", "C"] } });
      h.flushFocusout();
      assert.notEqual(h.picker(), previous);
      assertClosed();
    }

    const next = h.picker();
    next.click();
    assert.equal(h.results().hidden, false);
    assert.equal(h.results().querySelector(".pc-product-picker__option").textContent, "B");
    next.emit("keydown", { key: "Escape" });
    assert.equal(h.results().hidden, true);
    next.emit("keydown", { key: "ArrowDown" });
    assert.equal(h.results().hidden, false);
    assert.equal(h.document.activeElement, h.results().querySelector(".pc-product-picker__option"));
    const outside = h.document.body.appendChild(h.document.createElement("button"));
    outside.focus();
    h.flushFocusout();
    h.render([product("A")], { productCatalog: { products: ["A", "B", "C"] } });
    assert.equal(h.document.activeElement, outside);
    assert.equal(h.results().hidden, true);
    h.picker().focus();
    assert.equal(h.results().hidden, false);
    assert.deepEqual(additions, [["A"]]);
  });
}

test("Analyze invalid typed selection keeps the editable draft and open suggestions", () => {
  const h = harness();
  h.render([]);
  const input = h.picker();
  input.focus();
  input.value = "UNKNOWN";
  input.emit("input");
  let additions = 0;
  h.root().addEventListener("pc-analyze-dataset-add", () => additions++);
  input.closest(".pc-product-picker").emit("submit");
  assert.equal(additions, 0);
  assert.equal(input.value, "UNKNOWN");
  assert.equal(h.results().hidden, false);
  assert.match(
    h.document.querySelector(".pc-product-picker__help").textContent,
    /Product not found/
  );
});
