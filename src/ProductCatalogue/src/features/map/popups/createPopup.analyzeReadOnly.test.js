import assert from "node:assert/strict";
import test from "node:test";
import { readFile } from "node:fs/promises";
import { createPopupProductMetadataColumns } from "./popupProductMetadata.js";
import { normalizeElectronicProductResponse } from "../../data/normalizers/productResponse.js";
import { createValidationViewerAction } from "../../validationViewer/ui/validationViewerAction.js";
import { showSessionJob } from "./sessionJobs.js";
import {
  formatElectronicProductStatus,
  resolveElectronicProductDisplayStatus,
} from "../attributes/attributeDisplay.js";

class TestNode {
  constructor(tagName = "div") {
    this.tagName = tagName;
    this.children = [];
    this.className = "";
    this.attributes = {};
    this.dataset = {};
    this.listeners = new Map();
    this.style = {
      setProperty(name, value) {
        this[name] = value;
      },
    };
    this.isConnected = false;
    this.classList = {
      contains: (name) => this.className.split(/\s+/).includes(name),
    };
  }

  appendChild(child) {
    return this.insertBefore(child, null);
  }

  append(...children) {
    children.forEach((child) => this.appendChild(child));
  }

  insertBefore(child, sibling) {
    child.remove();
    const index = this.children.indexOf(sibling);
    this.children.splice(index < 0 ? this.children.length : index, 0, child);
    child.parent = this;
    return child;
  }

  remove() {
    if (this.parent) {
      this.parent.children = this.parent.children.filter((child) => child !== this);
      this.parent = null;
    }
  }

  replaceChildren(...children) {
    for (const child of [...this.children]) child.remove();
    this.append(...children);
  }

  addEventListener(name, callback) {
    this.listeners.set(name, callback);
  }

  querySelectorAll(selector) {
    return this.children.flatMap((child) => [
      ...(child.classList.contains(selector.slice(1)) ? [child] : []),
      ...child.querySelectorAll(selector),
    ]);
  }

  querySelector(selector) {
    return this.querySelectorAll(selector)[0] ?? null;
  }

  setAttribute(name, value) {
    this.attributes[name] = String(value);
  }
}

function nodeText(node) {
  return [node.textContent ?? "", ...node.children.map(nodeText)].join(" ");
}

async function loadPopupWithReadOnlyDependencies(graphicContext, actionCapture = null) {
  const url = new URL("./createPopup.js", import.meta.url);
  const source = await readFile(url, "utf8");
  const namespace = `__analyzeReadOnlyPopupTest${Math.random().toString(36).slice(2)}`;
  globalThis[namespace] = {
    createPopupProductMetadataColumns,
    createValidationViewerAction,
    showSessionJob,
    formatElectronicProductStatus,
    resolveElectronicProductDisplayStatus,
    resolveProductContext: () => graphicContext,
    createPopupErrorDetails: () => ({
      createTrigger: () => null,
      beforeRender: () => undefined,
      afterRender() {},
      destroy() {},
    }),
    getEncPackageStatusLabel: (status) => `Package ${status}`,
    normalizePackageDisplayStatus: (status) => status,
    packageStatusColorConfig: {},
    statusColorConfig: {},
    applyPopupProductStatusCell() {},
    getStatusName: (status) => `Status ${status}`,
    attributesSupportLayerCapability: () => false,
    // Read-only rendering must never initialize source-authorized mutations.
    createPackageActionSession: () => {
      throw new Error("Package actions must not be used in Analyze");
    },
    createPopupActionBar: ({ providedActions } = {}) => {
      if (!actionCapture) throw new Error("Read-only popup actions require an Analyze provider");
      actionCapture.created.push(providedActions);
      const bar = new TestNode("div");
      bar.className = "popup-action-bar";
      return bar;
    },
    updatePopupActionBar: (_bar, { providedActions } = {}) => {
      if (!actionCapture) throw new Error("Read-only popup actions require an Analyze provider");
      actionCapture.updated.push(providedActions);
      return { supported: providedActions.length > 0 };
    },
  };

  const isolated = source.replace(
    /import\s+([\s\S]*?)\s+from\s+"[^"]+";/g,
    (_, bindings) => `const ${bindings} = globalThis[${JSON.stringify(namespace)}];`
  );
  try {
    const module = await import(
      `data:text/javascript;base64,${Buffer.from(isolated).toString("base64")}`
    );
    return module.createPopup;
  } finally {
    delete globalThis[namespace];
  }
}

function setupDocument(t) {
  const original = {
    document: globalThis.document,
    window: globalThis.window,
    Node: globalThis.Node,
    MutationObserver: globalThis.MutationObserver,
    requestAnimationFrame: globalThis.requestAnimationFrame,
  };
  globalThis.Node = TestNode;
  globalThis.document = {
    body: new TestNode("body"),
    createElement: (tagName) => new TestNode(tagName),
  };
  globalThis.window = {};
  globalThis.MutationObserver = class {
    observe() {}
    disconnect() {}
  };
  globalThis.requestAnimationFrame = (callback) => callback();
  t.after(() => Object.assign(globalThis, original));
}

