import { previewAoiKey } from "../../../shared/api/bindingPreview.js";
import { createPackageGeometryOverlay } from "../../map/packages/createPackageGeometryOverlay.js";
import { createPackageGeometryReceipts } from "../../map/packages/createPackageGeometryReceipts.js";
import test from "node:test";
import assert from "node:assert/strict";
import { createDescriptionDraftControls } from "../../packageEditor/createDescriptionDraftControls.js";
import { validateDescriptionDraft } from "../../../shared/domain/packageDescriptions.js";
import { createPackageEditorServices } from "../../assignments/services/packageEditorServices.js";
import { createAssignmentPage } from "./createAssignmentPage.js";
import { packageEditDisabledReason } from "../../packageEditor/packageEditorPresentation.js";
import { CatalogueApiError } from "../../../shared/api/catalogueClient.js";
import { REQUIRED_ASSIGNMENT_PAGE_TARGETS } from "./assignmentPageContract.js";

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((ok, fail) => {
    resolve = ok;
    reject = fail;
  });
  return { promise, resolve, reject };
}

function fakeDom(parsedDescription) {
  const oldDocument = globalThis.document;
  const oldWindow = globalThis.window;
  const oldOption = globalThis.Option;
  let root;
  const targets = new Map();

  class Node {
    constructor(tagName) {
      this.nodeType = 1;
      this.tagName = tagName.toUpperCase();
      this.children = [];
      this.childNodes = this.children;
      this.attributes = new Map();
      this.dataset = {};
      this.value = "";
      this.textContent = "";
      this.hidden = false;
      this.disabled = false;
      this.inert = false;
      this.classes = new Set();
      this.classList = {
        add: (name) => this.classes.add(name),
        toggle: (name, enabled) => {
          if (enabled) this.classes.add(name);
          else this.classes.delete(name);
        },
        contains: (name) => this.classes.has(name),
      };
    }
    get firstElementChild() {
      return this.children[0] ?? null;
    }
    setAttribute(name, value) {
      this.attributes.set(name, String(value));
    }
    getAttribute(name) {
      return this.attributes.get(name) ?? null;
    }
    removeAttribute(name) {
      this.attributes.delete(name);
    }
    addEventListener(type, handler) {
      this.listeners ??= new Map();
      this.listeners.set(type, handler);
      if (type === "click") (this.clickListeners ??= []).push(handler);
    }
    removeEventListener(type) {
      this.listeners?.delete(type);
    }
    click() {
      for (const handler of this.clickListeners ?? [])
        handler({ target: this, button: 0, preventDefault() {} });
    }
    append(...nodes) {
      for (const node of nodes) {
        if (node.parent) node.remove();
        node.parent = this;
        this.children.push(node);
      }
    }
    replaceChildren(...nodes) {
      for (const child of this.children) child.parent = null;
      this.children = [];
      this.childNodes = this.children;
      this.append(...nodes);
    }
    insertBefore(node, before) {
      if (node.parent) node.remove();
      node.parent = this;
      const index = before ? this.children.indexOf(before) : -1;
      this.children.splice(index < 0 ? this.children.length : index, 0, node);
    }
    remove() {
      if (!this.parent) return;
      this.parent.children.splice(this.parent.children.indexOf(this), 1);
      this.parent = null;
    }
    contains(node) {
      return this === node || this.children.some((child) => child.contains?.(node));
    }
    focus() {
      globalThis.document.activeElement = this;
    }
    closest(selector) {
      if (selector === "[data-feature-id]") return this.dataset.featureId ? this : null;
      return { hidden: false };
    }
    showModal() {
      this.open = true;
    }
    close() {
      this.open = false;
      this.listeners?.get("close")?.();
    }
    querySelector(selector) {
      if (this.className === "dc-editor-geometry") {
        const match = /^\[(data-(?:geometry|creator))="([^"]+)"\]$/.exec(selector);
        if (!match || !this.innerHTML.includes(`${match[1]}="${match[2]}"`)) return null;
        this.geometryControls ??= new Map();
        if (!this.geometryControls.has(selector)) {
          const control = new Node("button");
          control.value = { scope: "aoi", group: "1", review: "latest" }[match[2]] ?? "";
          this.geometryControls.set(selector, control);
        }
        return this.geometryControls.get(selector);
      }
      if (this === root) {
        const match = /^\[data-([a-z-]+)\]$/.exec(selector);
        if (match) return targets.get(match[1]);
        if (selector === ".dc-assignment-legend") return new Node("div");
        if (selector === ".dc-prototype-toolbar > span") return new Node("span");
      }
      return null;
    }
    querySelectorAll(selector) {
      return selector === "[data-feature-id]"
        ? this.children.filter((child) => child.dataset.featureId)
        : [];
    }
  }

  globalThis.document = {
    activeElement: null,
    createDocumentFragment() {
      const fragment = new Node("fragment");
      fragment.nodeType = 11;
      return fragment;
    },
    createTextNode(value) {
      const text = new Node("text");
      text.nodeType = 3;
      text.textContent = value;
      return text;
    },
    createElement(tagName) {
      const node = new Node(tagName);
      if (tagName === "template") {
        node.content = new Node("fragment");
        Object.defineProperty(node, "innerHTML", {
          set(source) {
            // The description test supplies the parsed text nodes for its fixture.
            const parsed = parsedDescription?.get(source);
            if (parsed !== undefined) node.content.append(document.createTextNode(parsed));
          },
        });
      }
      if (tagName === "main") {
        root = node;
        for (const key of REQUIRED_ASSIGNMENT_PAGE_TARGETS) targets.set(key, new Node("div"));
        targets.set("information-tabs", new Node("div"));
        targets.set("package-history", new Node("div"));
        targets.set("package-original", new Node("div"));
        targets.set("package-header", new Node("div"));
        targets.set("package-editor-actions", new Node("div"));
        targets.set("package-edit-status", new Node("p"));
        targets.get("type").previousSibling = { textContent: "Type" };
        targets.get("status").previousSibling = { textContent: "Status" };
        targets.get("search").previousSibling = { textContent: "Feature name" };
      }
      return node;
    },
  };
  globalThis.window = { addEventListener() {} };
  globalThis.Option = class {
    constructor(label, value) {
      this.label = label;
      this.value = value;
    }
  };

  return {
    get: (name) => targets.get(name),
    restore() {
      globalThis.document = oldDocument;
      globalThis.window = oldWindow;
      globalThis.Option = oldOption;
    },
  };
}

function packageData(id) {
  return {
    id,
    packageId: id,
    name: id,
    shortId: id,
    type: "NM",
    category: "NM",
    title: `Package ${id}`,
    descriptionEntries: [],
  };
}

function record(active) {
  return { relations: active ? { ENC: { active: true, workspaces: [] } } : {} };
}

async function flush() {
  await new Promise((resolve) => setImmediate(resolve));
}

