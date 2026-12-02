import test from "node:test";
import assert from "node:assert/strict";
import { createAssignmentPage } from "./createAssignmentPage.js";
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

function fakeDom() {
  const oldDocument = globalThis.document;
  const oldWindow = globalThis.window;
  const oldOption = globalThis.Option;
  let root;
  const targets = new Map();

  class Node {
    constructor(tagName) {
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
        toggle: (name, enabled) => {
          if (enabled) this.classes.add(name);
          else this.classes.delete(name);
        },
        contains: (name) => this.classes.has(name),
      };
    }
    setAttribute(name, value) {
      this.attributes.set(name, String(value));
    }
    getAttribute(name) {
      return this.attributes.get(name) ?? null;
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
      for (const handler of this.clickListeners ?? []) handler({ target: this });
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
    createElement(tagName) {
      const node = new Node(tagName);
      if (tagName === "main") {
        root = node;
        for (const key of REQUIRED_ASSIGNMENT_PAGE_TARGETS) targets.set(key, new Node("div"));
        targets.set("information-tabs", new Node("div"));
        targets.set("package-history", new Node("div"));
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
    assert.match(dom.get("work-stream-status").textContent, /Loading Workstreams/);
    assert.equal(dom.get("work-streams").inert, true);

    nextPackage.resolve(packageData("B"));
    await flush();
    assert.deepEqual(mapSelections, before);
    nextBindings.resolve(record(false));
    assert.equal(await pending, true);
    assert.deepEqual(mapSelections, [...before, "B"]);
    assert.match(dom.get("work-stream-status").textContent, /Loading Workstreams/);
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
    assert.equal(page.element.getAttribute("aria-label"), "Package Workstream assignment");
    assert.match(html, /aria-label="Workstream assignments"/);
    assert.match(html, />Retry workstreams<\/button>/);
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
      "Workstream assignments for A"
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
    assert.doesNotMatch(page.element.innerHTML, /\bWorkstreams?\b/);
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

    historyReads[0].response.resolve(result([event("event-a", "GST\\author")], "cursor-a"));
    await flush();
    assert.equal(profileReads.length, 1);
    profileReads[0].response.reject(new Error("Optional directory unavailable"));
    await flush();
    assert.equal(events.hidden, false);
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