test("Analyze package popup renders the existing member table without mutation controls", async (t) => {
  setupDocument(t);
  const context = {
    workUnit: {
      kind: "package",
      members: [
        { key: "s101", label: "S-101", exportStandard: "S100" },
        { key: "s57", label: "S-57", exportStandard: "S57" },
      ],
    },
  };
  const createPopup = await loadPopupWithReadOnlyDependencies(context);
  const template = createPopup({ readOnly: true });
  const graphic = {
    attributes: {
      datasetName: "101DK0020109C",
      workUnitStatus: {
        packageStatus: 4,
        members: [
          { key: "s101", status: 8 },
          { key: "s57", status: 11 },
        ],
      },
      workUnitMetadata: {
        members: {
          s101: { datasetName: "101DK0020109C", edition: 3, update: 1 },
          s57: { datasetName: "DK0020109C", edition: 4, update: 0 },
        },
      },
    },
  };
  const popup = template.content({ graphic });
  const text = nodeText(popup);
  assert.equal(template.title({ graphic }), "101DK0020109C");
  assert.match(text, /Package status/);
  assert.match(text, /Package 4/);
  assert.match(text, /S-101/);
  assert.match(text, /S-57/);
  assert.match(text, /DK0020109C/);
  assert.match(text, /Edition/);
  assert.match(text, /Update/);
  assert.match(text, /Status/);
  assert.equal(popup.className, "popup-container");
  assert.equal(
    popup.children.some((node) => node.className === "popup-action-bar"),
    false
  );
});

test("Analyze ordinary popup renders product details without package source context", async (t) => {
  setupDocument(t);
  const createPopup = await loadPopupWithReadOnlyDependencies(null);
  const graphic = {
    attributes: { datasetName: "Ordinary product", edition: 5, update: 2, status: 8 },
  };
  const popup = createPopup({ readOnly: true }).content({ graphic });
  const text = nodeText(popup);
  assert.match(text, /Edition/);
  assert.match(text, /Update/);
  assert.match(text, /Status 8/);
  assert.equal(
    popup.children.some((node) => node.className === "popup-action-bar"),
    false
  );
});

test("Analyze popup uses only page-owned workflow actions and updates without a second mutation session", async (t) => {
  setupDocument(t);
  const capture = { created: [], updated: [] };
  const createPopup = await loadPopupWithReadOnlyDependencies(null, capture);
  const graphic = { attributes: { datasetName: "101DK001A", edition: 3 } };
  const listeners = new Set();
  const actions = [
    { id: "package-pause-resume", operation: "pause", isCurrent: () => true, onClick: () => true },
    {
      id: "package-discard-export",
      operation: "discard",
      isCurrent: () => true,
      onClick: () => true,
    },
    { id: "package-send-accept", operation: "send", isCurrent: () => true, onClick: () => true },
  ];
  const template = createPopup({
    readOnly: true,
    readOnlyActions: {
      actionsForGraphic: (selected) => {
        assert.equal(selected, graphic);
        return actions;
      },
      subscribe(listener) {
        listeners.add(listener);
        return () => listeners.delete(listener);
      },
    },
  });
  const popup = template.content({ graphic });
  assert.equal(popup.children[0].className, "popup-action-bar");
  assert.deepEqual(
    capture.created[0].map((item) => item.operation),
    ["pause", "discard", "send"]
  );
  assert.equal(
    capture.created[0].some((item) => item.id === "tools"),
    false
  );
  // An ArcGIS popup can be prepared off DOM. Actions may activate only once attached.
  assert.equal(capture.created[0][0].isCurrent(), false);
  popup.isConnected = true;
  assert.equal(capture.created[0][0].isCurrent(), true);
  assert.equal(listeners.size, 1);
  listeners.forEach((listener) => listener());
  assert.equal(capture.updated.length, 1);
  assert.deepEqual(
    capture.updated[0].map((item) => item.operation),
    ["pause", "discard", "send"]
  );
  popup.isConnected = false;
  assert.equal(capture.updated[0][0].isCurrent(), false);
  assert.equal(await capture.updated[0][0].onClick(), false);
});