test("Switching Package clears displayed details and bindings while retaining committed map state", async () => {
  const dom = fakeDom();
  const nextPackage = deferred();
  const nextBindings = deferred();
  const nextPipelines = deferred();
  const mapSelections = [];
  let pipelineReads = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
      get: (id) => (id === "B" ? nextPackage.promise : Promise.resolve(packageData(id))),
    },
    assignments: {
      load: (id) => (id === "B" ? nextBindings.promise : Promise.resolve(record(true))),
    },
    workStreams: {
      list: () => {
        pipelineReads++;
        return pipelineReads === 1
          ? Promise.resolve({ items: [{ id: "ENC", name: "ENC" }], total: 1 })
          : nextPipelines.promise;
      },
    },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({
        view: null,
        selectContext: (feature) => mapSelections.push(feature?.id ?? null),
        destroy() {},
      }),
      runtimeConfig: { sourceMode: "live" },
    });
    page.activate();
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    assert.equal(dom.get("work-streams").children.length, 1);
    assert.equal(dom.get("map-empty").hidden, true);
    const before = [...mapSelections];
    globalThis.document.activeElement = dom.get("work-streams").children[0];
    const pending = page.selectPackage("B");
    await flush();
    assert.equal(globalThis.document.activeElement, dom.get("search"));
    assert.match(dom.get("selection-status").textContent, /Loading Package/);
    assert.equal(dom.get("map-empty").hidden, true);
    assert.deepEqual(mapSelections, before);
    assert.deepEqual(dom.get("work-streams").children, []);
    assert.equal(dom.get("package-name").textContent, "");
    assert.deepEqual(dom.get("saved-bindings").children, []);
    assert.deepEqual(dom.get("information").children, []);
    assert.match(dom.get("work-stream-status").textContent, /Loading Processes/);
    assert.equal(dom.get("work-streams").inert, true);

    nextPackage.resolve(packageData("B"));
    await flush();
    assert.deepEqual(mapSelections, before);
    nextBindings.resolve(record(false));
    assert.equal(await pending, true);
    assert.deepEqual(mapSelections, [...before, "B"]);
    assert.match(dom.get("work-stream-status").textContent, /Loading Processes/);
    assert.deepEqual(dom.get("work-streams").children, []);
    assert.equal(dom.get("work-streams").inert, true);

    nextPipelines.resolve({ items: [{ id: "ENC", name: "ENC" }], total: 1 });
    await flush();
    assert.equal(dom.get("work-streams").children.length, 1);
    assert.equal(dom.get("work-streams").inert, false);
    assert.equal(dom.get("package-name").textContent, "B");
    assert.equal(
      dom.get("selection-status").textContent,
      "Selected Package is not on this results page."
    );
    assert.equal(dom.get("map-empty").hidden, true);
    assert.doesNotMatch(dom.get("work-stream-status").textContent, /Select a Package/);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Failed Package selection keeps the previous bindings and offers selection Retry", async () => {
  const dom = fakeDom();
  const mapSelections = [];
  const firstFailure = deferred();
  let attempts = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
      get: async (id) => {
        if (id === "B" && ++attempts === 1) return firstFailure.promise;
        return packageData(id);
      },
    },
    assignments: { load: async () => record(true) },
    workStreams: {
      list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }),
    },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({
        view: null,
        selectContext: (feature) => mapSelections.push(feature?.id ?? null),
        destroy() {},
      }),
      runtimeConfig: { sourceMode: "live" },
    });
    page.activate();
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const previousRows = [...dom.get("work-streams").children];
    const previousMap = [...mapSelections];

    const pending = page.selectPackage("B");
    await flush();
    assert.equal(dom.get("package-name").textContent, "");
    assert.deepEqual(dom.get("saved-bindings").children, []);
    assert.deepEqual(dom.get("work-streams").children, []);
    assert.equal(dom.get("work-streams").inert, true);

    firstFailure.reject(new Error("Package unavailable"));
    assert.equal(await pending, false);
    await flush();
    assert.match(dom.get("selection-status").textContent, /Package unavailable/);
    assert.equal(dom.get("package-name").textContent, "A");
    assert.equal(dom.get("selection-retry").hidden, false);
    assert.equal(dom.get("map-empty").hidden, true);
    assert.deepEqual(dom.get("work-streams").children, previousRows);
    assert.equal(dom.get("work-streams").inert, false);
    assert.deepEqual(mapSelections, previousMap);

    assert.equal(await page.selectPackage("B"), true);
    await flush();
    assert.equal(dom.get("selection-retry").hidden, true);
    assert.equal(mapSelections.at(-1), "B");
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Failed Pipeline catalogue does not show stale bindings under a new Package", async () => {
  const dom = fakeDom();
  let pipelineReads = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
      get: async (id) => packageData(id),
    },
    assignments: { load: async () => record(true) },
    workStreams: {
      list: async () => {
        pipelineReads++;
        if (pipelineReads === 2)
          throw new CatalogueApiError("Pipeline PIPE-42 is unavailable", { status: 403 });
        return { items: [{ id: "ENC", name: "ENC" }], total: 1 };
      },
    },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
      runtimeConfig: { sourceMode: "live" },
    });
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    assert.equal(dom.get("work-streams").children.length, 1);
    assert.equal(await page.selectPackage("B"), true);
    await flush();
    assert.equal(dom.get("work-stream-status").textContent, "Pipeline PIPE-42 is unavailable");
    assert.equal(dom.get("work-streams").children.length, 0);
    assert.equal(dom.get("work-stream-retry").disabled, false);

    dom.get("work-stream-retry").click();
    await flush();
    assert.equal(dom.get("work-streams").children.length, 1);
    assert.equal(dom.get("work-streams").inert, false);
    assert.doesNotMatch(dom.get("work-stream-status").textContent, /unavailable/);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("uncertain Save exposes read-only verification without repeating the mutation", async () => {
  const dom = fakeDom();
  let writes = 0;
  let verifies = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
      get: async (id) => packageData(id),
    },
    assignments: {
      load: async () => record(false),
      save: async () => {
        writes++;
        throw Object.assign(new Error("Binding write timed out; server outcome unknown"), {
          requiresReconciliation: true,
        });
      },
      reconcile: async () => {
        verifies++;
        return record(true);
      },
    },
    workStreams: {
      list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }),
    },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
      runtimeConfig: { sourceMode: "live" },
    });
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    checkbox.checked = true;
    checkbox.listeners.get("change")();
    dom.get("save").click();
    await flush();
    assert.equal(writes, 1);
    assert.equal(dom.get("save").disabled, true);
    assert.equal(dom.get("reconcile").hidden, false);
    assert.equal(dom.get("abandon").hidden, false);
    assert.match(dom.get("save-error").textContent, /outcome unknown/);
    assert.equal(await page.allowLeave(), false);

    dom.get("reconcile").click();
    await flush();
    assert.equal(verifies, 1);
    assert.equal(writes, 1);
    assert.equal(dom.get("reconcile").hidden, true);
    assert.equal(dom.get("abandon").hidden, true);
    assert.equal(dom.get("save").disabled, true);
    assert.equal(dom.get("save-icon").getAttribute("icon"), "save");
    assert.equal(dom.get("draft-status").textContent, "");
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("confirmed local discard clears uncertain Package without claiming rollback", async () => {
  const dom = fakeDom();
  let writes = 0;
  let confirms = 0;
  globalThis.window.confirm = (message) => {
    confirms++;
    assert.match(message, /will not undo server changes/);
    return true;
  };
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
      get: async (id) => packageData(id),
    },
    assignments: {
      load: async () => record(false),
      save: async () => {
        writes++;
        throw Object.assign(new Error("Write timed out"), { requiresReconciliation: true });
      },
    },
    workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
      runtimeConfig: { sourceMode: "live" },
    });
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    checkbox.checked = true;
    checkbox.listeners.get("change")();
    dom.get("save").click();
    await flush();
    assert.equal(dom.get("abandon").hidden, false);
    dom.get("abandon").click();
    assert.equal(confirms, 1);
    assert.equal(writes, 1);
    assert.equal(dom.get("map-empty").hidden, false);
    assert.equal(await page.allowLeave(), true);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Live search submits the literal query, trusts server paging and retains selected draft and map", async () => {
  const dom = fakeDom();
  const calls = [];
  const mapSelections = [];
  let selectionReads = 0;
  let bindingReads = 0;
  let historyReads = 0;
  const services = {
    source: "live",
    categories: async () => [{ id: "NM", name: "Notices" }],
    readPackageHistory: async () => {
      historyReads++;
      return { items: [], nextBefore: null };
    },
    features: {
      search: async (query) => {
        calls.push(query);
        const items = query.search ? [packageData("later-original-page")] : [packageData("A")];
        return {
          items,
          page: query.page,
          pageSize: 25,
          total: query.search ? 26 : 45,
          appliedQuery: query.search,
        };
      },
      get: async (id) => {
        selectionReads++;
        return packageData(id);
      },
    },
    assignments: {
      load: async () => {
        bindingReads++;
        return record(false);
      },
    },
    workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
  };
  let page;
  const submit = () => dom.get("filter-form").listeners.get("submit")({ preventDefault() {} });
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({
        view: null,
        selectContext: (feature) => mapSelections.push(feature?.id),
        destroy() {},
      }),
    });
    page.activate();
    await flush();
    assert.equal(calls.length, 1);
    assert.equal(calls[0].search, "");
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    checkbox.checked = true;
    checkbox.listeners.get("change")();
    assert.equal(page.hasUnsavedDraft(), true);
    const previousMap = [...mapSelections];
    const oldRow = dom.get("features").children[0];

    dom.get("search").value = "Source/Ref  42";
    dom.get("search").listeners.get("input")();
    assert.equal(calls.length, 1);
    assert.equal(dom.get("features").inert, true);
    dom.get("features").listeners.get("click")({ target: oldRow });
    submit();
    submit();
    await flush();
    assert.equal(calls.length, 2);
    assert.equal(dom.get("list-status").textContent, "26 matching Packages");
    assert.equal(dom.get("features").children[0].dataset.featureId, "later-original-page");
    assert.equal(
      dom.get("selection-status").textContent,
      "Selected Package is not on this results page."
    );

    dom.get("feature-next").click();
    await flush();
    assert.equal(dom.get("feature-page").textContent, "Page 2 of 2");
    dom.get("feature-retry").click();
    await flush();
    dom.get("type").value = "NM";
    dom.get("type").listeners.get("change")();
    await flush();
    dom.get("status").value = "Discarded";
    dom.get("status").listeners.get("change")();
    await flush();
    dom.get("search").value = "";
    dom.get("search").listeners.get("input")();
    submit();
    await flush();
    assert.deepEqual(
      calls.map(({ search, page, type, status }) => [search, page, type, status]),
      [
        ["", 0, "", ""],
        ["Source/Ref  42", 0, "", ""],
        ["Source/Ref  42", 1, "", ""],
        ["Source/Ref  42", 1, "", ""],
        ["Source/Ref  42", 0, "NM", ""],
        ["Source/Ref  42", 0, "NM", "Discarded"],
        ["", 0, "NM", "Discarded"],
      ]
    );
    assert.deepEqual(mapSelections, previousMap);
    assert.equal(selectionReads, 1);
    assert.equal(bindingReads, 1);
    assert.equal(historyReads, 0);
    assert.equal(page.hasUnsavedDraft(), true);
    assert.equal(page.getSelectedPackageShortId(), "A");
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Live details show ordered fields and only saved Pipeline and Workspace bindings", async () => {
  const dom = fakeDom();
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
      get: async (id) => packageData(id),
    },
    assignments: {
      load: async () => ({
        relations: {
          ENC: { active: true, workspaces: [{ name: "Kattegat" }] },
        },
      }),
    },
    workStreams: {
      list: async () => ({ items: [{ id: "ENC", name: "ENC Production" }], total: 1 }),
    },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
    });
    const html = page.element.innerHTML;
    assert.equal(page.element.getAttribute("aria-label"), "Package Process assignment");
    assert.match(html, /aria-label="Process assignments"/);
    assert.match(html, />Retry processes<\/button>/);
    const left = html.split('class="dc-assignment-column dc-assignment-column--right"')[0];
    const right = html.split('class="dc-assignment-column dc-assignment-column--right"')[1];
    assert.ok(left.indexOf("dc-feature-panel") < left.indexOf("dc-work-stream-panel"));
    assert.ok(right.indexOf("dc-information-panel") < right.indexOf("dc-assignment-map-panel"));

    assert.equal(await page.selectPackage("A"), true);
    await flush();
    assert.equal(dom.get("package-name").textContent, "A");
    const labels = dom
      .get("information")
      .children[0].children.filter((item) => item.tagName === "DT")
      .map((item) => item.textContent);
    assert.deepEqual(labels, [
      "Title",
      "Category",
      "Severity",
      "Details",
      "Nautical charts",
      "Publication",
    ]);
    const binding = dom.get("saved-bindings").children[0];
    assert.equal(binding.children[0].textContent, "ENC Production");
    assert.equal(
      dom.get("work-stream-panel").getAttribute("aria-label"),
      "Process assignments for A"
    );
    assert.equal(binding.children[1].textContent, " · Kattegat");

    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    checkbox.checked = false;
    checkbox.listeners.get("change")();
    assert.equal(dom.get("saved-bindings").children[0].children[1].textContent, " · Kattegat");
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Package assignment shows saved automatic Workspace matches without manual controls or extra reads", async () => {
  const dom = fakeDom();
  const savedWorkspaces = [{ id: "ws1", name: "Kattegat" }];
  const mapContexts = [];
  let workspaceReads = 0;
  let writes = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
      get: async (id) => packageData(id),
    },
    assignments: {
      load: async () => ({ relations: { ENC: { active: true, workspaces: savedWorkspaces } } }),
      save: async () => {
        writes++;
        return record(true);
      },
    },
    workStreams: {
      list: async () => ({ items: [{ id: "ENC", name: "ENC Production" }], total: 1 }),
    },
    workspaces: {
      list: async () => {
        workspaceReads++;
        throw new Error("Full Workspace catalogue must not be read for automatic matches.");
      },
    },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({
        view: null,
        selectContext(feature, record) {
          mapContexts.push({ feature: feature?.id, workspaces: record.relations?.ENC?.workspaces });
        },
        destroy() {},
      }),
    });
    page.activate();
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const row = dom.get("work-streams").children[0];
    const pipelineCheckbox = row.children[0].children[0].children[0];
    const workspaceSection = row.children[2];
    const workspaceList = workspaceSection.children[1];
    assert.equal(workspaceSection.hidden, false);
    assert.equal(workspaceList.tagName, "UL");
    assert.deepEqual(
      workspaceList.children.map((item) => item.textContent),
      ["Kattegat"]
    );
    assert.ok(workspaceList.children.every((item) => item.tagName === "LI"));
    assert.equal(workspaceReads, 0);
    assert.equal(dom.get("save").disabled, true);
    const savedSummary = dom.get("saved-bindings").children[0].children[1].textContent;

    pipelineCheckbox.checked = false;
    pipelineCheckbox.listeners.get("change")();
    assert.equal(workspaceSection.hidden, true);
    assert.equal(dom.get("save").disabled, false);
    assert.equal(dom.get("saved-bindings").children[0].children[1].textContent, savedSummary);
    assert.equal(mapContexts.at(-1).workspaces.length, 1);
    assert.equal(writes, 0);

    pipelineCheckbox.checked = true;
    pipelineCheckbox.listeners.get("change")();
    assert.equal(workspaceSection.hidden, false);
    assert.equal(dom.get("save").disabled, true);
    assert.equal(workspaceList.children.length, 1);
    assert.equal(workspaceReads, 0);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Package list only loads bindings on selection and retains summaries across selections and pages", async () => {
  const dom = fakeDom();
  const bindingReads = [];
  let listReads = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async ({ page }) => {
        listReads++;
        return {
          items: page === 0 ? [packageData("A"), packageData("B")] : [packageData("C")],
          total: 3,
          page,
          pageSize: 2,
        };
      },
      get: async (id) => packageData(id),
      bindingSummaries: () => {
        throw new Error("Package list must not prefetch bindings");
      },
    },
    assignments: {
      load: async (id) => {
        bindingReads.push(id);
        return record(id === "A");
      },
    },
    workStreams: {
      list: async () => ({ items: [{ id: "ENC", name: "ENC Production" }], total: 1 }),
    },
  };
  let page;
  const row = (id) =>
    [...dom.get("features").children].find((element) => element.dataset.featureId === id);
  const status = (button) => button.children[0].children[1].textContent;
  const pipelines = (button) => button.children[0].children[0].children[1].textContent;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
    });
    await flush();
    assert.equal(listReads, 1);
    assert.deepEqual(bindingReads, []);
    assert.equal(status(row("A")), "Unknown");
    assert.equal(status(row("B")), "Unknown");

    assert.equal(await page.selectPackage("A"), true);
    await flush();
    assert.deepEqual(bindingReads, ["A"]);
    assert.equal(status(row("A")), "Assigned");
    assert.equal(pipelines(row("A")), "ENC Production");
    assert.equal(status(row("B")), "Unknown");

    assert.equal(await page.selectPackage("B"), true);
    await flush();
    assert.deepEqual(bindingReads, ["A", "B"]);
    assert.equal(status(row("A")), "Assigned");
    assert.equal(pipelines(row("A")), "ENC Production");
    assert.equal(status(row("B")), "Not assigned");

    dom.get("feature-next").click();
    await flush();
    assert.equal(row("A"), undefined);
    assert.equal(status(row("C")), "Unknown");
    assert.deepEqual(bindingReads, ["A", "B"]);
    dom.get("feature-prev").click();
    await flush();
    assert.equal(listReads, 3);
    assert.equal(status(row("A")), "Assigned");
    assert.equal(pipelines(row("A")), "ENC Production");
    assert.equal(status(row("B")), "Not assigned");
    assert.deepEqual(bindingReads, ["A", "B"]);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Package row reflects confirmed Save but not an unsaved Pipeline draft", async () => {
  const dom = fakeDom();
  let saved = false;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [packageData("A")], total: 1, page: 0, pageSize: 25 }),
      get: async (id) => packageData(id),
    },
    assignments: {
      load: async () => record(saved),
      save: async () => {
        saved = true;
        return record(saved);
      },
    },
    workStreams: {
      list: async () => ({ items: [{ id: "ENC", name: "ENC Production" }], total: 1 }),
    },
  };
  let page;
  try {
    page = createAssignmentPage({ services, createMap: () => ({ view: null, destroy() {} }) });
    await flush();
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const row = dom.get("features").children[0];
    assert.equal(row.children[0].children[1].textContent, "Not assigned");
    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    checkbox.checked = true;
    checkbox.listeners.get("change")();
    assert.equal(row.children[0].children[1].textContent, "Not assigned");
    dom.get("save").click();
    await flush();
    assert.equal(row.children[0].children[1].textContent, "Assigned");
    assert.equal(row.children[0].children[0].children[1].textContent, "ENC Production");
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Superseded Package page results cannot replace the latest page or cached bindings", async () => {
  const dom = fakeDom();
  const older = deferred();
  let firstPageReads = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async ({ page, search }) => {
        if (!search && ++firstPageReads === 2) return older.promise;
        return {
          items: [packageData(search ? "B" : "A")],
          total: 2,
          page,
          pageSize: 1,
        };
      },
      get: async (id) => packageData(id),
    },
    assignments: { load: async () => record(true) },
    workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
  };
  let page;
  try {
    page = createAssignmentPage({ services, createMap: () => ({ view: null, destroy() {} }) });
    await flush();
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    dom.get("feature-retry").click();
    await flush();
    dom.get("search").value = "B";
    dom.get("search").listeners.get("input")();
    dom.get("filter-form").listeners.get("submit")({ preventDefault() {} });
    await flush();
    const currentRow = dom.get("features").children[0];
    assert.equal(currentRow.dataset.featureId, "B");
    older.resolve({ items: [packageData("A")], total: 2, page: 0, pageSize: 1 });
    await flush();
    assert.equal(dom.get("features").children[0], currentRow);
    assert.equal(currentRow.dataset.featureId, "B");
    dom.get("search").value = "";
    dom.get("search").listeners.get("input")();
    dom.get("filter-form").listeners.get("submit")({ preventDefault() {} });
    await flush();
    // A was already inspected; its saved summary survives superseded page requests.
    assert.equal(dom.get("features").children[0].children[0].children[1].textContent, "Assigned");
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("An uncertain Save invalidates cached bindings until read-only reconciliation", async () => {
  const dom = fakeDom();
  let reads = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({ items: [packageData("A")], total: 1, page: 0, pageSize: 25 }),
      get: async (id) => packageData(id),
    },
    assignments: {
      load: async () => {
        reads++;
        return record(false);
      },
      save: async () => {
        const error = new Error("Write may have committed");
        error.requiresReconciliation = true;
        throw error;
      },
      reconcile: async () => {
        reads++;
        return record(true);
      },
    },
    workStreams: {
      list: async () => ({ items: [{ id: "ENC", name: "ENC Production" }], total: 1 }),
    },
  };
  let page;
  try {
    page = createAssignmentPage({ services, createMap: () => ({ view: null, destroy() {} }) });
    await flush();
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const row = dom.get("features").children[0];
    assert.equal(row.children[0].children[1].textContent, "Not assigned");
    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    checkbox.checked = true;
    checkbox.listeners.get("change")();
    dom.get("save").click();
    await flush();
    assert.equal(dom.get("reconcile").hidden, false);
    assert.equal(row.children[0].children[1].textContent, "Unknown");
    dom.get("reconcile").click();
    await flush();
    assert.equal(row.children[0].children[1].textContent, "Assigned");
    assert.equal(row.children[0].children[0].children[1].textContent, "ENC Production");
    assert.equal(reads, 2);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Save renders and resets accessible confirmation without changing draft gating", async () => {
  const dom = fakeDom();
  const saveResponse = deferred();
  const selection = deferred();
  let listReads = 0;
  let writes = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => {
        listReads++;
        return { items: [], total: 0, page: 0, pageSize: 25 };
      },
      get: async (id) => (id === "B" ? selection.promise : packageData(id)),
    },
    assignments: {
      load: async () => record(false),
      save: async (_id, draft) =>
        ++writes === 1 ? saveResponse.promise : record(draft.activeIds.includes("ENC")),
    },
    workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
  };
  let page;
  try {
    page = createAssignmentPage({ services, createMap: () => ({ view: null, destroy() {} }) });
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const save = dom.get("save");
    const icon = dom.get("save-icon");
    const status = dom.get("draft-status");
    const assertNeutral = () => {
      assert.equal(save.disabled, true);
      assert.equal(save.classList.contains("is-actionable"), false);
      assert.equal(save.classList.contains("is-saved"), false);
      assert.equal(save.title, "Save bindings");
      assert.equal(icon.getAttribute("icon"), "save");
      assert.equal(status.textContent, "");
    };
    assertNeutral();
    assert.match(page.element.innerHTML, /data-draft-status role="status"/);
    assert.match(page.element.innerHTML, /data-save-icon icon="save" scale="m" aria-hidden="true"/);
    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    const setAssigned = (active) => {
      checkbox.checked = active;
      checkbox.listeners.get("change")();
    };
    setAssigned(true);
    assert.equal(save.disabled, false);
    assert.equal(save.classList.contains("is-actionable"), true);
    assert.equal(status.textContent, "Unsaved changes");
    setAssigned(false);
    assertNeutral();

    setAssigned(true);
    save.click();
    assert.equal(save.disabled, true);
    assert.equal(save.title, "Saving bindings");
    assert.equal(icon.getAttribute("icon"), "save");
    saveResponse.resolve(record(true));
    await flush();
    const assertSaved = () => {
      assert.equal(save.disabled, true);
      assert.equal(save.classList.contains("is-actionable"), false);
      assert.equal(save.classList.contains("is-saved"), true);
      assert.equal(icon.getAttribute("icon"), "check");
      assert.equal(save.title, "Changes saved");
      assert.equal(save.getAttribute("aria-label"), "Changes saved");
      assert.equal(status.textContent, "Changes saved");
      assert.equal(status.classList.contains("visually-hidden"), true);
    };
    assertSaved();
    const readsAfterSave = listReads;
    dom.get("feature-retry").click();
    await flush();
    assert.equal(listReads, readsAfterSave + 1);
    assert.equal(await page.selectPackage("A"), true);
    assertSaved();

    setAssigned(false);
    assert.equal(save.disabled, false);
    assert.equal(icon.getAttribute("icon"), "save");
    assert.equal(status.textContent, "Unsaved changes");
    setAssigned(true);
    assertNeutral();

    setAssigned(false);
    save.click();
    await flush();
    assertSaved();
    page.deactivate();
    assertNeutral();
    assert.equal(page.getSelectedPackageShortId(), "A");

    setAssigned(true);
    save.click();
    await flush();
    assertSaved();
    const switching = page.selectPackage("B");
    await flush();
    assertNeutral();
    selection.reject(new Error("Package unavailable"));
    assert.equal(await switching, false);
    assertNeutral();
    assert.equal(page.getSelectedPackageShortId(), "A");
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("assignment map Retry uses the same MapView top-right stack as basemap and Zoom", async () => {
  const dom = fakeDom();
  const calls = [];
  let index = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: { search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }) },
    assignments: { load: async () => record(false) },
    workStreams: { list: async () => ({ items: [], total: 0 }) },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => {
        const id = ++index;
        return {
          view: {
            ui: {
              add: (node, options) => calls.push(["add", id, node, options]),
              remove: (node) => calls.push(["remove", id, node]),
            },
          },
          selectContext() {},
          destroy() {},
        };
      },
    });
    page.activate();
    const retry = dom.get("map-retry");
    assert.deepEqual(calls[0], ["add", 1, retry, { position: "top-right", index: 2 }]);
    retry.click();
    assert.deepEqual(calls[1], ["remove", 1, retry]);
    assert.deepEqual(calls[2], ["add", 2, retry, { position: "top-right", index: 2 }]);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Last refreshed timestamp reports only successful live Package list reads", async () => {
  const dom = fakeDom();
  let failNext = false;
  let searchCalls = 0;
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      async search() {
        searchCalls++;
        if (failNext) {
          failNext = false;
          throw new Error("Package list unavailable");
        }
        return { items: [], page: 0, pageSize: 25, total: 0 };
      },
    },
    assignments: {},
    workStreams: {},
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({ view: null, destroy() {} }),
      runtimeConfig: { sourceMode: "live" },
    });
    const refreshed = dom.get("feature-last-refreshed");
    assert.equal(refreshed.hidden, false);
    assert.equal(refreshed.textContent, "Last refreshed: —");
    await flush();
    assert.ok(Number.isFinite(Date.parse(refreshed.dateTime)));
    const firstTime = refreshed.dateTime;
    const expectedTime = new Intl.DateTimeFormat("en-GB", {
      hour: "2-digit",
      minute: "2-digit",
      hourCycle: "h23",
    }).format(new Date(firstTime));
    assert.equal(refreshed.textContent, `Last refreshed: ${expectedTime}`);
    assert.match(refreshed.textContent, /^Last refreshed: ([01][0-9]|2[0-3]):[0-5][0-9]$/);
    assert.ok(refreshed.title.includes(`at ${expectedTime} local time`));

    failNext = true;
    dom.get("feature-retry").click();
    await flush();
    assert.equal(searchCalls, 2);
    assert.match(dom.get("list-status").textContent, /Package list unavailable/);
    assert.equal(refreshed.dateTime, firstTime);
    assert.equal(refreshed.textContent, `Last refreshed: ${expectedTime}`);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Package rows show authoritative assignment and Pipeline names before any Package selection", async () => {
  const dom = fakeDom();
  const calls = [];
  const services = {
    source: "live",
    categories: async () => [],
    features: {
      search: async () => ({
        items: [
          { ...packageData("A"), status: "Assigned", pipelineIds: ["ENC", "Paper"] },
          { ...packageData("B"), status: "Not assigned", pipelineIds: [] },
        ],
        total: 2,
        page: 0,
        pageSize: 25,
      }),
      get: async (id) => packageData(id),
    },
    assignments: {
      load: async () => {
        calls.push("bindings");
        return record(false);
      },
    },
    workStreams: {
      list: async () => {
        calls.push("pipelines");
        return {
          items: [
            { id: "ENC", name: "ENC Production" },
            { id: "Paper", name: "Paper Charts" },
          ],
          total: 2,
        };
      },
    },
  };
  let page;
  try {
    page = createAssignmentPage({
      services,
      createMap: () => ({ view: null, destroy() {} }),
    });
    await flush();
    const rows = dom.get("features").children;
    assert.equal(rows.length, 2);
    assert.equal(rows[0].children[0].children[1].textContent, "Assigned");
    assert.equal(
      rows[0].children[0].children[0].children[1].textContent,
      "ENC Production, Paper Charts"
    );
    assert.equal(rows[1].children[0].children[1].textContent, "Not assigned");
    assert.equal(rows[1].children[0].children[0].children[1].textContent, "");
    assert.deepEqual(calls, ["pipelines"]);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Mock Feature assignment retains historical Work stream terminology", async () => {
  const dom = fakeDom();
  let page;
  try {
    page = createAssignmentPage({
      services: {
        source: "mock",
        features: {
          search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
        },
      },
      createMap: () => ({ destroy() {} }),
    });
    await flush();
    assert.equal(page.element.getAttribute("aria-label"), "Feature assignment prototype");
    assert.match(page.element.innerHTML, /aria-label="Work stream assignments"/);
    assert.match(page.element.innerHTML, />Retry Work streams<\/button>/);
    assert.match(page.element.innerHTML, />Assigned Work stream<\/span>/);
    assert.doesNotMatch(page.element.innerHTML, /\b(?:Workstreams?|Process(?:es)?)\b/);
    assert.equal(
      dom.get("work-stream-panel").getAttribute("aria-label"),
      "Work stream assignments"
    );
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Creator invalidation refreshes a retained assignment page once and retries failures", async () => {
  const dom = fakeDom();
  const queries = [];
  const firstRefresh = deferred();
  let revision = 0;
  let page;
  try {
    page = createAssignmentPage({
      services: {
        source: "live",
        categories: async () => [],
        features: {
          async search(query) {
            queries.push(query);
            if (queries.length === 3) return firstRefresh.promise;
            return { items: [], page: query.page, total: 50, pageSize: 25 };
          },
        },
      },
      createMap: () => ({ view: null, destroy() {} }),
      getPackageListRevision: () => revision,
    });
    await flush();
    page.activate();
    dom.get("feature-next").click();
    await flush();
    assert.equal(queries.at(-1).page, 1);
    page.deactivate();
    revision++;
    page.activate();
    page.activate();
    assert.equal(queries.length, 3);
    assert.equal(queries[2].page, 1);
    firstRefresh.reject(new Error("Catalogue temporarily unavailable"));
    await flush();
    page.deactivate();
    page.activate();
    await flush();
    assert.equal(queries.length, 4);
    assert.equal(queries[3].page, 1);
    page.deactivate();
    page.activate();
    assert.equal(queries.length, 4);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Typing invalidates an ignored abort during debounce and leaving retires a pending list read", async () => {
  const dom = fakeDom();
  const calls = [];
  let page;
  const waitForDebounce = () => new Promise((resolve) => setTimeout(resolve, 210));
  try {
    page = createAssignmentPage({
      services: {
        source: "live",
        categories: async () => [],
        features: {
          search(query) {
            const response = deferred();
            calls.push({ query, response });
            return response.promise;
          },
        },
      },
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
    });
    page.activate();
    const search = dom.get("search");
    const result = (id) => ({ items: [packageData(id)], total: 1, page: 0, pageSize: 25 });
    assert.equal(calls.length, 1);
    search.value = "new";
    search.listeners.get("input")();
    assert.equal(calls[0].query.signal.aborted, true);
    calls[0].response.resolve(result("obsolete"));
    await flush();
    assert.equal(calls.length, 1);
    assert.deepEqual(dom.get("features").children, []);
    assert.match(dom.get("list-status").textContent, /Loading/);
    assert.equal(dom.get("feature-last-refreshed").textContent, "Last refreshed: —");
    await waitForDebounce();
    assert.equal(calls.length, 2);
    assert.equal(calls[1].query.search, "new");
    page.deactivate();
    assert.equal(calls[1].query.signal.aborted, true);
    calls[1].response.reject(new Error("Obsolete error"));
    await flush();
    assert.match(dom.get("list-status").textContent, /Loading/);
    page.activate();
    page.activate();
    assert.equal(calls.length, 3);
    calls[2].response.resolve(result("newest"));
    await flush();
    assert.equal(dom.get("features").children[0].dataset.featureId, "newest");
    search.value = "after exit";
    search.listeners.get("input")();
    page.destroy();
    page = null;
    await waitForDebounce();
    assert.equal(calls.length, 3);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Empty and out-of-range search states are distinct and Previous makes one bounded read", async () => {
  const dom = fakeDom();
  const calls = [];
  let page;
  try {
    page = createAssignmentPage({
      services: {
        source: "live",
        categories: async () => [],
        features: {
          async search(query) {
            calls.push(query);
            if (query.search === "zero") return { page: 0, pageSize: 25, items: [], total: 0 };
            if (query.search === "unsupported")
              throw new Error("Package search requires an updated API.");
            const items = query.search && query.page === 0 ? [packageData("one")] : [];
            const total = query.search ? (query.page > 0 ? 1 : 26) : 0;
            return { page: query.page, pageSize: 25, items, total };
          },
        },
      },
      createMap: () => ({ view: null, destroy() {} }),
    });
    const search = async (term) => {
      dom.get("search").value = term;
      dom.get("search").listeners.get("input")();
      dom.get("filter-form").listeners.get("submit")({ preventDefault() {} });
      await flush();
    };
    await flush();
    assert.equal(dom.get("list-status").textContent, "No Packages are available.");
    await search("zero");
    assert.match(dom.get("list-status").textContent, /No Packages match/);
    await search("range");
    dom.get("feature-next").click();
    await flush();
    assert.match(dom.get("list-status").textContent, /This page is empty. Use Previous/);
    assert.equal(dom.get("feature-prev").disabled, false);
    assert.equal(calls.length, 4);
    dom.get("feature-prev").click();
    await flush();
    assert.equal(calls.length, 5);
    assert.equal(calls.at(-1).page, 0);
    await search("unsupported");
    assert.deepEqual(dom.get("features").children, []);
    assert.match(dom.get("list-status").textContent, /requires an updated API/);
    assert.equal(calls.length, 6);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Assignment History is lazy and canonical across categories, supports paging and cancels retired reads", async () => {
  const dom = fakeDom();
  const detailReads = [];
  const historyReads = [];
  const profileReads = [];
  const failedSelection = deferred();
  let listReads = 0;
  let bindingReads = 0;
  let page;
  const event = (id, actor = "System") => ({
    id,
    actor,
    eventType: "packageCreated",
    occurredAtUtc: "2026-12-01T10:00:00Z",
    severity: null,
  });
  const result = (items = [], nextBefore = null) => ({ items, nextBefore });
  try {
    page = createAssignmentPage({
      services: {
        source: "live",
        categories: async () => [],
        features: {
          async search() {
            listReads++;
            return { items: [], total: 0, page: 0, pageSize: 25 };
          },
          async get(id) {
            detailReads.push(id);
            if (id === "failed") return failedSelection.promise;
            return {
              ...packageData(id),
              shortId: "Same visible ID",
              category: id === "canonical-a" ? "NM" : "GeneralSubmission",
              assignmentStatus: id === "canonical-a" ? "discarded" : "notAssigned",
            };
          },
        },
        assignments: {
          load: async () => {
            bindingReads++;
            return record(false);
          },
        },
        workStreams: { list: async () => ({ items: [], total: 0 }) },
        readPackageHistory(id, options) {
          const response = deferred();
          historyReads.push({ id, ...options, response });
          return response.promise;
        },
        readPackageHistoryProfile(id, eventId, options) {
          const response = deferred();
          profileReads.push({ id, eventId, ...options, response });
          return response.promise;
        },
      },
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
    });
    const list = dom.get("information-tabs");
    const panel = dom.get("package-history");
    const [detailsTab, historyTab] = list.children;
    assert.equal(list.hidden, true);
    assert.equal(await page.selectPackage("canonical-a"), true);
    await flush();
    assert.equal(historyReads.length, 0);
    assert.deepEqual(
      list.children.map(({ textContent }) => textContent),
      ["Details", "History"]
    );
    assert.equal(list.getAttribute("role"), "tablist");
    assert.equal(detailsTab.getAttribute("aria-selected"), "true");
    assert.equal(historyTab.getAttribute("aria-controls"), panel.id);
    assert.equal(panel.getAttribute("aria-labelledby"), historyTab.id);
    assert.equal(panel.getAttribute("role"), "tabpanel");

    detailsTab.listeners.get("keydown")({ key: "End", preventDefault() {} });
    assert.equal(document.activeElement, historyTab);
    assert.equal(historyReads.length, 0);
    historyTab.click();
    historyTab.click();
    assert.equal(historyReads.length, 1);
    assert.equal(historyReads[0].id, "canonical-a");
    assert.equal(dom.get("information").hidden, true);
    assert.equal(historyTab.getAttribute("aria-selected"), "true");
    const historyContent = panel.children[1];
    const [header, status, events, continuation] = historyContent.children;
    assert.equal(header.children.length, 1);
    assert.match(status.textContent, /Loading Package history/);

    historyReads[0].response.resolve(
      result(
        [
          {
            ...event("event-status", "GST\\author"),
            eventType: "jobStatusChanged",
            pipelineId: "enc",
            pipelineName: "ENC",
            jobStatusChange: {
              workspaceId: "d06434d5-2159-42d2-b9d2-70fe47537c45",
              assignmentRoundId: "00000000-0000-4000-8000-000000000002",
              workspaceName: "Eastern Denmark",
              before: "open",
              after: "noUpdate",
            },
          },
          {
            ...event("event-a", "GST\\author"),
            eventType: "metadataUpdated",
            editOperationId: "edit",
            changes: [
              {
                field: "metaData.title",
                previousValueAvailable: false,
                before: null,
                after: "<b>  A </b>",
              },
            ],
          },
          {
            ...event("event-b", "GST\\author"),
            eventType: "severityUpdated",
            editOperationId: "edit",
            severity: "18446744073709551615",
            changes: [
              {
                field: "severity",
                previousValueAvailable: true,
                before: null,
                after: "18446744073709551615",
              },
            ],
          },
          {
            ...event("event-description", "GST\\author"),
            eventType: "descriptionsUpdated",
            editOperationId: "edit",
            descriptionChange: {
              previousValueAvailable: true,
              before: null,
              after: [
                { language: "", description: " <b>First</b>\r\n" },
                { language: null, description: "<img src=x onerror=alert(1)>\t" },
              ],
            },
          },
        ],
        "cursor-a"
      )
    );
    await flush();
    assert.equal(profileReads.length, 1);
    profileReads[0].response.reject(new Error("Optional directory unavailable"));
    await flush();
    assert.equal(events.hidden, false);
    const historyText = nodeText(events);
    assert.match(historyText, /Metadata updated/);
    assert.match(historyText, /Compilation: Open → No update/);
    assert.match(historyText, /Process: ENC · Workspace: Eastern Denmark/);
    assert.doesNotMatch(historyText, /00000000-0000-4000-8000-000000000002/);
    assert.match(historyText, /Before: Unavailable/);
    assert.match(historyText, /Before: Unspecified/);
    assert.match(historyText, /After: Not prioritized \(18446744073709551615\)/);
    assert.match(historyText, /Part of the same edit operation/);
    assert.match(historyText, /<b> {2}A <\/b>/);
    assert.match(historyText, /Descriptions updated/);
    assert.match(historyText, /Before: No descriptions recorded/);
    assert.match(historyText, /After \(2 entries\)/);
    const [stored] = descendants(events, "DETAILS");
    assert.equal(descendants(stored, "PRE").length, 0);
    stored.open = true;
    stored.listeners.get("toggle")();
    assert.deepEqual(
      descendants(stored, "PRE").map(({ textContent }) => textContent),
      [" <b>First</b>\r\n", "<img src=x onerror=alert(1)>\t"]
    );
    assert.equal(descendants(stored, "IMG").length, 0);
    assert.match(nodeText(stored), /Empty language/);
    assert.match(nodeText(stored), /No language/);
    assert.equal(historyReads.length, 1);
    assert.equal(status.textContent, "");
    continuation.click();
    assert.equal(historyReads[1].before, "cursor-a");
    historyReads[1].response.reject(new Error("History read failed"));
    await flush();
    assert.equal(continuation.textContent, "Retry");
    continuation.click();
    assert.equal(historyReads[2].before, "cursor-a");
    const failed = page.selectPackage("failed");
    await flush();
    assert.equal(historyReads[2].signal.aborted, true);
    assert.deepEqual(panel.children, []);
    failedSelection.reject(new Error("Package unavailable"));
    assert.equal(await failed, false);
    assert.equal(detailsTab.getAttribute("aria-selected"), "true");
    assert.equal(page.getSelectedPackageShortId("canonical-a"), "Same visible ID");

    assert.equal(await page.selectPackage("canonical-b"), true);
    historyTab.click();
    assert.equal(historyReads.length, 4);
    assert.equal(historyReads[3].id, "canonical-b");
    historyReads[2].response.resolve(result([event("obsolete")]));
    historyReads[3].response.resolve(result([event("event-b", "GST\\author")]));
    await flush();
    assert.equal(profileReads.length, 2);
    assert.equal(profileReads[1].id, "canonical-b");
    header.children[0].click();
    assert.equal(historyReads.length, 4, "a retired view cannot fetch for another Package");
    detailsTab.click();
    assert.equal(profileReads[1].signal.aborted, true);
    profileReads[1].response.resolve({ displayName: "Obsolete name" });
    await flush();
    assert.deepEqual(panel.children, []);
    historyTab.click();
    assert.equal(historyReads.length, 5);
    page.deactivate();
    assert.equal(historyReads[4].signal.aborted, true);
    historyReads[4].response.resolve(result([event("after-leave")]));
    await flush();
    assert.deepEqual(panel.children, []);
    assert.equal(list.hidden, true);
    page.activate();
    assert.equal(detailsTab.getAttribute("aria-selected"), "true");
    assert.equal(historyReads.length, 5);
    assert.equal(listReads, 1);
    assert.equal(bindingReads, 3);
    assert.deepEqual(detailReads, ["canonical-a", "failed", "canonical-b"]);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Cancel keeps the dirty Package and its History; confirmed Save marks History for explicit refresh", async () => {
  const dom = fakeDom();
  let historyReads = 0;
  let listReads = 0;
  let saves = 0;
  const mapContexts = [];
  let page;
  try {
    page = createAssignmentPage({
      services: {
        source: "live",
        categories: async () => [],
        features: {
          async search() {
            listReads++;
            return { items: [], total: 0, page: 0, pageSize: 25 };
          },
          get: async (id) => packageData(id),
        },
        assignments: {
          load: async () => record(false),
          async save() {
            saves++;
            return record(true);
          },
        },
        workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
        async readPackageHistory() {
          historyReads++;
          return { items: [], nextBefore: null };
        },
      },
      createMap: () => ({
        view: null,
        selectContext: (feature) => mapContexts.push(feature?.id),
        destroy() {},
      }),
    });
    page.activate();
    await page.selectPackage("A");
    await flush();
    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    checkbox.checked = true;
    checkbox.listeners.get("change")();
    const beforeTabs = mapContexts.length;
    const [detailsTab, historyTab] = dom.get("information-tabs").children;
    historyTab.click();
    await flush();
    assert.equal(historyReads, 1);
    assert.equal(page.hasUnsavedDraft(), true);
    assert.equal(mapContexts.length, beforeTabs);
    const cancelled = page.selectPackage("B");
    const dialog = page.element.children.find(({ tagName }) => tagName === "DIALOG");
    assert.equal(dialog.open, true);
    dialog.returnValue = "cancel";
    dialog.close();
    assert.equal(await cancelled, false);
    assert.equal(page.getSelectedPackageShortId(), "A");
    assert.equal(historyTab.getAttribute("aria-selected"), "true");
    assert.equal(historyReads, 1);
    assert.equal(page.hasUnsavedDraft(), true);

    dom.get("save").click();
    await flush();
    assert.equal(saves, 1);
    assert.equal(listReads, 2);
    assert.equal(historyReads, 1);
    const [notice, content] = dom.get("package-history").children;
    assert.match(notice.textContent, /History may have changed/);
    content.children[0].children[0].click();
    await flush();
    assert.equal(historyReads, 2);
    assert.equal(notice.textContent, "");
    detailsTab.click();
    assert.equal(historyReads, 2);
    assert.equal(dom.get("information").hidden, false);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

function nodeText(node) {
  return [node.textContent ?? node.label ?? "", ...(node.children ?? []).map(nodeText)].join(" ");
}

function descendants(node, tagName) {
  return (node.children ?? []).flatMap((child) => [
    ...(child.tagName === tagName ? [child] : []),
    ...descendants(child, tagName),
  ]);
}

test("A confirmed Title edit keeps selection and draft across stale and empty server pages", async (t) => {
  const dom = fakeDom();
  window.confirm = () => false;
  const calls = [];
  const maps = [];
  const field = "metaData.title";
  const makePackage = (title, modified = false) => ({
    ...packageData("canonical-a"),
    title,
    shortId: "GS-042",
    category: "GeneralSubmission",
    type: "GeneralSubmission",
    severity: "9007199254740993",
    lastUpdatedUtc: "2026-12-01T10:00:00.1234567Z",
    metadataValues: { title },
    editContext: {
      editRevision: (modified ? "b" : "a").repeat(64),
      editableFields: [field],
      current: { [field]: title, severity: "9007199254740993" },
      original: null,
      readOnlyReason: null,
      modifiedFields: modified ? [field] : [],
    },
  });
  const original = makePackage("Harbour");
  const receipt = makePackage("Island", true);
  let mode = "lagging";
  const editor = createPackageEditorServices(
    {
      async packageEditContext(id) {
        calls.push(["detail", id]);
        return mode === "lagging" ? original : receipt;
      },
      async savePackageEdit(item, changes) {
        calls.push(["patch", item.id, changes]);
        return receipt;
      },
    },
    (_stage, operation, signal) => operation({ signal })
  );
  let page;
  try {
    page = createAssignmentPage({
      services: {
        editor,
        source: "live",
        categories: async () => [],
        features: {
          get: editor.read,
          async search(query) {
            calls.push(["list", query.search, query.page]);
            return {
              items: mode === "lagging" ? [original] : [],
              page: query.page,
              pageSize: 25,
              total: mode === "lagging" ? 1 : 0,
            };
          },
        },
        workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
        assignments: {
          async load(id) {
            calls.push(["bindings", id]);
            return record(false);
          },
          async save(id, draft) {
            calls.push(["binding-save", id, [...draft.activeIds]]);
            return record(true);
          },
        },
        readPackageHistory: async (id) => {
          calls.push(["history", id]);
          return { items: [], nextBefore: null };
        },
      },
      createMap: () => ({
        view: null,
        selectContext: (feature) => maps.push(feature?.id),
        destroy() {},
      }),
    });
    page.activate();
    assert.equal(await page.selectPackage("canonical-a"), true);
    await flush();
    const [detailsTab, originalTab, historyTab] = dom.get("information-tabs").children;
    assert.equal(originalTab.hidden, true);
    assert.equal(detailsTab.getAttribute("aria-selected"), "true");
    const check = dom.get("work-streams").children[0].children[0].children[0].children[0];
    check.checked = true;
    check.listeners.get("change")({ target: check });
    assert.equal(page.hasUnsavedDraft(), true);
    dom.get("search").value = "Harbour";
    dom.get("filter-form").listeners.get("submit")({ preventDefault() {} });
    await flush();
    historyTab.click();
    await flush();
    const before = calls.length;
    dom.get("package-editor-actions").children[1].click();
    await flush();
    const dialog = page.element.children.find((child) =>
      child.className?.includes("dc-package-editor")
    );
    assert.ok(dialog.open);
    const mapsBefore = maps.length;
    const form = dialog.children[2];
    const [input] = descendants(form, "INPUT");
    input.value = "Island";
    input.listeners.get("input")();
    dialog.listeners.get("cancel")({ preventDefault() {} });
    assert.equal(dialog.open, true, "Cancel without explicit discard retains the draft");
    assert.equal(await page.allowLeave(), false);
    const submit = () => form.listeners.get("submit")({ preventDefault() {} });
    submit();
    submit();
    await flush();
    assert.equal(dialog.open, false);
    assert.deepEqual(calls.slice(before), [
      ["detail", "canonical-a"],
      ["patch", "canonical-a", { [field]: "Island" }],
      ["history", "canonical-a"],
      ["list", "Harbour", 0],
    ]);
    assert.equal(maps.length, mapsBefore);
    assert.equal(page.hasUnsavedDraft(), true);
    assert.match(nodeText(dom.get("information")), /Island/);
    assert.equal(historyTab.getAttribute("aria-selected"), "true");
    assert.equal(originalTab.hidden, false);
    assert.equal(dom.get("package-editor-actions").children[0].textContent, "Modified");
    assert.match(nodeText(page.element), /Metadata or Severity differs from the original/);

    mode = "caught-up";
    dom.get("feature-retry").click();
    await flush();
    assert.equal(dom.get("features").children.length, 0);
    assert.match(dom.get("list-status").textContent, /No Packages match/);
    assert.match(dom.get("selection-status").textContent, /not on this results page/);
    assert.equal(page.getSelectedPackageShortId("canonical-a"), "GS-042");
    assert.equal(page.hasUnsavedDraft(), true);
    const leave = page.selectPackage("another");
    const guard = page.element.children.find(
      (child) => child.className === "dc-assignment-dialog" && child.open
    );
    guard.returnValue = "cancel";
    guard.close();
    assert.equal(await leave, false);
    dom.get("save").click();
    await flush();
    assert.equal(page.hasUnsavedDraft(), false);
    assert.ok(
      calls.some(
        ([kind, id, active]) =>
          kind === "binding-save" && id === "canonical-a" && active.includes("ENC")
      )
    );
    t.diagnostic(
      "Save: 1 open GET, 1 PATCH, 1 mounted History read, 1 list refresh, 0 geometry or binding reads; the next empty page requires 0 detail reads."
    );
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Original follows authoritative comparison and returns focus to Details when it disappears", async () => {
  const dom = fakeDom();
  let selectedMetadata = [];
  let historyReads = 0;
  let editorReads = 0;
  const feature = (id, modifiedFields = selectedMetadata) => ({
    ...packageData(id),
    category: "ENC",
    severity: "9007199254740993",
    editContext: {
      editRevision: "a".repeat(64),
      editableFields: ["metaData.title", "severity"],
      current: { "metaData.title": `Package ${id}`, severity: "9007199254740993" },
      original: null,
      readOnlyReason: null,
      modifiedFields,
    },
  });
  const result = () => ({ items: [], total: 0, page: 0, pageSize: 25 });
  const page = createAssignmentPage({
    services: {
      source: "live",
      categories: async () => [],
      features: { get: async (id) => feature(id), search: async () => result() },
      editor: {
        async read(id) {
          editorReads++;
          return feature(id);
        },
        async reconcilePage(list, { selected } = {}) {
          return { result: list, current: selected ? feature(selected.id) : null };
        },
      },
      assignments: { load: async () => record(false) },
      workStreams: { list: async () => ({ items: [], total: 0 }) },
      async readPackageHistory() {
        historyReads++;
        return { items: [], nextBefore: null };
      },
    },
    createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
  });
  try {
    page.activate();
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    const [details, original, history] = dom.get("information-tabs").children;
    const panel = dom.get("package-original");
    const [indicator] = dom.get("package-editor-actions").children;
    assert.deepEqual([details.hidden, original.hidden, history.hidden], [false, true, false]);
    assert.equal(original.tabIndex, -1);
    assert.equal(indicator.hidden, true);

    selectedMetadata = ["severity"];
    dom.get("feature-retry").click();
    await flush();
    assert.equal(original.hidden, false);
    assert.equal(indicator.textContent, "Modified");
    assert.equal(indicator.getAttribute("aria-describedby"), "assignment-package-modified-hint");
    original.click();
    assert.equal(original.getAttribute("aria-selected"), "true");
    assert.equal(panel.hidden, false);
    assert.match(nodeText(panel), /Metadata and Severity comparison/);
    assert.equal(historyReads, 0);
    panel.focus();

    selectedMetadata = [];
    dom.get("feature-retry").click();
    await flush();
    assert.equal(details.getAttribute("aria-selected"), "true");
    assert.equal(document.activeElement, details);
    assert.equal(original.hidden, true);
    assert.equal(panel.hidden, true);
    assert.equal(indicator.hidden, true);
    assert.equal(historyReads, 0);

    history.click();
    await flush();
    assert.equal(historyReads, 1);
    selectedMetadata = ["metaData.title"];
    dom.get("feature-retry").click();
    await flush();
    assert.equal(original.hidden, false);
    assert.equal(history.getAttribute("aria-selected"), "true");
    selectedMetadata = null;
    dom.get("feature-retry").click();
    await flush();
    assert.equal(original.hidden, true);
    assert.equal(indicator.textContent, "Comparison unavailable");
    assert.equal(history.getAttribute("aria-selected"), "true");
    assert.equal(historyReads, 1);
    assert.equal(editorReads, 0);
  } finally {
    page.destroy();
    dom.restore();
  }
});

test("The header pencil explains read-only eligibility while the modal keeps protected context out of PATCH", async () => {
  const dom = fakeDom();
  let detailReads = 0;
  const writes = [];
  const field = "metaData.title";
  const item = (id) => {
    const readOnly = id === "discarded";
    return {
      ...packageData(id),
      shortId: "NM-014",
      category: "NoticeToMariners",
      title: "Havneindsejling",
      severity: "9007199254740993",
      details: "Færdselsbegrænsning i inderhavnen",
      nauticalCharts: "DK 104 / INT 1404",
      editContext:
        id === "unavailable"
          ? null
          : {
              editRevision: "a".repeat(64),
              editableFields: readOnly ? [] : [field, "severity"],
              current: {
                [field]: "Havneindsejling",
                "metaData.type": " Efterretning ",
                "metaData.source": "Søfartsstyrelsen",
                "metaData.refId": "2026-014",
                severity: "9007199254740993",
              },
              source: { fileName: "NM-014.xml", absoluteUri: "database://private-origin" },
              readOnlyReason: readOnly ? "discarded" : null,
              modifiedFields: [],
            },
    };
  };
  const page = createAssignmentPage({
    services: {
      source: "live",
      categories: async () => [],
      features: {
        get: async (id) => item(id),
        search: async () => ({ items: [], total: 0, page: 0, pageSize: 25 }),
      },
      editor: {
        async read(id) {
          detailReads++;
          return item(id);
        },
        async save(base, changes) {
          writes.push(changes);
          return {
            ...base,
            title: changes[field],
            editContext: {
              ...base.editContext,
              current: { ...base.editContext.current, ...changes },
              modifiedFields: Object.keys(changes),
            },
          };
        },
        async reconcilePage(result) {
          return { result };
        },
        isGuarded: () => false,
        confirm() {},
      },
      assignments: { load: async () => record(false) },
      workStreams: { list: async () => ({ items: [], total: 0 }) },
    },
    createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
  });
  try {
    page.activate();
    const [, edit] = dom.get("package-editor-actions").children;
    const editTooltip = page.element.children.find(
      ({ referenceElement }) => referenceElement === edit
    );
    assert.equal(edit.getAttribute("aria-label"), "Edit package");
    assert.equal(edit.children[0].getAttribute("icon"), "pencil");
    assert.equal(edit.children[0].getAttribute("aria-hidden"), "true");

    assert.equal(await page.selectPackage("discarded"), true);
    assert.equal(dom.get("package-header").hidden, false);
    assert.equal(dom.get("package-name").textContent, "NM-014");
    assert.equal(edit.getAttribute("aria-disabled"), "true");
    assert.equal(edit.getAttribute("aria-describedby"), "assignment-package-edit-hint");
    assert.match(nodeText(editTooltip), /discarded/);
    edit.focus();
    edit.click();
    assert.equal(document.activeElement, edit);
    assert.equal(detailReads, 0);

    assert.equal(await page.selectPackage("unavailable"), true);
    assert.equal(edit.getAttribute("aria-disabled"), "true");
    edit.click();
    assert.equal(detailReads, 0);

    assert.equal(await page.selectPackage("editable"), true);
    assert.equal(edit.getAttribute("aria-disabled"), "false");
    assert.equal(editTooltip.children[0].textContent, "Edit package");
    edit.click();
    await flush();
    const dialog = page.element.children.find((child) =>
      child.className?.includes("dc-package-editor")
    );
    assert.ok(dialog.open);
    assert.equal(document.activeElement.id, "dc-package-editor-title");
    const form = dialog.children[2];
    assert.deepEqual(descendants(form, "H3"), []);
    assert.deepEqual(
      descendants(form, "DT")
        .map(({ textContent }) => textContent)
        .slice(0, 4),
      ["Title", "Category", "Severity", "Details"]
    );
    assert.equal(
      descendants(form, "DT").find((node) => node.textContent === "Details").className,
      "dc-package-editor__description-heading"
    );
    assert.equal(
      descendants(form, "DD").some(
        (node) => node.className === "dc-package-editor__description-wide"
      ),
      true
    );
    const visibleContext = nodeText(form);
    for (const value of [
      "NoticeToMariners",
      "Færdselsbegrænsning i inderhavnen",
      "DK 104 / INT 1404",
      " Efterretning ",
      "Søfartsstyrelsen",
      "2026-014",
      "NM-014.xml",
    ])
      assert.ok(visibleContext.includes(value), value);
    assert.doesNotMatch(visibleContext, /private-origin/);
    const [titleInput, severityInput] = descendants(form, "INPUT");
    assert.equal(descendants(form, "INPUT").length, 2);
    assert.equal(severityInput.value, "9007199254740993");
    titleInput.value = "Ny havneindsejling";
    titleInput.listeners.get("input")();
    severityInput.value = "18446744073709551614";
    severityInput.listeners.get("input")();
    form.listeners.get("submit")({ preventDefault() {} });
    await flush();
    assert.deepEqual(writes, [{ [field]: "Ny havneindsejling", severity: "18446744073709551614" }]);
    assert.equal(detailReads, 1);
  } finally {
    page.destroy();
    dom.restore();
  }
});

test("Edit entry uses a confirmed Discard or Reopen while the dialog still verifies fresh eligibility", () => {
  const active = {
    editContext: {
      editRevision: "a".repeat(64),
      readOnlyReason: null,
      editableFields: ["severity"],
    },
  };
  const discarded = {
    assignmentStatus: "discarded",
    editContext: { readOnlyReason: "discarded", editableFields: [] },
  };
  assert.match(
    packageEditDisabledReason({ feature: active, record: { assignmentStatus: "discarded" } }),
    /discarded/
  );
  assert.equal(
    packageEditDisabledReason({ feature: discarded, record: { assignmentStatus: "notAssigned" } }),
    ""
  );
  assert.match(
    packageEditDisabledReason({
      feature: { ...discarded, assignmentStatus: "notAssigned" },
      record: { assignmentStatus: "notAssigned" },
    }),
    /discarded/
  );
  assert.match(
    packageEditDisabledReason({
      feature: discarded,
      record: { assignmentStatus: "notAssigned" },
      pendingDecision: {},
    }),
    /Resolve pending/
  );
});

test("A description-only Save updates Details and Original without additional selection or map reads", async (t) => {
  const dom = fakeDom();
  const calls = [];
  const maps = [];
  const item = (entries, modified) => ({
    ...packageData("canonical-a"),
    title: "Harbour",
    shortId: "GS-042",
    category: "GeneralSubmission",
    type: "GeneralSubmission",
    details: entries?.[0]?.description ?? null,
    editContext: {
      contractVersion: 2,
      comparisonScope: "metadataSeverityAndDescriptions",
      editRevision: (modified ? "b" : "a").repeat(64),
      editableFields: ["metaData.title", "descriptions"],
      current: { "metaData.title": "Harbour" },
      currentDescriptions: entries,
      original: {
        values: { "metaData.title": "Harbour" },
        severityAvailable: false,
        createdAtUtc: "2026-12-01T10:00:00Z",
        source: { fileName: "Original.zip" },
        descriptions: null,
      },
      readOnlyReason: null,
      modifiedFields: modified ? ["descriptions"] : [],
    },
  });
  const original = item(null, false);
  const added = [{ language: "da", description: "  &lt;b&gt;&amp;&lt;/b&gt;\n" }];
  const receipt = item(added, true);
  let current = original;
  const editor = createPackageEditorServices(
    {
      async packageEditContext(id) {
        calls.push(["detail", id]);
        return current;
      },
      async savePackageEdit(base, changes) {
        calls.push(["patch", base.id, changes]);
        current = Object.hasOwn(changes.descriptions[0] ?? {}, "text") ? receipt : item([], false);
        return current;
      },
    },
    (_stage, operation, signal) => operation({ signal })
  );
  const page = createAssignmentPage({
    services: {
      source: "live",
      categories: async () => [],
      editor,
      features: {
        get: editor.read,
        async search() {
          calls.push(["list"]);
          return { items: [original], page: 0, pageSize: 25, total: 1 };
        },
      },
      readPackageHistory: async (id) => {
        calls.push(["history", id]);
        return { items: [], nextBefore: null };
      },
      assignments: {
        async load(id) {
          calls.push(["bindings", id]);
          return record(false);
        },
      },
      workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
    },
    createMap: () => ({
      view: null,
      selectContext: (feature) => maps.push(feature?.id),
      destroy() {},
    }),
  });
  try {
    page.activate();
    assert.equal(await page.selectPackage("canonical-a"), true);
    await flush();
    assert.equal(calls.filter(([kind]) => kind === "history").length, 0);
    const [detailsTab, originalTab, historyTab] = dom.get("information-tabs").children;
    assert.equal(originalTab.hidden, true);
    historyTab.click();
    await flush();

    const [, edit] = dom.get("package-editor-actions").children;
    const dialog = page.element.children.find(({ className }) =>
      className?.includes("dc-package-editor")
    );
    const form = dialog.children[2];
    const button = (label) =>
      descendants(form, "BUTTON").find(({ textContent }) => textContent === label);
    const submit = () => form.listeners.get("submit")({ preventDefault() {} });
    const mapCount = maps.length;
    const before = calls.length;
    edit.click();
    await flush();
    assert.equal(dialog.open, true);
    assert.equal(button("Save changes").disabled, true);
    const title = descendants(form, "INPUT").find(
      (input) => input.getAttribute("aria-label") === "Title"
    );
    title.value = "";
    title.listeners.get("input")();
    assert.equal(button("Save changes").disabled, false);
    title.value = "Harbour";
    title.listeners.get("input")();
    assert.equal(button("Save changes").disabled, true);
    button("Add description").click();
    const [text] = descendants(form, "TEXTAREA");
    const language = descendants(form, "INPUT").find(
      (input) => input.getAttribute("aria-label") === "Language for description 1"
    );
    assert.equal(document.activeElement, text);
    text.value = "  <b>&</b>\n";
    text.listeners.get("input")();
    language.value = "da";
    language.listeners.get("input")();
    assert.deepEqual(descendants(form, "TEXTAREA"), [text]);
    assert.equal(document.activeElement, text);
    assert.equal(button("Save changes").disabled, false);
    assert.deepEqual(calls.slice(before), [["detail", "canonical-a"]]);
    submit();
    await flush();
    assert.equal(dialog.open, false);
    assert.deepEqual(calls.slice(before), [
      ["detail", "canonical-a"],
      ["patch", "canonical-a", { descriptions: [{ language: "da", text: "  <b>&</b>\n" }] }],
      ["history", "canonical-a"],
      ["list"],
    ]);
    assert.equal(maps.length, mapCount);
    assert.equal(originalTab.hidden, false);
    assert.match(nodeText(dom.get("information")), /&lt;b&gt;&amp;/);
    assert.equal(dom.get("package-editor-actions").children[0].textContent, "Modified");
    const callsBeforeOriginal = calls.length;
    originalTab.click();
    const panel = dom.get("package-original");
    assert.match(nodeText(panel), /Metadata, Severity and descriptions comparison/);
    assert.match(nodeText(panel), /Original stored descriptions: No descriptions recorded/);
    const [evidence] = descendants(panel, "DETAILS");
    evidence.open = true;
    evidence.listeners.get("toggle")();
    assert.equal(descendants(evidence, "PRE")[0].textContent, added[0].description);
    assert.equal(calls.length, callsBeforeOriginal);
    edit.click();
    await flush();
    const existingLanguage = descendants(form, "INPUT").find(
      (input) => input.getAttribute("aria-label") === "Language for description 1"
    );
    existingLanguage.value = "";
    existingLanguage.listeners.get("input")();
    assert.equal(button("Save changes").disabled, false);
    existingLanguage.value = "da";
    existingLanguage.listeners.get("input")();
    assert.equal(button("Save changes").disabled, true);
    const [existingText] = descendants(form, "TEXTAREA");
    const initialText = existingText.value;
    existingText.value = "Direct edit";
    existingText.listeners.get("input")();
    assert.equal(button("Save changes").disabled, false);
    existingText.value = initialText;
    existingText.listeners.get("input")();
    assert.equal(button("Save changes").disabled, true);
    button("Restore original descriptions").click();
    assert.match(nodeText(form), /No descriptions/);
    button("Undo restore").click();
    assert.equal(button("Save changes").disabled, true);
    button("Restore original descriptions").click();
    panel.focus();
    submit();
    await flush();
    assert.deepEqual(calls.slice(callsBeforeOriginal), [
      ["detail", "canonical-a"],
      ["patch", "canonical-a", { descriptions: [] }],
      ["list"],
    ]);
    assert.equal(detailsTab.getAttribute("aria-selected"), "true");
    assert.equal(originalTab.hidden, true);
  } finally {
    page.destroy();
    dom.restore();
  }
  t.diagnostic(
    "Description-only Save: 1 open GET, 1 PATCH, 1 mounted History read, 1 list refresh, 0 binding, geometry or selected detail reads. Original: 0 requests."
  );
});

test("Direct description controls preserve raw HTML, undo edits, and keep list actions accessible", () => {
  const markup = "<p>A &amp; B</p><p>Second line</p>";
  const original = [
    { language: "en", description: markup },
    { language: null, description: "Plain text" },
  ];
  const dom = fakeDom(
    new Map([
      [markup, "A & B\nSecond line"],
      ["Plain text", "Plain text"],
    ])
  );
  try {
    let draft;
    const { element } = createDescriptionDraftControls(
      {
        currentDescriptions: original,
        original: { descriptions: original },
        modifiedFields: [],
      },
      undefined,
      (value) => {
        draft = value;
      }
    );
    const [first, second] = descendants(element, "TEXTAREA");
    const [language] = descendants(element, "INPUT");
    const warning = descendants(element, "P").find(
      (node) => node.className === "dc-description-draft__warning"
    );
    const button = (label) =>
      descendants(element, "BUTTON").find(
        (node) => node.textContent === label || node.getAttribute("aria-label") === label
      );
    const input = (control, value) => {
      control.value = value;
      control.listeners.get("input")();
    };
    assert.deepEqual([first.value, second.value], ["A & B\nSecond line", "Plain text"]);
    assert.equal(draft, undefined);
    assert.equal(warning.hidden, true);
    assert.equal(button("Restore original descriptions").hidden, true);
    assert.equal(button("Move up"), undefined);
    input(language, "");
    assert.deepEqual(draft, [{ currentIndex: 0, language: null }, { currentIndex: 1 }]);
    assert.deepEqual(validateDescriptionDraft(draft, original, original).resolved[0], {
      language: null,
      description: markup,
    });
    assert.equal(warning.hidden, true);
    input(language, "en");
    input(first, "Revised");
    assert.equal(warning.hidden, false);
    input(first, "A & B\nSecond line");
    assert.equal(warning.hidden, true);
    assert.deepEqual(draft, [{ currentIndex: 0 }, { currentIndex: 1 }]);
    button("Reorder").click();
    button("Move description 2 up").click();
    assert.deepEqual(draft, [{ currentIndex: 1 }, { currentIndex: 0 }]);
    button("Done reordering").click();
    button("Remove description 2").click();
    button("Remove description 1").click();
    assert.deepEqual(draft, []);
    button("Restore original descriptions").click();
    assert.deepEqual(draft, [{ originalIndex: 0 }, { originalIndex: 1 }]);
    button("Undo restore").click();
    assert.deepEqual(draft, []);
  } finally {
    dom.restore();
  }
});

test("first lost AOI acknowledgement reaches both map publication seams before the Editor closes", async () => {
  const dom = fakeDom();
  const write = deferred();
  const recovery = deferred();
  let geometryReads = 0;
  let previewDrawn = false;
  const previewReads = [];
  let head = "A".repeat(64);
  const aoi = (end) => ({
    rings: [
      [
        [0, 0],
        [0, end],
        [end, end],
        [end, 0],
        [0, 0],
      ],
    ],
    spatialReference: { wkid: 4326 },
  });
  const point = { x: 1, y: 1, spatialReference: { wkid: 4326 } };
  let savedAoi = aoi(2);
  const calls = [];
  const assignmentGeometry = [];
  const mainGeometry = [];
  const invalidations = [];
  const details = () => ({
    ...packageData("A"),
    category: "GeneralSubmission",
    editContext: {
      current: { "metaData.title": "Package A" },
      editableFields: ["metaData.title"],
      editRevision: head,
      readOnlyReason: null,
      modifiedFields: [],
    },
  });
  const page = createAssignmentPage({
    services: {
      source: "live",
      categories: async () => [],
      features: {
        get: async () => details(),
        search: async () => ({ items: [], total: 0, page: 0, pageSize: 25 }),
      },
      editor: {
        async read() {
          calls.push("Details");
          return details();
        },
        async readGeometry() {
          calls.push("Geometry");
          if (++geometryReads > 1) await recovery.promise;
          return {
            id: "A",
            groups: [savedAoi, [point], null, null],
            context: {
              editRevision: head,
              readOnlyReason: null,
              fields: [
                {
                  allowedModes: ["calculate"],
                  current: { present: true, geometryTypes: ["polygon"] },
                },
                { allowedModes: [], current: { present: true } },
                { allowedModes: [], current: { present: false } },
                { allowedModes: [], current: { present: false } },
              ],
            },
          };
        },
        async saveGeometry() {
          calls.push("PATCH");
          await write.promise;
          savedAoi = aoi(4);
          head = "B".repeat(64);
          throw new Error("Committed response was lost");
        },
        async reconcilePage(result) {
          return { result };
        },
        isGuarded: () => false,
      },
      assignments: {
        load: async () => record(false),
        async readPreview(id, pipelineId) {
          previewReads.push([id, pipelineId, savedAoi]);
          return { aoiKey: previewAoiKey(savedAoi), workspaces: [] };
        },
        async readGeometryMatches() {
          calls.push("Workspace matches");
          return record(false);
        },
      },
      workStreams: {
        list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }),
      },
    },
    createMap({ onAoiEvidence }) {
      let selected;
      return {
        view: null,
        prospective: {
          async set() {
            previewDrawn = true;
          },
          remove() {
            previewDrawn = false;
          },
        },
        selectContext(feature) {
          if (!feature || feature.id === selected) return;
          selected = feature.id;
          onAoiEvidence(selected, "ready", savedAoi);
        },
        publishPackageGeometry(id, geometry) {
          assignmentGeometry.push([id, geometry.aoi]);
          onAoiEvidence(id, "ready", geometry.aoi);
        },
        destroy() {},
      };
    },
    onPackageGeometryReadback(id, geometry) {
      mainGeometry.push([id, geometry.aoi]);
    },
    onPackageGeometryInvalidated(outcome) {
      invalidations.push(outcome);
    },
  });
  try {
    page.activate();
    await page.selectPackage("A");
    await flush();
    const [checkbox] = descendants(dom.get("work-streams"), "INPUT");
    checkbox.checked = true;
    checkbox.listeners.get("change")();
    await flush();
    assert.equal(previewDrawn, true);
    assert.deepEqual(previewReads, [["A", "ENC", aoi(2)]]);
    const opener = dom.get("package-editor-actions").children[1];
    opener.isConnected = true;
    opener.click();
    await flush();
    assert.deepEqual(assignmentGeometry, [], "The first open has no saved receipt");
    const dialog = page.element.children.find((child) =>
      child.className?.includes("dc-package-editor")
    );
    const geometry = descendants(dialog, "SECTION").find(
      (node) => node.className === "dc-editor-geometry"
    );
    geometry.querySelector('[data-geometry="calculate"]').click();
    const save = geometry.querySelector('[data-geometry="save"]');
    assert.equal(save.disabled, false);
    dialog.getBoundingClientRect = () => ({ top: 10, left: 10, right: 100, bottom: 100 });
    function backdrop() {
      const cursor = {
        target: dialog,
        button: 0,
        isPrimary: true,
        clientX: 2,
        clientY: 2,
        pointerId: 1,
        preventDefault() {},
      };
      dialog.listeners.get("pointerdown")(cursor);
      dialog.listeners.get("pointerup")(cursor);
    }
    let confirmations = 0;
    window.confirm = () => {
      confirmations++;
      return false;
    };
    save.click();
    await flush();
    backdrop();
    assert.equal(confirmations, 0, "A pending Save blocks even a genuine backdrop tap");
    assert.equal(dialog.open, true);
    write.resolve();
    await flush();
    assert.equal(previewDrawn, false, "Retire the preview before the recovery read finishes");
    assert.equal(previewReads.length, 1);
    recovery.resolve();
    await flush();
    assert.equal(previewDrawn, true);
    assert.deepEqual(previewReads, [
      ["A", "ENC", aoi(2)],
      ["A", "ENC", aoi(4)],
    ]);
    assert.equal(dialog.open, true);
    assert.deepEqual(assignmentGeometry, [["A", aoi(4)]]);
    assert.deepEqual(mainGeometry, assignmentGeometry);
    assert.equal(invalidations.length, 1);
    assert.equal(invalidations[0].uncertain, true);
    assert.equal(invalidations[0].receipt, undefined);
    assert.deepEqual(calls, [
      "Details",
      "Geometry",
      "PATCH",
      "Details",
      "Geometry",
      "Workspace matches",
    ]);
    backdrop();
    assert.equal(confirmations, 1, "The uncertain review must be confirmed");
    assert.equal(dialog.open, true);
    window.confirm = () => true;
    backdrop();
    assert.equal(dialog.open, false);
    assert.equal(document.activeElement, opener);
    assert.deepEqual(assignmentGeometry, [["A", aoi(4)]]);
    assert.deepEqual(mainGeometry, assignmentGeometry);
  } finally {
    page.destroy();
    dom.restore();
  }
});

test("Assignment Retry recreates the map with the shared receipt revoked by its denied read", async () => {
  const dom = fakeDom();
  const receipts = createPackageGeometryReceipts();
  const stored = { aoi: {}, graphics: ["saved geometry"] };
  receipts.remember("A", stored);
  const views = [];
  const page = createAssignmentPage({
    packageGeometryReceipts: receipts,
    services: {
      source: "live",
      categories: async () => [],
      features: {
        get: async (id) => packageData(id),
        search: async () => ({ items: [], total: 0, page: 0, pageSize: 25 }),
      },
      assignments: { load: async () => record(false) },
      workStreams: { list: async () => ({ items: [], total: 0 }) },
    },
    createMap({ packageGeometryReceipts, onReceiptReconciled }) {
      assert.equal(packageGeometryReceipts, receipts);
      const pending = [];
      const replacements = [];
      const overlay = createPackageGeometryOverlay({
        receipts: packageGeometryReceipts,
        onReceiptReconciled,
        source: {
          load() {
            const read = deferred();
            pending.push(read);
            return read.promise;
          },
        },
        renderer: {
          stop() {},
          clear() {},
          destroy() {},
          async prepare(data) {
            return { graphics: data.graphics };
          },
          replace(data) {
            replacements.push(data.graphics);
          },
        },
      });
      views.push({ overlay, pending, replacements });
      return {
        view: null,
        selectContext(feature) {
          void overlay.setPackage(feature?.id);
        },
        destroy: overlay.destroy,
      };
    },
  });
  try {
    page.activate();
    await page.selectPackage("A");
    views[0].pending[0].reject(new CatalogueApiError("Access denied", { status: 403 }));
    await flush();
    assert.equal(receipts.get("A"), undefined);
    assert.equal(views[0].overlay.getState().status, "error");
    dom.get("map-retry").click();
    views[1].pending[0].reject(new CatalogueApiError("Temporarily unavailable", { status: 503 }));
    await flush();
    assert.deepEqual(views[1].replacements, []);
    assert.equal(views[1].overlay.getState().retained, false);
    assert.equal(views[1].overlay.getState().status, "error");
  } finally {
    page.destroy();
    dom.restore();
  }
});

test("Assignment wires draft-only previews to existing AOI reads and keeps Save independent", async () => {
  const dom = fakeDom();
  const pending = deferred();
  const aoi = {
    rings: [
      [
        [0, 0],
        [0, 2],
        [2, 2],
        [2, 0],
        [0, 0],
      ],
    ],
    spatialReference: { wkid: 4326 },
  };
  const calls = [];
  const selections = [];
  const draws = new Map();
  let ordinaryGeometryReads = 0;
  let bindingReads = 0;
  let savedCoverageReads = 0;
  let mapCount = 0;
  const page = createAssignmentPage({
    services: {
      source: "live",
      categories: async () => [],
      features: {
        search: async () => ({ items: [], page: 0, total: 0, pageSize: 25 }),
        get: async (id) => packageData(id),
      },
      assignments: {
        async load() {
          bindingReads++;
          return record(true);
        },
        async readGeometryMatches() {
          savedCoverageReads++;
          return record(true);
        },
        readPreview(id, pipelineId, { signal }) {
          calls.push({ id, pipelineId, signal });
          if (pipelineId === "waiting") return pending.promise;
          return Promise.resolve({
            aoiKey: previewAoiKey(aoi),
            workspaces: [{ id: "W", displayName: "Gray preview" }],
          });
        },
        async save(id, draft) {
          assert.equal(id, "A");
          assert.deepEqual(draft.activeIds, ["ENC", "preview", "waiting"]);
          return {
            relations: {
              ...record(true).relations,
              preview: { active: true, workspaces: [{ name: "Orange saved" }] },
              waiting: { active: true, workspaces: [] },
            },
          };
        },
      },
      workStreams: {
        list: async () => ({
          items: ["ENC", "preview", "waiting"].map((id) => ({ id, name: id })),
          total: 3,
        }),
      },
    },
    createMap({ onAoiEvidence }) {
      mapCount++;
      let selected;
      return {
        selectContext(feature, record) {
          selections.push(Object.keys(record?.relations ?? {}));
          if (!feature || feature.id === selected) return;
          selected = feature.id;
          ordinaryGeometryReads++;
          onAoiEvidence(selected, "pending");
          queueMicrotask(() => onAoiEvidence(selected, "ready", aoi));
        },
        prospective: {
          async set(pipeline, workspaces) {
            draws.set(pipeline, workspaces);
          },
          remove(pipeline) {
            draws.delete(pipeline);
          },
        },
        destroy() {},
      };
    },
  });
  const toggle = (row, value) => {
    const checkbox = descendants(row, "INPUT")[0];
    checkbox.checked = value;
    checkbox.listeners.get("change")();
  };
  try {
    page.activate();
    await page.selectPackage("A");
    await flush();
    const [saved, introducing, waiting] = dom.get("work-streams").children;
    assert.equal(calls.length, 0);
    toggle(saved, false);
    assert.deepEqual(selections.at(-1), ["ENC"]);
    toggle(saved, true);
    toggle(introducing, true);
    await flush();
    assert.match(nodeText(introducing), /1 expected Workspace match/);
    assert.equal(calls.length, 1);
    assert.deepEqual(selections.at(-1), ["ENC"]);
    const cancelled = page.selectPackage("B");
    const guard = page.element.children.find(({ tagName }) => tagName === "DIALOG");
    assert.equal(guard.open, true);
    guard.returnValue = "cancel";
    guard.close();
    assert.equal(await cancelled, false);
    assert.equal(draws.size, 1);

    dom.get("map-retry").click();
    await flush();
    assert.equal(mapCount, 2);
    assert.equal(calls.length, 1, "Map retry reuses an equivalent verified snapshot");
    assert.equal(draws.size, 1);
    toggle(waiting, true);
    await flush();
    assert.equal(calls.length, 2);
    assert.equal(dom.get("save").disabled, false);
    dom.get("save").click();
    await flush();
    assert.equal(calls[1].signal.aborted, true);
    pending.resolve({ aoiKey: previewAoiKey(aoi), workspaces: [] });
    await flush();
    assert.equal(draws.size, 0);
    assert.match(nodeText(introducing), /Orange saved/);
    assert.deepEqual(selections.at(-1), ["ENC", "preview", "waiting"]);
    assert.equal(ordinaryGeometryReads, 2, "Selection and explicit map retry only");
    assert.equal(bindingReads, 1);
    assert.equal(savedCoverageReads, 0);
    assert.equal(calls.length, 2);
  } finally {
    page.destroy();
    dom.restore();
  }
});

function editorAoiFixture() {
  const dom = fakeDom();
  const receipts = createPackageGeometryReceipts();
  const editorReads = [];
  const previewReads = [];
  const mapReads = [];
  const mapPublications = [];
  const displayedAois = [];
  const draws = new Map();
  const prepares = new Map();
  const previewPrepares = new Map();
  const reconciliations = [];
  const mutations = [];
  const aoi = (size) => ({
    rings: [
      [
        [0, 0],
        [0, size],
        [size, size],
        [size, 0],
        [0, 0],
      ],
    ],
    spatialReference: { wkid: 4326 },
  });
  const aoiSize = ({ rings }) => rings[0][1][1];
  let revision = "A".repeat(64);
  let currentAoi = aoi(2);
  let point = 1;
  let pendingEditorGeometry;
  let selectedOverlay;
  let failDraw = false;
  const detail = () => ({
    ...packageData("A"),
    category: "GeneralSubmission",
    editContext: {
      current: { "metaData.title": "Package A" },
      editableFields: ["metaData.title"],
      editRevision: revision,
      readOnlyReason: null,
      modifiedFields: [],
    },
  });
  const page = createAssignmentPage({
    packageGeometryReceipts: receipts,
    services: {
      source: "live",
      categories: async () => [],
      features: {
        get: async () => detail(),
        search: async () => ({ items: [], total: 0, page: 0, pageSize: 25 }),
      },
      editor: {
        async read() {
          editorReads.push("Details");
          return detail();
        },
        async readGeometry() {
          editorReads.push("Geometry");
          const response = {
            id: "A",
            groups: [
              currentAoi,
              [{ x: point, y: 1, spatialReference: { wkid: 4326 } }],
              null,
              null,
            ],
            context: {
              editRevision: revision,
              readOnlyReason: null,
              fields: Array.from({ length: 4 }, () => ({
                allowedModes: [],
                current: { present: false },
              })),
            },
          };
          if (pendingEditorGeometry) await pendingEditorGeometry.promise;
          return response;
        },
        isGuarded: () => false,
      },
      assignments: {
        load: async () => record(false),
        async readGeometryMatches() {
          reconciliations.push("bindings");
          return record(false);
        },
        readPreview(id, pipelineId, { signal }) {
          const pending = deferred();
          const seen = currentAoi;
          previewReads.push({
            id,
            pipelineId,
            signal,
            finish() {
              pending.resolve({
                aoiKey: previewAoiKey(seen),
                workspaces: [{ id: "W", displayName: `Match for ${aoiSize(seen)}` }],
              });
            },
          });
          return pending.promise;
        },
      },
      workStreams: {
        list: async () => ({
          items: ["ENC", "S102"].map((id) => ({ id, name: id })),
          total: 2,
        }),
      },
    },
    createMap({ onAoiEvidence, onReceiptReconciled }) {
      const overlay = createPackageGeometryOverlay({
        receipts,
        onAoiEvidence,
        onReceiptReconciled,
        source: {
          async load(id) {
            mapReads.push(id);
            return { aoi: currentAoi, rawAoi: currentAoi, detailedGeometry: null };
          },
        },
        renderer: {
          stop() {},
          clear() {},
          destroy() {},
          async prepare({ aoi: geometry }) {
            const size = aoiSize(geometry);
            await prepares.get(size)?.promise;
            if (failDraw) throw new Error("Cannot draw the current Package AOI");
            return { graphics: [size], detailCount: 0 };
          },
          replace({ graphics }) {
            displayedAois.push(graphics[0]);
          },
        },
      });
      selectedOverlay = overlay;
      return {
        selectContext: (feature) => void overlay.setPackage(feature?.id),
        publishPackageGeometry(id, geometry) {
          mapPublications.push([id, aoiSize(geometry.aoi)]);
          void overlay.setPackage(id, { receipt: geometry });
        },
        prospective: {
          async set(pipelineId, workspaces, { signal }) {
            await previewPrepares.get(workspaces[0]?.displayName)?.promise;
            signal.throwIfAborted();
            draws.set(pipelineId, workspaces);
          },
          remove: (pipelineId) => draws.delete(pipelineId),
        },
        destroy: overlay.destroy,
      };
    },
    onPackageGeometryReadback(id, _geometry, evidence) {
      reconciliations.push([id, evidence]);
    },
    onPackageGeometryInvalidated: (outcome) => mutations.push(outcome),
  });
  return {
    dom,
    page,
    receipts,
    editorReads,
    previewReads,
    mapReads,
    mapPublications,
    displayedAois,
    draws,
    prepares,
    previewPrepares,
    reconciliations,
    mutations,
    get overlay() {
      return selectedOverlay;
    },
    advance(size, nextPoint = point) {
      currentAoi = aoi(size);
      point = nextPoint;
      revision = String.fromCharCode(revision.charCodeAt(0) + 1).repeat(64);
    },
    holdEditorGeometry() {
      pendingEditorGeometry = deferred();
      return () => {
        pendingEditorGeometry.resolve();
        pendingEditorGeometry = undefined;
      };
    },
    setDrawFailure(value) {
      failDraw = value;
    },
    async start() {
      page.activate();
      await page.selectPackage("A");
      await flush();
      this.toggle(0);
      await flush();
    },
    toggle(index) {
      const row = dom.get("work-streams").children[index];
      const checkbox = descendants(row, "INPUT")[0];
      checkbox.checked = !checkbox.checked;
      checkbox.listeners.get("change")();
    },
    openEditor() {
      dom.get("package-editor-actions").children[1].click();
      return page.element.children.find((child) => child.className?.includes("dc-package-editor"));
    },
    closeEditor(dialog) {
      dialog.listeners.get("cancel")({ preventDefault() {} });
    },
    destroy() {
      page.destroy();
      dom.restore();
    },
  };
}

test("A coherent Editor read refreshes an externally changed AOI without a previous receipt", async () => {
  const f = editorAoiFixture();
  try {
    await f.start();
    f.previewReads[0].finish();
    await flush();
    assert.equal(f.receipts.capture("A"), undefined);
    assert.deepEqual(f.displayedAois, [2]);
    assert.match(nodeText(f.dom.get("work-streams")), /Match for 2/);

    const publication = deferred();
    f.prepares.set(4, publication);
    f.advance(4);
    f.openEditor();
    await flush();
    assert.deepEqual(f.mapPublications, [["A", 4]]);
    assert.equal(f.draws.size, 0);
    assert.doesNotMatch(nodeText(f.dom.get("work-streams")), /Match for 2/);
    assert.equal(f.previewReads.length, 1, "The old AOI is still on the map");
    assert.deepEqual(f.displayedAois, [2]);

    publication.resolve();
    await flush();
    assert.deepEqual(f.displayedAois, [2, 4]);
    assert.equal(f.previewReads.length, 2);
    f.previewReads[1].finish();
    await flush();
    assert.match(nodeText(f.dom.get("work-streams")), /Match for 4/);
    assert.deepEqual(f.editorReads, ["Details", "Geometry"]);
    assert.deepEqual(f.mapReads, ["A"]);
    assert.deepEqual(f.mutations, []);
    assert.deepEqual(f.reconciliations, []);
  } finally {
    f.destroy();
  }
});

test("Equivalent AOI from ordinary Editor open or a new Detailed revision preserves the ready preview", async () => {
  const f = editorAoiFixture();
  try {
    await f.start();
    f.previewReads[0].finish();
    await flush();
    const match = f.draws.get("ENC");
    const dialog = f.openEditor();
    await flush();
    assert.equal(dialog.open, true);
    f.closeEditor(dialog);
    assert.equal(dialog.open, false);

    f.advance(2, 2);
    f.openEditor();
    await flush();
    assert.deepEqual(f.editorReads, ["Details", "Geometry", "Details", "Geometry"]);
    assert.deepEqual(f.mapPublications, []);
    assert.deepEqual(f.displayedAois, [2]);
    assert.equal(f.draws.get("ENC"), match);
    assert.equal(f.previewReads.length, 1);
    assert.deepEqual(f.mapReads, ["A"]);
  } finally {
    f.destroy();
  }
});

test("A changed Editor AOI aborts a pending preview and a failed display requires map Retry", async () => {
  const f = editorAoiFixture();
  try {
    await f.start();
    f.advance(5);
    f.setDrawFailure(true);
    f.openEditor();
    await flush();
    assert.equal(f.previewReads[0].signal.aborted, true);
    f.previewReads[0].finish();
    await flush();
    assert.equal(f.previewReads.length, 1);
    assert.equal(f.draws.size, 0);
    assert.match(nodeText(f.dom.get("work-streams")), /Retry the Assignment map/);
    assert.deepEqual(f.mapReads, ["A"]);

    f.setDrawFailure(false);
    f.dom.get("map-retry").click();
    await flush();
    assert.deepEqual(f.mapReads, ["A", "A"]);
    assert.deepEqual(f.displayedAois, [2, 5]);
    assert.equal(f.previewReads.length, 2);
    f.previewReads[1].finish();
    await flush();
    assert.match(nodeText(f.dom.get("work-streams")), /Match for 5/);
  } finally {
    f.destroy();
  }
});

test("Obsolete Editor readback cannot replace newer authorized AOI or revive revoked evidence", async (t) => {
  for (const outcome of ["newer", "denied"]) {
    await t.test(outcome, async () => {
      const f = editorAoiFixture();
      try {
        await f.start();
        f.previewReads[0].finish();
        await flush();
        f.advance(3);
        const release = f.holdEditorGeometry();
        f.openEditor();
        await flush();

        if (outcome === "newer") {
          f.advance(6);
          await f.overlay.setPackage("A", { reload: true });
        } else {
          f.receipts.deny("A", f.receipts.capture("A"), new Error("Access denied"));
        }
        release();
        await flush();
        assert.deepEqual(f.mapPublications, []);
        assert.deepEqual(f.mutations, []);
        assert.equal(f.receipts.capture("A")?.denied, outcome === "denied" ? true : undefined);
        if (outcome === "newer") {
          assert.deepEqual(f.displayedAois, [2, 6]);
          assert.equal(f.previewReads.length, 2);
          f.previewReads[1].finish();
          await flush();
          assert.match(nodeText(f.dom.get("work-streams")), /Match for 6/);
        } else {
          assert.deepEqual(f.displayedAois, [2]);
          assert.equal(f.previewReads.length, 1);
          assert.equal(f.draws.size, 0);
        }
      } finally {
        f.destroy();
      }
    });
  }
});

test("A late preview preparation cannot draw over the new Editor AOI", async () => {
  const f = editorAoiFixture();
  try {
    await f.start();
    const oldPaint = deferred();
    f.previewPrepares.set("Match for 2", oldPaint);
    f.previewReads[0].finish();
    await flush();
    assert.equal(f.draws.size, 0);
    f.advance(4);
    f.openEditor();
    await flush();
    f.previewReads[1].finish();
    await flush();
    oldPaint.resolve();
    await flush();
    assert.deepEqual(f.displayedAois, [2, 4]);
    assert.match(nodeText(f.dom.get("work-streams")), /Match for 4/);
    assert.deepEqual(f.draws.get("ENC"), [{ id: "W", displayName: "Match for 4" }]);
    assert.deepEqual(f.mapReads, ["A"]);
  } finally {
    f.destroy();
  }
});

test("Geometry prepared before the Editor read cannot replace its later verified AOI", async () => {
  const f = editorAoiFixture();
  try {
    await f.start();
    f.previewReads[0].finish();
    await flush();
    const oldGeometry = deferred();
    f.prepares.set(2, oldGeometry);
    const olderRead = f.overlay.setPackage("A", { reload: true });
    await flush();

    f.advance(4);
    f.openEditor();
    await flush();
    assert.deepEqual(f.displayedAois, [2, 4]);
    assert.equal(f.previewReads.length, 2);
    f.previewReads[1].finish();
    oldGeometry.resolve();
    await olderRead;
    await flush();
    assert.deepEqual(f.displayedAois, [2, 4]);
    assert.match(nodeText(f.dom.get("work-streams")), /Match for 4/);
    assert.deepEqual(
      f.mapReads,
      ["A", "A"],
      "Only selection and the explicit reload read geometry"
    );
  } finally {
    f.destroy();
  }
});

test("An empty live catalogue uses the plural Processes", async () => {
  const dom = fakeDom();
  let page;
  try {
    page = createAssignmentPage({
      services: {
        source: "live",
        categories: async () => [],
        features: {
          search: async () => ({ items: [], page: 0, pageSize: 25, total: 0 }),
          get: async (id) => packageData(id),
        },
        assignments: { load: async () => record(false) },
        workStreams: { list: async () => ({ items: [], total: 0 }) },
      },
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
    });
    assert.equal(await page.selectPackage("A"), true);
    await flush();
    assert.equal(dom.get("work-stream-status").textContent, "No Processes are available.");
  } finally {
    page?.destroy();
    dom.restore();
  }
});

test("Reference navigation uses the dirty-draft guard and selects off-page Packages without changing search", async () => {
  const dom = fakeDom();
  const reads = [];
  const batches = [];
  const selected = [];
  let page;
  try {
    page = createAssignmentPage({
      services: {
        source: "live",
        categories: async () => [],
        features: {
          search: async () => ({ items: [], total: 0, page: 0, pageSize: 25 }),
          async get(id) {
            reads.push(id);
            return { ...packageData(id), referencedPackageIds: id === "A" ? ["B"] : [] };
          },
        },
        assignments: { load: async () => record(false) },
        workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
        async readPackageReferences(ids) {
          batches.push(ids);
          return { items: [packageData("B")], missingPackageIds: [] };
        },
      },
      createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
      onPackageSelected: (id) => selected.push(id),
    });
    page.activate();
    await page.selectPackage("A");
    await flush();
    assert.deepEqual(batches, [["B"]]);
    const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
    checkbox.checked = true;
    checkbox.listeners.get("change")();
    const reference = descendants(dom.get("information"), "A")[0];
    assert.equal(reference.href, "/assignments/packages/B");
    assert.equal(reference.parent.children[0], reference);
    const dialog = page.element.children.find(({ tagName }) => tagName === "DIALOG");
    reference.click();
    assert.equal(dialog.open, true);
    dialog.returnValue = "cancel";
    dialog.close();
    await flush();
    assert.deepEqual(reads, ["A"]);
    assert.equal(page.hasUnsavedDraft(), true);
    reference.click();
    dialog.returnValue = "discard";
    dialog.close();
    await flush();
    await flush();
    assert.deepEqual(reads, ["A", "B"]);
    assert.deepEqual(selected, ["A", "B"]);
    assert.equal(page.getSelectedPackageShortId(), "B");
    assert.equal(page.hasUnsavedDraft(), false);
    assert.deepEqual(batches, [["B"]]);
  } finally {
    page?.destroy();
    dom.restore();
  }
});

function referenceNavigationFixture(dom, readPackage = async (id) => packageData(id)) {
  const selected = [];
  const reads = [];
  const page = createAssignmentPage({
    services: {
      source: "live",
      categories: async () => [],
      features: {
        search: async () => ({ items: [], total: 0, page: 0, pageSize: 25 }),
        async get(id) {
          reads.push(id);
          return {
            ...(await readPackage(id)),
            referencedPackageIds: id === "A" ? ["B", "C"] : id === "B" ? ["C"] : [],
          };
        },
      },
      assignments: { load: async () => record(false) },
      workStreams: { list: async () => ({ items: [{ id: "ENC", name: "ENC" }], total: 1 }) },
      readPackageReferences: async (ids) => ({
        items: ids.map(packageData),
        missingPackageIds: [],
      }),
    },
    createMap: () => ({ view: null, selectContext() {}, destroy() {} }),
    onPackageSelected: (id) => selected.push(id),
  });
  const [back, forward] = dom.get("package-editor-actions").children;
  return {
    page,
    reads,
    selected,
    back,
    forward,
    links: () => descendants(dom.get("information"), "A"),
    dialog: page.element.children.find(({ tagName }) => tagName === "DIALOG"),
    dirty() {
      const checkbox = dom.get("work-streams").children[0].children[0].children[0].children[0];
      checkbox.checked = true;
      checkbox.listeners.get("change")();
    },
  };
}

test("Package Back and Forward traverse only committed selections and guard dirty drafts and failed reads", async () => {
  const dom = fakeDom();
  let fail = false;
  const f = referenceNavigationFixture(dom, async (id) => {
    if (fail && id === "B") throw new Error("Package unavailable");
    return packageData(id);
  });
  try {
    await f.page.selectPackage("A");
    await flush();
    assert.equal(f.back.disabled, true);
    assert.equal(f.forward.disabled, true);
    assert.equal(descendants(dom.get("information"), "DL").length, 1);
    assert.equal(f.links().length, 2);
    f.links()[0].click();
    await flush();
    assert.equal(f.page.getSelectedPackageShortId(), "B");
    assert.equal(f.back.disabled, false);
    assert.equal(f.forward.disabled, true);
    f.dirty();
    f.back.click();
    assert.equal(f.dialog.open, true);
    f.forward.click();
    f.back.click();
    f.dialog.returnValue = "cancel";
    f.dialog.close();
    await flush();
    assert.deepEqual(f.reads, ["A", "B"]);
    assert.equal(f.page.hasUnsavedDraft(), true);
    assert.equal(f.back.disabled, false);
    f.back.click();
    f.dialog.returnValue = "discard";
    f.dialog.close();
    await flush();
    assert.equal(f.page.getSelectedPackageShortId(), "A");
    assert.equal(f.forward.disabled, false);
    fail = true;
    f.forward.click();
    await flush();
    assert.equal(f.page.getSelectedPackageShortId(), "A");
    assert.equal(f.forward.disabled, false);
    assert.deepEqual(f.selected, ["A", "B", "A"]);
    fail = false;
    dom.get("selection-retry").click();
    await flush();
    assert.equal(f.page.getSelectedPackageShortId(), "B");
    assert.equal(f.forward.disabled, true);
    f.back.click();
    await flush();
    f.links()[1].click();
    await flush();
    assert.equal(f.page.getSelectedPackageShortId(), "C");
    assert.equal(f.forward.disabled, true, "new selection truncates the forward branch");
    assert.equal(f.back.disabled, false);
    assert.deepEqual(f.selected, ["A", "B", "A", "B", "A", "C"]);
    await f.page.selectPackage("A", { notify: false });
    assert.equal(f.forward.disabled, false, "browser selection updates the same Package trail");
    assert.equal(f.selected.at(-1), "C", "popstate must not publish a second route");
  } finally {
    f.page.destroy();
    dom.restore();
  }
});

test("concurrent reference clicks, a superseding selection and workflow retirement cannot commit stale trail entries", async () => {
  const dom = fakeDom();
  const pendingB = deferred();
  const pendingA = deferred();
  let delayA = false;
  const f = referenceNavigationFixture(dom, (id) => {
    if (id === "B") return pendingB.promise;
    if (id === "A" && delayA) return pendingA.promise;
    return Promise.resolve(packageData(id));
  });
  try {
    await f.page.selectPackage("A");
    await flush();
    const [b, c] = f.links();
    b.click();
    c.click();
    await flush();
    assert.deepEqual(f.reads, ["A", "B"], "duplicate Details intents cannot start another read");
    assert.equal(f.back.disabled, true);
    assert.equal(await f.page.selectPackage("C"), true);
    pendingB.resolve(packageData("B"));
    await flush();
    assert.deepEqual(f.selected, ["A", "C"]);
    assert.equal(f.back.disabled, false);
    delayA = true;
    f.back.click();
    await flush();
    f.page.deactivate();
    pendingA.resolve(packageData("A"));
    await flush();
    assert.deepEqual(f.selected, ["A", "C"]);
    assert.equal(f.page.getSelectedPackageShortId(), "C");
    f.page.activate();
    assert.equal(f.back.disabled, false);
    delayA = false;
    f.back.click();
    await flush();
    assert.equal(f.page.getSelectedPackageShortId(), "A");
    assert.equal(f.forward.disabled, false);
    assert.deepEqual(f.selected, ["A", "C", "A"]);
  } finally {
    f.page.destroy();
    dom.restore();
  }
});