function currentPackageFixture() {
  const names = ["PRIMARY", "SECONDARY"];
  const ids = [
    "11111111-1111-4111-8111-111111111111",
    "22222222-2222-4222-8222-222222222222",
    "33333333-3333-4333-8333-333333333333",
    "44444444-4444-4444-8444-444444444444",
  ];
  const link = (index, fileName) => ({
    Id: ids[index],
    FileName: fileName,
    Url: `/artifact/${ids[index]}/download`,
  });
  const detail = normalizeElectronicProductResponse(
    {
      Data: {
        Name: names[0],
        Status: 15,
        Members: names.map((name, index) => ({
          DatasetName: name,
          ProductSpecification: index === 0 ? "S-101" : "S-57",
          CurrentEdition: 1,
          CurrentUpdate: 0,
          CandidateEdition: 2,
          CandidateUpdate: 0,
          Status: 15,
          ValidationArtifacts:
            index === 0
              ? [
                  link(0, `${name}.vld`),
                  link(1, `${name}.zip`),
                  link(2, `${name}-validation-summary.json`),
                ]
              : [link(3, `${name}.vld`)],
        })),
      },
    },
    names[0]
  );
  return {
    ids,
    context: {
      datasetName: names[0],
      workUnit: {
        kind: "package",
        members: [
          { key: "s101", label: "S-101", exportStandard: "S100" },
          { key: "s57", label: "S-57", exportStandard: "S57" },
        ],
      },
    },
    graphic: {
      attributes: {
        ...detail,
        workUnitStatus: {
          packageStatus: 4,
          members: [
            { key: "s101", datasetName: names[0], status: 15 },
            { key: "s57", datasetName: names[1], status: 15 },
          ],
        },
      },
    },
  };
}

test("current package popup exposes compact VLD, ZIP and summary actions for exact member links", async (t) => {
  setupDocument(t);
  const { context, graphic, ids } = currentPackageFixture();
  const createPopup = await loadPopupWithReadOnlyDependencies(context);
  const popup = createPopup({ readOnly: true }).content({ graphic });
  const buttons = popup.querySelectorAll(".pc-validation-viewer-action");
  assert.deepEqual(
    buttons.map((button) => button.textContent),
    ["View report", "View report"]
  );
  assert.deepEqual(
    buttons.map((button) => button.dataset.validationViewerKey),
    [`/artifact/${ids[0]}/download`, `/artifact/${ids[3]}/download`]
  );
  const icons = popup.querySelectorAll(".popup-validation-file__download-icon");
  assert.deepEqual(
    icons.map((icon) => icon.download),
    ["PRIMARY.vld", "SECONDARY.vld"]
  );
  assert.deepEqual(
    icons.map((icon) => icon.children[0].icon),
    ["download", "download"]
  );
  const downloads = popup.querySelectorAll(".popup-validation-file__download");
  assert.equal(downloads[1].textContent, "Download ZIP");
  assert.equal(downloads[2].textContent, "Download summary");
  assert.equal(downloads[2].download, "PRIMARY-validation-summary.json");
  assert.equal(downloads[2].attributes["aria-label"], "Download PRIMARY-validation-summary.json");
});

test("Analyze shows only job issues without replacing the member table", async (t) => {
  setupDocument(t);
  const { context, graphic } = currentPackageFixture();
  const createPopup = await loadPopupWithReadOnlyDependencies(context);
  let message = "Validation queued · Export in progress";
  let issue = "";
  let refresh;
  const popup = createPopup({
    readOnly: true,
    readOnlyActions: {
      jobMessage: () => message,
      jobIssue: () => issue,
      subscribe(callback) {
        refresh = callback;
        return () => {};
      },
    },
  }).content({ graphic });
  const section = popup.querySelector(".popup-section");
  const table = section.querySelector(".popup-product-table-wrapper");
  assert.equal(section.querySelector(".popup-job-row"), null);
  message = "Validation job completed";
  refresh();
  assert.equal(section.querySelector(".popup-job-row"), null);
  issue = "Job status unavailable";
  refresh();
  const row = section.querySelector(".popup-job-row");
  assert.ok(row);
  assert.equal(row.parent, section);
  assert.equal(section.children[section.children.indexOf(table) - 1], row);
  assert.equal(row.children[0].textContent, "Job issue");
  assert.equal(row.children[1].textContent, "Job status unavailable");
  assert.equal(row.children[1].attributes.role, "status");
  assert.ok(row.classList.contains("popup-status-summary"));
  assert.ok(row.children[1].style["--pc-popup-status-background"]);
  issue = "Publication job failed";
  refresh();
  assert.equal(section.querySelector(".popup-job-row"), row);
  assert.equal(section.querySelector(".popup-product-table-wrapper"), table);
  assert.equal(row.children[1].textContent, issue);
  issue = "";
  refresh();
  assert.equal(section.querySelector(".popup-job-row"), null);
  assert.equal(section.querySelector(".popup-product-table-wrapper"), table);
});

test("standalone job issue sits beside Status and preserves subsequent metadata", (t) => {
  setupDocument(t);
  const section = new TestNode();
  const status = new TestNode();
  status.className = "popup-row popup-dataset-status";
  const scale = new TestNode();
  section.append(status, scale);
  showSessionJob(section, "Job status unavailable");
  const row = section.querySelector(".popup-job-row");
  assert.ok(row);
  assert.deepEqual(section.children, [status, row, scale]);
  assert.equal(row.children[0].textContent, "Job issue");
  showSessionJob(section, "Publication job failed");
  assert.deepEqual(section.children, [status, row, scale]);
  showSessionJob(section, "");
  assert.deepEqual(section.children, [status, scale]);
});
