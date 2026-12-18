import { createDataSourcePopupTemplate } from "../../dataSources/map/createDataSourcePopup.js";
import assert from "node:assert/strict";
import test from "node:test";
import { bindOverlapPicker } from "../interactions/overlapPicker.js";
import { registerLayer, unregisterLayer } from "../core/layerRegistry.js";
import { packageStatusColorConfig } from "../../../shared/config/colorsConfig.js";
import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import { createPopup } from "./createPopup.js";
import { registerConfirmDialog } from "../../../shared/ui/confirm/services/confirmService.js";
import {
  refreshOpenProductPopup,
  registerPopupSourceStatusRefreshHandler,
} from "./popupRefreshBridge.js";
import { loadStatuses } from "../../data/stores/statusStore.js";
import { createPackagePopupPresentation } from "./packagePopupPresentation.js";
import { resolveProductContext } from "../../products/domain/productContext.js";
import { createActionButton, updateActionButton, disposeActionButton } from "./popupActionDom.js";
import { createPopupProductMetadataColumns } from "./popupProductMetadata.js";
import { closePopupActionDropdown, togglePopupActionDropdown } from "./popupActionDropdown.js";

// A public DOM test double: no Calcite/ArcGIS internals or browser behavior is emulated.
function mountConfirmDialog(document) {
  const popover = document.createElement("div");
  popover.id = "confirm-popover";
  popover.hidden = true;
  const card = document.createElement("div");
  card.className = "confirm-popover__card";
  const title = document.createElement("h2");
  title.id = "confirm-popover-title";
  const message = document.createElement("p");
  message.id = "confirm-popover-message";
  const cancelButton = document.createElement("button");
  cancelButton.id = "confirm-popover-cancel";
  const confirmButton = document.createElement("button");
  confirmButton.id = "confirm-popover-confirm";
  card.append(title, message, cancelButton, confirmButton);
  popover.appendChild(card);
  document.body.appendChild(popover);
  return { popover, card, title, message, cancelButton, confirmButton };
}

function createHarness({ diagnosticLookup = [], readJobs, readArtifacts } = {}) {
  class Target {
    listeners = new Map();
    addEventListener(type, listener) {
      if (!this.listeners.has(type)) this.listeners.set(type, new Set());
      this.listeners.get(type).add(listener);
    }
    removeEventListener(type, listener) {
      this.listeners.get(type)?.delete(listener);
    }
    emit(type, values = {}) {
      const event = { target: this, preventDefault() {}, stopPropagation() {}, ...values };
      for (const listener of this.listeners.get(type) ?? []) listener(event);
    }
  }
  const doc = new Target();
  class Element extends Target {
    children = [];
    attributes = new Map();
    dataset = {};
    className = "";
    textContent = "";
    style = {
      setProperty(name, value) {
        this[name] = value;
      },
    };
    replacements = 0;
    constructor(tag) {
      super();
      this.tagName = tag;
    }
    get classList() {
      return {
        contains: (name) => this.className.split(/\s+/).includes(name),
        add: (name) => {
          if (!this.classList.contains(name)) this.className += ` ${name}`;
        },
        remove: (name) => {
          this.className = this.className
            .split(/\s+/)
            .filter((item) => item !== name)
            .join(" ");
        },
        toggle: (name, enabled) => {
          this.classList[enabled ? "add" : "remove"](name);
        },
      };
    }
    get parentElement() {
      return this.parent;
    }
    get isConnected() {
      return this === doc.body || Boolean(this.parent?.isConnected);
    }
    get childElementCount() {
      return this.children.length;
    }
    get lastElementChild() {
      return this.children.at(-1);
    }
    get offsetWidth() {
      return 200;
    }
    get offsetHeight() {
      return 100;
    }
    appendChild(child) {
      this.insertBefore(child, null);
      return child;
    }
    append(...children) {
      children.forEach((child) => this.appendChild(child));
    }
    insertBefore(child, before) {
      child.remove();
      const index = before ? this.children.indexOf(before) : this.children.length;
      this.children.splice(index, 0, child);
      child.parent = this;
    }
    remove() {
      if (this.parent)
        this.parent.children = this.parent.children.filter((child) => child !== this);
      this.parent = null;
    }
    replaceChildren(...children) {
      this.replacements++;
      for (const child of [...this.children]) child.remove();
      this.append(...children);
    }
    contains(element) {
      return this === element || this.children.some((child) => child.contains(element));
    }
    setAttribute(key, value) {
      this.attributes.set(key, String(value));
    }
    getAttribute(key) {
      return this.attributes.get(key) ?? null;
    }
    hasAttribute(key) {
      return this.attributes.has(key);
    }
    removeAttribute(key) {
      this.attributes.delete(key);
    }
    toggleAttribute(key, enabled) {
      if (enabled) this.setAttribute(key, "");
      else this.removeAttribute(key);
    }
    querySelectorAll(selector) {
      const matches = (element) =>
        selector.startsWith(".")
          ? element.classList.contains(selector.slice(1))
          : selector === '[aria-expanded="true"]'
            ? element.getAttribute("aria-expanded") === "true"
            : selector === "[data-dropdown-action-id]" && Boolean(element.dataset.dropdownActionId);
      return this.children.flatMap((child) => [
        ...(matches(child) ? [child] : []),
        ...child.querySelectorAll(selector),
      ]);
    }
    querySelector(selector) {
      return this.querySelectorAll(selector)[0] ?? null;
    }
    closest(selector) {
      if (selector.startsWith(".") && this.classList.contains(selector.slice(1))) return this;
      return this.parent?.closest(selector) ?? null;
    }
    getBoundingClientRect() {
      return { left: 20, top: 250, bottom: 282, width: 80 };
    }
    matches(selector) {
      // The fixture's focus() calls model keyboard focus unless a test opts out.
      return selector === ":focus-visible" && doc.activeElement === this;
    }
    focus() {
      doc.activeElement = this;
      this.emit("focus");
    }
    blur() {
      if (doc.activeElement === this) doc.activeElement = doc.body;
    }
    click() {
      this.emit("click", { detail: 1 });
    }
  }
  doc.body = new Element("body");
  doc.createElement = (tag) => new Element(tag);
  doc.querySelectorAll = (selector) => doc.body.querySelectorAll(selector);
  doc.getElementById = (id) => {
    const find = (element) =>
      element.id === id ? element : element.children.map(find).find(Boolean);
    return find(doc.body);
  };
  const win = new Target();
  Object.assign(win, { innerWidth: 640, innerHeight: 600, setTimeout, clearTimeout });
  const observers = [];
  const frames = [];
  const intervals = new Map();
  const requests = [];
  let nextInterval = 0;
  let revision = "a";
  let actionsSnapshot = null;
  let discardHandler = () => {};
  let sendHandler = () => {};
  let detail = async () => ({
    name: "PRIMARY",
    s101: { name: "PRIMARY", edition: 1, update: 0 },
    s57: { name: "SECONDARY", edition: 4, update: 0 },
  });
  const json = (value) =>
    new Response(JSON.stringify(value), { headers: { "content-type": "application/json" } });
  const globals = {
    document: doc,
    window: win,
    HTMLElement: Element,
    Node: Element,
    MutationObserver: class {
      constructor(callback) {
        this.callback = callback;
      }
      observe() {
        observers.push(this);
      }
      disconnect() {
        this.closed = true;
      }
    },
    requestAnimationFrame: (callback) => {
      frames.push(callback);
      return frames.length;
    },
    setInterval: (callback, ms) => {
      const id = ++nextInterval;
      intervals.set(id, { callback, ms });
      return id;
    },
    clearInterval: (id) => intervals.delete(id),
    fetch: async (url, options = {}) => {
      requests.push({ url, method: options.method ?? "GET" });
      if (readJobs && url.startsWith("/jobs")) return json(readJobs(url));
      if (url.endsWith("/artifacts")) return json(readArtifacts?.(url) ?? []);
      if (url === "/lookup/productstates")
        return json([{ Id: 11, Name: "Ready" }, { Id: 15, Name: "Error" }, ...diagnosticLookup]);
      if (url.startsWith("/products/workspace/freshness?")) {
        return json([{ datasetName: "PRIMARY", available: true, revision }]);
      }
      if (url === "/products/PRIMARY/status" && actionsSnapshot) {
        const read = (key) =>
          actionsSnapshot[key] ?? actionsSnapshot[key[0].toLowerCase() + key.slice(1)];
        const packageId = read("PackageId");
        return json({
          Data: {
            Package: {
              PackageId: packageId,
              SourceDatasetName: read("SourceDatasetName"),
              Status: read("Status"),
              ErrorMessage: read("ErrorMessage"),
              S101: { DatasetName: "PRIMARY" },
              S57: { DatasetName: "SECONDARY" },
            },
            AvailableActions: read("AvailableActions"),
            PackageControl: {
              ...actionsSnapshot,
              PackageId: packageId,
              ControlVersion: 0,
              RejectedDeliveryIds: read("AvailableActions")?.includes("Acknowledge")
                ? ["71ccb411-30f7-4b58-bb85-4af5f6c9872f"]
                : [],
            },
          },
        });
      }
      if (
        url === "/datasets/PRIMARY/publications?productSpecification=S-101" &&
        options.method === "POST"
      ) {
        sendHandler(options);
        return new Response(
          JSON.stringify({
            jobId: "71ccb411-30f7-4b58-bb85-4af5f6c9872a",
            packageName: "PRIMARY",
            packageId: actionsSnapshot.PackageId,
          }),
          { status: 202, headers: { "content-type": "application/json" } }
        );
      }
      if (url.startsWith("/jobs?active=true&packageName=")) return json([]);
      if (url === "/jobs/71ccb411-30f7-4b58-bb85-4af5f6c9872a") {
        return json({
          JobId: "71ccb411-30f7-4b58-bb85-4af5f6c9872a",
          OperationId: "71ccb411-30f7-4b58-bb85-4af5f6c9872a",
          State: "Succeeded",
          JobType: "PublishDataset",
          PackageName: "PRIMARY",
          PackageId: actionsSnapshot?.PackageId ?? actionsSnapshot?.packageId,
        });
      }
      if (
        url === "/products/PRIMARY/discard?productSpecification=S-101" &&
        options.method === "PUT"
      ) {
        discardHandler();
        return new Response(null, { status: 204 });
      }
      if (url === "/products/PRIMARY/status") {
        return json({ Data: {} });
      }
      assert.equal(
        url,
        "/products/PRIMARY",
        "No old Product or invented package endpoint may be requested"
      );
      assert.equal(options.method, "GET");
      return json(await detail());
    },
  };
  const originals = new Map(
    Object.keys(globals).map((name) => [name, Object.getOwnPropertyDescriptor(globalThis, name)])
  );
  Object.assign(globalThis, globals);
  const source = createDataSourceRegistry().byId.get("s101");
  const graphic = {
    attributes: {
      sourceId: source.id,
      productKey: "PRIMARY",
      productIdentityKey: JSON.stringify([source.id, "PRIMARY"]),
      productType: source.productType,
      datasetName: "PRIMARY",
      hasActivePackage: true,
      workUnitMetadata: {
        members: {
          s101: { datasetName: "PRIMARY", edition: 1, update: 0 },
          s57: { datasetName: "SECONDARY", edition: 4, update: 0 },
        },
      },
      workUnitStatus: {
        workflowStatus: 11,
        members: [
          { key: "s101", datasetName: "PRIMARY", status: 11 },
          { key: "s57", datasetName: "SECONDARY", status: 15 },
        ],
      },
    },
    layer: {
      appSourceDefinition: source,
      appSourceId: source.id,
      appProductType: source.productType,
      customId: source.layerDefinitions[0].id,
    },
  };
  graphic.layer.graphics = [graphic];
  let popup;
  const notify = () => {
    for (const observer of observers) if (!observer.closed) observer.callback();
  };
  const settle = async () => {
    for (let i = 0; i < 3; i++) await new Promise((resolve) => setImmediate(resolve));
  };
  return {
    doc,
    win,
    graphic,
    requests,
    intervals,
    notify,
    settle,
    open() {
      popup = createPopup().content({ graphic });
      doc.body.appendChild(popup);
      notify();
      return popup;
    },
    close() {
      popup?.remove();
      notify();
    },
    frames() {
      for (const callback of frames.splice(0)) callback();
    },
    revision(value) {
      revision = value;
    },
    detail(callback) {
      detail = callback;
    },
    actions(value) {
      actionsSnapshot = value;
    },
    onDiscard(callback) {
      discardHandler = callback;
    },
    onSend(callback) {
      sendHandler = callback;
    },
    destroy() {
      popup?.remove();
      notify();
      for (const action of doc.body.querySelectorAll(".popup-action-bar__action")) {
        disposeActionButton(action);
      }
      for (const [name, descriptor] of originals) {
        if (descriptor) Object.defineProperty(globalThis, name, descriptor);
        else delete globalThis[name];
      }
    },
  };
}

test("completed Discard updates current popup attributes without closing the popup", async () => {
  const h = createHarness();
  let discarded = false;
  const current = {
    name: "PRIMARY",
    s101: { name: "PRIMARY", edition: 1, update: 0 },
    s57: { name: "SECONDARY", edition: 4, update: 0 },
  };
  h.detail(async () => ({
    ...current,
    exports: discarded
      ? []
      : [
          {
            type: "S100",
            datasetName: "PRIMARY",
            edition: 6,
            update: 2,
            status: "Error",
            errorMessage: "Old candidate failure",
          },
        ],
  }));
  h.actions({
    packageId: "71ccb411-30f7-4b58-bb85-4af5f6c9872e",
    sourceDatasetName: "PRIMARY",
    paused: false,
    eligibleMembers: [],
    AvailableActions: ["Pause", "Discard"],
  });
  h.onDiscard(() => {
    discarded = true;
  });
  try {
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    const context = resolveProductContext({ graphic: h.graphic });
    const getColumns = () => createPopupProductMetadataColumns(h.graphic.attributes, context);
    assert.equal(getColumns()[0].item.edition, 6);
    assert.equal(getColumns()[0].item.status, 11);
    assert.equal(getColumns()[0].item.errorMessage, undefined);
    const section = popup.querySelector(".popup-section");
    const discardButton = popup.querySelectorAll(".popup-action-bar__action")[1];
    assert.equal(discardButton.getAttribute("aria-disabled"), "false");
    const confirmation = mountConfirmDialog(h.doc);
    h.win.innerHeight = 330;
    confirmation.card.getBoundingClientRect = () => ({ width: 296, height: 290 });
    confirmation.message.scrollHeight = 350;
    confirmation.message.clientHeight = 214;
    registerConfirmDialog();
    discardButton.click();
    await h.settle();
    assert.equal(confirmation.popover.hidden, false);
    assert.equal(confirmation.title.textContent, "Discard package?");
    assert.equal(confirmation.card.style.top, "28px");
    assert.equal(confirmation.card.dataset.placement, "floating");
    assert.equal(confirmation.message.tabIndex, 0);
    h.win.emit("scroll", { target: confirmation.message });
    assert.equal(confirmation.popover.hidden, false, "reading the message keeps the prompt open");
    h.win.emit("scroll", { target: popup });
    await h.settle();
    assert.equal(confirmation.popover.hidden, true, "scrolling outside the prompt still cancels");
    assert.equal(discarded, false);
    h.frames();
    h.frames();
    discardButton.click();
    await h.settle();
    assert.equal(discarded, false);
    assert.equal(
      h.requests.filter(
        (item) => item.url === "/products/PRIMARY/discard?productSpecification=S-101"
      ).length,
      0
    );
    confirmation.cancelButton.click();
    await h.settle();
    h.frames();
    h.frames();
    assert.equal(discarded, false);
    assert.equal(confirmation.popover.hidden, true);
    assert.equal(
      discardButton.classList.contains("is-visible-focused"),
      false,
      "mouse Cancel restores focus without forcing keyboard-visible focus"
    );
    discardButton.click();
    await h.settle();
    assert.equal(confirmation.popover.hidden, false);
    confirmation.cancelButton.emit("click", { detail: 0 });
    await h.settle();
    h.frames();
    h.frames();
    await h.settle();
    assert.equal(discarded, false);
    assert.equal(confirmation.popover.hidden, true);
    assert.equal(
      discardButton.classList.contains("is-visible-focused"),
      true,
      "keyboard Cancel restores visible focus to the initiating action"
    );
    discardButton.click();
    await h.settle();
    assert.equal(confirmation.popover.hidden, false);
    confirmation.confirmButton.click();
    await h.settle();
    assert.equal(confirmation.popover.hidden, true);
    assert.equal(discarded, true);
    assert.equal(getColumns()[0].item.edition, 1);
    assert.equal(getColumns()[0].item.errorMessage, undefined);
    assert.equal(h.doc.body.contains(popup), true);
    assert.equal(popup.querySelector(".popup-section"), section);
    assert.equal(popup.querySelectorAll(".popup-action-bar__action")[1], discardButton);
    assert.equal(h.requests.filter((item) => item.url === "/products/PRIMARY").length >= 2, true);
    assert.equal(
      h.requests.filter(
        (item) => item.url === "/products/PRIMARY/discard?productSpecification=S-101"
      ).length,
      1
    );
  } finally {
    h.destroy();
  }
});

test("actual popup keeps table, error overlay, selection owner, focus and Tools dropdown during summary refresh", async () => {
  const h = createHarness();
  try {
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    assert.equal(h.intervals.size, 1);
    assert.equal([...h.intervals.values()][0].ms, 10_000);
    const tableSection = popup.querySelector(".popup-section");
    const table = tableSection.children[0];
    const summary = popup.querySelector(".popup-package-workflow");
    assert.equal(popup.children.indexOf(summary) > popup.children.indexOf(tableSection), true);
    assert.equal(summary.children[0].textContent, "Package workflow: Ready");
    const actionBar = popup.querySelector(".popup-action-bar");
    const controls = actionBar.querySelectorAll(".popup-action-bar__action");
    const tools = controls.find((control) => control.dataset.popupActionId === "tools");
    assert.equal(actionBar.querySelector(".popup-action-bar__explanation"), null);
    assert.equal(actionBar.querySelectorAll(".popup-action-bar__row").length, 1);
    assert.equal(controls.length, 4);
    assert.deepEqual(
      controls.map((control) => control.dataset.popupActionId),
      ["package-pause-resume", "package-discard-export", "package-send-accept", "tools"]
    );
    assert.equal(tools.scale, "m");
    assert.equal(tools.hasAttribute("title"), false);
    tools.emit("pointerenter");
    assert.equal(h.doc.body.querySelector(".popup-action-help").textContent, "More actions");
    tools.emit("pointerleave");
    const count = h.requests.filter((request) => !request.url.endsWith("/status")).length;
    for (const action of controls.filter((control) => control !== tools)) {
      assert.equal(action.tagName, "button");
      assert.equal(action.disabled, false);
      assert.equal(action.tabIndex, 0);
      assert.equal(action.getAttribute("aria-disabled"), "true");
      assert.equal(action.children.length, 1);
      assert.equal(action.children[0].tagName, "calcite-icon");
      assert.equal(action.children[0].scale, "m");
      assert.equal(action.hasAttribute("title"), false);
      assert.equal(action.children[0].hasAttribute("title"), false);
      action.emit("pointerenter");
      const hoverHelp = h.doc.body.querySelector(".popup-package-action-help");
      assert.match(hoverHelp.textContent, /Unable to (pause|discard|send)/);
      action.emit("pointerleave");
      assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
      action.focus();
      const keyboardHelp = h.doc.body.querySelector(".popup-package-action-help");
      assert.equal(keyboardHelp.textContent, hoverHelp.textContent);
      assert.equal(action.getAttribute("aria-describedby"), keyboardHelp.id);
      h.doc.emit("keydown", { key: "Escape" });
      assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
      assert.equal(h.doc.activeElement, action);
      action.emit("blur");
      action.click();
      action.emit("keydown", { key: "Enter" });
      action.emit("keydown", { key: " " });
      assert.equal(action.dataset.busy, "false");
    }
    assert.equal(h.requests.filter((request) => !request.url.endsWith("/status")).length, count);

    // Install a real error trigger through a source-owned member observation.
    h.graphic.attributes.workUnitStatus.members[1].errorMessage = "Complete failure detail";
    await refreshOpenProductPopup("PRIMARY");
    const error = tableSection.querySelector(".popup-product-error");
    error.click();
    const overlay = h.doc.body.querySelector(".popup-error-details");
    const retainedTable = tableSection.children[0];
    h.doc.selectionOwner = retainedTable;
    const replacements = tableSection.replacements;
    h.graphic.attributes.workUnitStatus = {
      ...h.graphic.attributes.workUnitStatus,
      workflowStatus: 15,
    };
    await refreshOpenProductPopup("PRIMARY");
    assert.equal(summary.children[0].textContent, "Package workflow: Error");
    assert.equal(tableSection.children[0], retainedTable);
    assert.equal(tableSection.replacements, replacements);
    assert.equal(h.doc.selectionOwner, retainedTable);
    assert.equal(h.doc.body.querySelector(".popup-error-details"), overlay);
    assert.equal(h.doc.activeElement, overlay);
    assert.notEqual(table, retainedTable);
    assert.equal(h.requests.filter((request) => !request.url.endsWith("/status")).length, count);

    tools.emit("keydown", { key: "ArrowDown" });
    h.frames();
    await h.settle();
    const dropdown = h.doc.body.querySelector(".popup-action-dropdown");
    const focused = h.doc.activeElement;
    assert.ok(dropdown);
    assert.ok(["analyze", "review", "history"].includes(focused.dataset.dropdownActionId));
    focused.emit("pointerenter");
    assert.equal(h.doc.body.querySelector(".popup-action-help"), null);
    await refreshOpenProductPopup("PRIMARY");
    assert.equal(h.doc.body.querySelector(".popup-action-dropdown"), dropdown);
    assert.equal(h.doc.activeElement, focused);
    assert.deepEqual(actionBar.querySelectorAll(".popup-action-bar__action"), controls);
    h.doc.emit("keydown", { key: "Escape", target: focused });
    assert.equal(h.doc.body.querySelector(".popup-action-dropdown"), null);
    await h.settle();
    assert.equal(h.doc.activeElement, tools);
  } finally {
    h.destroy();
  }
});

test("Tools keeps disabled reasons and consequential help while visible labels stay quiet", async () => {
  const h = createHarness();
  try {
    const trigger = h.doc.createElement("button");
    h.doc.body.appendChild(trigger);
    let dispatches = 0;
    togglePopupActionDropdown({
      anchorElement: trigger,
      focusFirstItem: true,
      items: [
        { id: "analyze", label: "Analyze" },
        {
          id: "rollback",
          label: "Cancel Export",
          disabled: true,
          disabledReason: "Wait until the current job finishes.",
          onClick: () => assert.fail("Disabled action dispatched"),
        },
        {
          id: "edition",
          label: "Edition",
          helpText: "Create an S-101 Edition candidate.",
          onClick: () => dispatches++,
        },
      ],
    });
    h.frames();
    const [analyze, blocked, edition] = h.doc.body.querySelectorAll(".popup-action-dropdown__item");
    assert.equal(h.doc.activeElement, analyze);
    analyze.emit("pointerenter");
    assert.equal(h.doc.body.querySelector(".popup-action-help"), null);
    assert.equal(blocked.disabled, true);
    assert.equal(blocked.getAttribute("aria-description"), "Wait for current action.");
    blocked.parentElement.emit("pointerenter");
    assert.equal(
      h.doc.body.querySelector(".popup-action-help").textContent,
      "Wait for current action"
    );
    blocked.parentElement.emit("pointerleave");
    assert.equal(h.doc.body.querySelector(".popup-action-help"), null);
    blocked.click();

    h.doc.emit("keydown", { key: "ArrowDown", target: analyze });
    assert.equal(h.doc.activeElement, edition);
    assert.equal(
      h.doc.body.querySelector(".popup-action-help").textContent,
      "Create an S-101 Edition candidate"
    );
    h.doc.emit("keydown", { key: "Enter", target: edition });
    assert.equal(dispatches, 1);
    assert.equal(h.doc.body.querySelector(".popup-action-dropdown"), null);
    assert.equal(h.doc.body.querySelector(".popup-action-help"), null);
    await h.settle();
  } finally {
    closePopupActionDropdown();
    h.destroy();
  }
});

test("actual popup requests source status revalidation after a newer external Product detail", async () => {
  const h = createHarness();
  const observations = [];
  const unregister = registerPopupSourceStatusRefreshHandler((observation) => {
    observations.push(observation);
    return { success: true };
  });
  h.graphic.attributes.workUnitStatus.packageStatus = 4;
  h.detail(async () => ({
    name: "PRIMARY",
    status: 15,
    s101: { name: "PRIMARY", edition: 1, update: 0 },
    s57: { name: "SECONDARY", edition: 4, update: 0 },
    package: {
      sourceDatasetName: "PRIMARY",
      status: 4,
      s101: { datasetName: "PRIMARY", status: 11 },
      s57: { datasetName: "SECONDARY", status: 7 },
    },
    exports: [],
  }));
  try {
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    assert.equal(popup.isConnected, true);
    assert.deepEqual(observations, [{ sourceId: "s101", datasetName: "PRIMARY" }]);
    assert.equal(h.graphic.attributes.workUnitStatus.members[0].status, 11);
    assert.equal(h.graphic.attributes.workUnitStatus.members[1].status, 15);
    assert.equal(h.requests.filter(({ url }) => url === "/products/PRIMARY").length, 1);
  } finally {
    unregister();
    h.destroy();
  }
});

test("closed popup never requests a source reload from a late Product detail", async () => {
  const h = createHarness();
  const observations = [];
  const unregister = registerPopupSourceStatusRefreshHandler((observation) => {
    observations.push(observation);
    return { success: true };
  });
  let finish;
  h.detail(
    () =>
      new Promise((resolve) => {
        finish = resolve;
      })
  );
  try {
    await loadStatuses();
    h.open();
    await h.settle();
    assert.equal(typeof finish, "function");
    h.close();
    finish({
      name: "PRIMARY",
      status: 1,
      package: {
        sourceDatasetName: "PRIMARY",
        status: 0,
        s101: { datasetName: "PRIMARY", status: 1 },
        s57: { datasetName: "SECONDARY", status: 1 },
      },
    });
    await h.settle();
    assert.deepEqual(observations, []);
  } finally {
    unregister();
    h.destroy();
  }
});

test("actual popup rejects stale detail after source publication and after close", async () => {
  const h = createHarness();
  try {
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    let finish;
    h.revision("b");
    h.detail(
      () =>
        new Promise((resolve) => {
          finish = resolve;
        })
    );
    [...h.intervals.values()][0].callback();
    await h.settle();
    assert.equal(typeof finish, "function");
    h.graphic.attributes.workUnitStatus.workflowStatus = 15;
    h.graphic.attributes.workUnitMetadata.members.s101.edition = 7;
    await refreshOpenProductPopup("PRIMARY");
    const table = popup.querySelector(".popup-section").children[0];
    const summary = popup.querySelector(".popup-package-workflow");
    finish({
      name: "PRIMARY",
      s101: { name: "PRIMARY", edition: 2 },
      s57: { name: "SECONDARY", edition: 2 },
    });
    await h.settle();
    assert.equal(h.graphic.attributes.workUnitMetadata.members.s101.edition, 7);
    assert.equal(popup.querySelector(".popup-section").children[0], table);
    assert.equal(summary.children[0].textContent, "Package workflow: Error");
    [...h.intervals.values()][0].callback();
    await h.settle();
    const captured = finish;
    h.close();
    assert.equal(h.intervals.size, 0);
    captured({ name: "PRIMARY", s101: { name: "PRIMARY", edition: 99 } });
    await h.settle();
    assert.equal(h.graphic.attributes.workUnitMetadata.members.s101.edition, 7);
    assert.deepEqual(await refreshOpenProductPopup("PRIMARY"), { matched: 0, refreshed: 0 });
    assert.equal(popup.querySelector(".popup-action-bar"), null);
  } finally {
    h.destroy();
  }
});

for (const [name, invalidate] of [
  [
    "source replacement",
    (graphic) => {
      graphic.layer.appSourceDefinition = { ...graphic.layer.appSourceDefinition };
    },
  ],
  [
    "source disable",
    (graphic) => {
      graphic.layer.visible = false;
    },
  ],
  [
    "Graphic removal",
    (graphic) => {
      graphic.layer.graphics = [];
    },
  ],
  [
    "selection identity switch",
    (graphic) => {
      graphic.attributes.productKey = "OTHER";
    },
  ],
  [
    "contradictory member",
    (graphic) => {
      graphic.attributes.workUnitMetadata.members.s57.datasetName = "PRIMARY";
    },
  ],
]) {
  test(`actual popup invalidates presentation and freshness after ${name}`, async () => {
    const h = createHarness();
    try {
      const popup = h.open();
      await h.settle();
      const requestCount = h.requests.filter((request) => !request.url.endsWith("/status")).length;
      const packageAction = popup.querySelectorAll(".popup-action-bar__action")[0];
      packageAction.focus();
      assert.ok(h.doc.body.querySelector(".popup-package-action-help"));
      const tools = popup
        .querySelectorAll(".popup-action-bar__action")
        .find((action) => action.dataset.popupActionId === "tools");
      invalidate(h.graphic);
      tools.click();
      assert.equal(h.doc.body.querySelector(".popup-action-dropdown"), null);
      await refreshOpenProductPopup("PRIMARY");
      assert.equal(popup.childElementCount, 0);
      assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
      packageAction.emit("pointerenter");
      packageAction.click();
      assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
      tools.click();
      assert.equal(h.doc.body.querySelector(".popup-action-dropdown"), null);
      assert.equal(h.intervals.size, 0);
      assert.deepEqual(await refreshOpenProductPopup("PRIMARY"), { matched: 0, refreshed: 0 });
      assert.equal(
        h.requests.filter((request) => !request.url.endsWith("/status")).length,
        requestCount
      );
    } finally {
      h.destroy();
    }
  });
}

test("future Pause/Resume fixture updates the same host without a callback, loading or focus transfer", () => {
  const h = createHarness();
  try {
    const context = resolveProductContext({ graphic: h.graphic });
    const model = (paused) =>
      createPackagePopupPresentation({
        productContext: context,
        attributes: h.graphic.attributes,
        workflowPresentation: {
          verified: true,
          identityKey: context.identityKey,
          paused,
          primaryAction: "send",
        },
      });
    const action = createActionButton(model(false).actions[0]);
    h.doc.body.appendChild(action);
    action.focus();
    const help = h.doc.body.querySelector(".popup-package-action-help");
    assert.equal(help.textContent, "Unable to pause this package right now");
    action.setAttribute("title", "Obsolete Pause tooltip");
    assert.equal(updateActionButton(action, model(true).actions[0]), true);
    assert.equal(action.getAttribute("aria-label"), "Resume");
    assert.equal(action.children[0].icon, "play");
    assert.equal(action.children[0].scale, "m");
    assert.equal(action.hasAttribute("title"), false);
    assert.equal(h.doc.body.querySelector(".popup-package-action-help"), help);
    assert.equal(help.textContent, "Unable to resume this package right now");
    assert.equal(h.doc.body.querySelectorAll(".popup-package-action-help").length, 1);
    assert.equal(action.dataset.popupActionId, "package-pause-resume");
    assert.equal(h.doc.activeElement, action);
    assert.equal(updateActionButton(action, model(true).actions[0]), false);
    action.click();
    assert.equal(action.dataset.busy, "false");
    assert.equal(h.requests.length, 0);
  } finally {
    h.destroy();
  }
});

test("shared Send/Accept updates accessible name, icon and help without replacing the focused control", async () => {
  const h = createHarness();
  try {
    const context = resolveProductContext({ graphic: h.graphic });
    const model = (primaryAction) =>
      createPackagePopupPresentation({
        productContext: context,
        attributes: h.graphic.attributes,
        workflowPresentation: {
          verified: true,
          identityKey: context.identityKey,
          paused: false,
          primaryAction,
        },
      });
    const button = createActionButton(model("send").actions[2]);
    h.doc.body.appendChild(button);
    button.focus();
    button.classList.add("is-visible-focused");
    const help = h.doc.body.querySelector(".popup-package-action-help");
    assert.ok(help);
    assert.equal(updateActionButton(button, model("accept").actions[2]), true);
    assert.equal(button.dataset.popupActionId, "package-send-accept");
    assert.equal(button.getAttribute("aria-label"), "Accept");
    assert.equal(button.children[0].icon, "check");
    assert.equal(button.hasAttribute("title"), false);
    assert.equal(button.children[0].scale, "m");
    assert.equal(button.classList.contains("is-visible-focused"), true);
    assert.equal(h.doc.activeElement, button);
    assert.equal(h.doc.body.querySelector(".popup-package-action-help"), help);
    assert.equal(help.textContent, "Unable to accept this package right now");
    assert.equal(h.doc.body.querySelectorAll(".popup-package-action-help").length, 1);
    assert.equal(updateActionButton(button, model("accept").actions[2]), false);
    for (let i = 0; i < 3; i++) {
      button.click();
      button.emit("keydown", { key: "Enter" });
      button.emit("keydown", { key: " " });
    }
    assert.equal(h.requests.length, 0);
    // A forged config cannot install a handler in the dedicated unavailable renderer.
    updateActionButton(button, {
      ...model("send").actions[2],
      disabled: false,
      onClick: () => assert.fail("Mutation callback"),
    });
    button.click();
    assert.equal(button.getAttribute("aria-disabled"), "true");
    assert.equal(button.dataset.busy, "false");
    h.doc.emit("keydown", { key: "Escape" });
    assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
    assert.equal(h.doc.activeElement, button);
    assert.equal(h.requests.length, 0);
  } finally {
    h.destroy();
  }
});

test("actual popup preserves focused package icon and its tooltip during refresh, then cleans help on close", async () => {
  const h = createHarness();
  try {
    const popup = h.open();
    await h.settle();
    const button = popup.querySelectorAll(".popup-action-bar__action")[2];
    button.focus();
    const help = h.doc.body.querySelector(".popup-package-action-help");
    const requests = h.requests.filter((request) => !request.url.endsWith("/status")).length;
    for (const action of popup.querySelectorAll(".popup-action-bar__action").slice(0, 3)) {
      action.setAttribute("title", "Obsolete tooltip before popup refresh");
    }
    await refreshOpenProductPopup("PRIMARY");
    await refreshOpenProductPopup("PRIMARY");
    assert.equal(popup.querySelectorAll(".popup-action-bar__action")[2], button);
    assert.equal(h.doc.activeElement, button);
    assert.equal(h.doc.body.querySelector(".popup-package-action-help"), help);
    assert.equal(h.doc.body.querySelectorAll(".popup-package-action-help").length, 1);
    assert.equal(popup.querySelectorAll(".popup-action-bar__action").length, 4);
    for (const action of popup.querySelectorAll(".popup-action-bar__action").slice(0, 3)) {
      assert.equal(action.hasAttribute("title"), false);
      assert.equal(action.children[0].scale, "m");
    }
    assert.equal(h.requests.filter((request) => !request.url.endsWith("/status")).length, requests);
    h.close();
    assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
    button.emit("pointerenter");
    button.click();
    assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
    assert.equal(h.intervals.size, 0);
    assert.equal(h.requests.filter((request) => !request.url.endsWith("/status")).length, requests);
  } finally {
    h.destroy();
  }
});

test("package help is pointer-transparent and Escape removes its transient listeners without moving focus", async () => {
  const h = createHarness();
  try {
    const popup = h.open();
    await h.settle();
    const button = popup.querySelectorAll(".popup-action-bar__action")[0];
    button.emit("pointerenter");
    const help = h.doc.body.querySelector(".popup-package-action-help");
    assert.equal(help.listeners.get("pointerenter")?.size ?? 0, 0);
    button.emit("pointerleave", { relatedTarget: help });
    assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
    button.focus();
    assert.equal(h.doc.listeners.get("scroll")?.size, 1);
    h.doc.emit("keydown", { key: "Escape" });
    assert.equal(h.doc.listeners.get("scroll")?.size, 0);
    assert.equal(h.doc.activeElement, button);
    button.emit("blur");
    button.focus();
    h.close();
    assert.equal(h.doc.listeners.get("scroll")?.size, 0);
    assert.equal(h.doc.body.querySelector(".popup-package-action-help"), null);
  } finally {
    h.destroy();
  }
});

test("package sizing uses compact square surfaces and a non-wrapping row with local narrow-width overflow", async () => {
  const { readFile } = await import("node:fs/promises");
  const css = await readFile(new URL("../../../styles/popup.css", import.meta.url), "utf8");
  const row = css.match(/\.popup-action-bar--unified \.popup-action-bar__row\s*\{([^}]+)\}/)?.[1];
  assert.ok(row);
  assert.match(row, /flex-wrap:\s*nowrap/);
  assert.match(row, /overflow-x:\s*auto/);
  assert.doesNotMatch(row, /flex-wrap:\s*wrap\s*;/);
  assert.match(row, /min-height:\s*40px\s*;/);
  const surface = css.match(
    /\.popup-action-bar--unified \.popup-action-bar__action--workflow\s*\{([^}]+)\}/
  )?.[1];
  assert.ok(surface);
  assert.match(surface, /flex:\s*0 0 40px\s*;/);
  assert.match(surface, /\bwidth:\s*40px\s*;/);
  assert.match(surface, /\bheight:\s*40px\s*;/);
  assert.match(surface, /min-height:\s*40px\s*;/);
  assert.match(surface, /padding:\s*0\s*;/);
  assert.match(
    css,
    /\.popup-action-bar__action\[data-popup-action-id="tools"\]\s*\{\s*margin-inline-start:\s*auto\s*;/
  );
});

test("Tools stays inside a short viewport and Escape restores the anchor without dispatching", async () => {
  const h = createHarness();
  try {
    const popup = h.open();
    await h.settle();
    h.win.innerWidth = 240;
    h.win.innerHeight = 330;
    const tools = popup.querySelectorAll(".popup-action-bar__action").at(-1);
    tools.getBoundingClientRect = () => ({ left: 200, top: 250, bottom: 290, width: 40 });
    const requestCount = h.requests.length;

    tools.emit("keydown", { key: "ArrowDown" });
    h.frames();
    const menu = h.doc.body.querySelector(".popup-action-dropdown");
    const left = Number.parseFloat(menu.style.left);
    const top = Number.parseFloat(menu.style.top);
    assert.ok(left >= 8 && left + menu.offsetWidth <= h.win.innerWidth - 8);
    assert.ok(top >= 8 && top + menu.offsetHeight < tools.getBoundingClientRect().top);
    assert.equal(h.doc.activeElement.dataset.dropdownActionId, "analyze");
    h.doc.emit("keydown", { key: "Escape", target: h.doc.activeElement });
    await h.settle();
    assert.equal(h.doc.body.querySelector(".popup-action-dropdown"), null);
    assert.equal(h.doc.activeElement, tools);
    assert.equal(h.requests.length, requestCount);
  } finally {
    h.destroy();
  }
});

test("package controls remove obsolete native titles during unchanged and forced reconciliation without duplicating help", () => {
  const h = createHarness();
  try {
    const context = resolveProductContext({ graphic: h.graphic });
    const configs = createPackagePopupPresentation({
      productContext: context,
      attributes: h.graphic.attributes,
    }).actions;
    for (const config of configs) {
      const button = createActionButton(config);
      h.doc.body.appendChild(button);
      assert.equal(button.hasAttribute("title"), false);
      button.emit("pointerenter");
      button.focus();
      const help = h.doc.body.querySelector(".popup-package-action-help");
      assert.equal(help.textContent, `Unable to ${config.operation} this package right now`);
      for (const force of [false, false, true]) {
        button.setAttribute("title", "Obsolete native tooltip");
        assert.equal(updateActionButton(button, config, { force }), true);
        assert.equal(button.hasAttribute("title"), false);
        assert.equal(h.doc.activeElement, button);
        assert.equal(h.doc.body.querySelector(".popup-package-action-help"), help);
        button.emit("pointerenter");
        button.emit("focus");
        assert.equal(h.doc.body.querySelectorAll(".popup-package-action-help").length, 1);
      }
      assert.equal(updateActionButton(button, config), false);
      h.doc.emit("keydown", { key: "Escape" });
      assert.equal(h.doc.body.querySelectorAll(".popup-package-action-help").length, 0);
      assert.equal(h.doc.activeElement, button);
      button.emit("blur");
      button.emit("pointerleave");
      disposeActionButton(button);
      button.emit("pointerenter");
      button.click();
      assert.equal(h.doc.body.querySelectorAll(".popup-package-action-help").length, 0);
    }
    assert.equal(h.requests.length, 0);
  } finally {
    h.destroy();
  }
});

test("ordinary Product controls retain Calcite sizing and use the shared popup tooltip", () => {
  const h = createHarness();
  try {
    const config = {
      id: "freeze-feature",
      label: "Freeze",
      icon: "lock",
      disabled: true,
      disabledReason: "Product operation unavailable.",
    };
    const action = createActionButton(config);
    h.doc.body.appendChild(action);
    assert.equal(action.tagName, "calcite-action");
    assert.equal(action.scale, "m");
    assert.equal(action.disabled, true);
    assert.equal(action.hasAttribute("title"), false);
    action.emit("pointerenter");
    const help = h.doc.body.querySelector(".popup-action-help");
    assert.equal(help.textContent, "Action currently unavailable");
    assert.equal(
      updateActionButton(action, { ...config, disabledReason: "Updated Product explanation." }),
      true
    );
    assert.equal(action.hasAttribute("title"), false);
    assert.equal(h.doc.body.querySelector(".popup-action-help"), help);
    assert.equal(help.textContent, "Action currently unavailable");
    action.click();
    assert.equal(h.requests.length, 0);
    action.emit("pointerleave");
    assert.equal(h.doc.body.querySelectorAll(".popup-action-help").length, 0);
  } finally {
    h.destroy();
  }
});

test("standalone Product with no active package does not probe package actions", async () => {
  const h = createHarness();
  try {
    h.graphic.attributes.hasActivePackage = false;
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    assert.equal(
      h.requests.some(({ url }) => url.endsWith("/status")),
      false
    );
  } finally {
    h.destroy();
  }
});

test("PascalCase AvailableActions from product status enables the actual popup Send button", async () => {
  const h = createHarness();
  h.actions({
    PackageId: "f2fa2ec0-3fe9-4dae-b2d4-bc9c44d518bd",
    SourceDatasetName: "PRIMARY",
    Paused: false,
    ControlVersion: null,
    EligibleMembers: [
      { Key: "s101", DatasetName: "PRIMARY" },
      { Key: "s57", DatasetName: "SECONDARY" },
    ],
    RestrictionCode: null,
    Status: 2,
    BuiltAtUtc: "2026-11-11T13:22:30.53Z",
    ErrorMessage: null,
    AvailableActions: ["Pause", "Discard", "Publish"],
  });
  try {
    const popup = h.open();
    await h.settle();
    const button = popup
      .querySelectorAll(".popup-action-bar__action")
      .find((item) => item.dataset.popupActionId === "package-send-accept");
    assert.equal(button.getAttribute("aria-disabled"), "false");
    assert.equal(button.getAttribute("aria-label"), "Send (2)");
    let sent = 0;
    h.onSend((options) => {
      sent++;
      assert.deepEqual(JSON.parse(options.body), {
        packageId: "f2fa2ec0-3fe9-4dae-b2d4-bc9c44d518bd",
      });
      h.actions({
        PackageId: "f2fa2ec0-3fe9-4dae-b2d4-bc9c44d518bd",
        SourceDatasetName: "PRIMARY",
        Paused: false,
        EligibleMembers: [],
        AvailableActions: [],
      });
    });
    button.click();
    button.click();
    await h.settle();
    assert.equal(sent, 1);
    assert.equal(button.getAttribute("aria-disabled"), "true");
    assert.equal(popup.querySelector(".popup-job-row"), null);
    assert.ok(h.requests.some(({ url }) => url === "/jobs/71ccb411-30f7-4b58-bb85-4af5f6c9872a"));
  } finally {
    h.destroy();
  }
});

test("refreshing an open popup reloads AvailableActions even when member metadata is unchanged", async () => {
  const h = createHarness();
  const state = {
    PackageId: "f2fa2ec0-3fe9-4dae-b2d4-bc9c44d518bd",
    SourceDatasetName: "PRIMARY",
    Paused: false,
    AvailableActions: ["Pause", "Discard"],
    EligibleMembers: [
      { Key: "s101", DatasetName: "PRIMARY" },
      { Key: "s57", DatasetName: "SECONDARY" },
    ],
    Status: 2,
  };
  h.actions(state);
  try {
    const popup = h.open();
    await h.settle();
    const button = popup
      .querySelectorAll(".popup-action-bar__action")
      .find((item) => item.dataset.popupActionId === "package-send-accept");
    assert.equal(button.getAttribute("aria-disabled"), "true");
    button.focus();
    h.actions({ ...state, AvailableActions: ["Pause", "Discard", "Publish"] });
    await refreshOpenProductPopup("PRIMARY");
    await h.settle();
    assert.equal(button.getAttribute("aria-disabled"), "false");
    assert.equal(h.doc.activeElement, button);
    assert.equal(
      popup.querySelectorAll(".popup-action-bar__action")[2],
      button,
      "permission refresh retains the existing focused control"
    );
  } finally {
    h.destroy();
  }
});
test("Acknowledge switches the same focused popup action between Send and Accept", async () => {
  const h = createHarness();
  const snapshot = {
    packageId: "71ccb411-30f7-4b58-bb85-4af5f6c9872e",
    sourceDatasetName: "PRIMARY",
    paused: false,
    AvailableActions: ["Acknowledge"],
    status: 4,
    eligibleMembers: [],
  };
  h.actions(snapshot);
  try {
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    const buttons = popup.querySelectorAll(".popup-action-bar__action");
    assert.deepEqual(
      buttons.map((button) => button.dataset.popupActionId),
      ["package-pause-resume", "package-discard-export", "package-send-accept", "tools"]
    );
    const accept = buttons[2];
    assert.equal(accept.getAttribute("aria-disabled"), "false");
    assert.equal(accept.getAttribute("aria-label"), "Accept");
    const section = popup.querySelector(".popup-section");
    accept.focus();
    h.actions({ ...snapshot, AvailableActions: [] });
    await refreshOpenProductPopup("PRIMARY");
    await h.settle();
    assert.equal(popup.querySelector(".popup-section"), section);
    assert.equal(popup.querySelectorAll(".popup-action-bar__action")[2], accept);
    assert.equal(accept.getAttribute("aria-disabled"), "true");
    assert.equal(accept.getAttribute("aria-label"), "Send (2)");
    assert.equal(h.doc.activeElement, accept);
    assert.equal(
      h.requests.some((request) => request.url.endsWith("/discard")),
      false
    );
  } finally {
    h.destroy();
  }
});

test("current popup diagnostics can clear and return without granting Send or changing report ownership", async () => {
  const h = createHarness();
  h.graphic.attributes.workUnitStatus.packageStatus = 4;
  h.graphic.attributes.workUnitStatus.members[1].errorMessage = "Current S-57 failure";
  const artifactId = "22222222-2222-4222-8222-222222222222";
  const report = {
    id: artifactId,
    fileName: "validation.txt",
    url: `/artifact/${artifactId}/download`,
  };
  h.detail(async () => ({
    name: "PRIMARY",
    s101: { name: "PRIMARY" },
    s57: { name: "SECONDARY" },
    exports: [
      {
        type: "S57",
        name: "SECONDARY",
        status: 15,
        errorMessage: "Old overlay failure",
        edition: 6,
        validationArtifacts: [report],
      },
    ],
  }));
  h.actions({
    packageId: "71ccb411-30f7-4b58-bb85-4af5f6c9872e",
    sourceDatasetName: "PRIMARY",
    paused: false,
    status: 4,
    eligibleMembers: [],
    AvailableActions: ["Pause", "Discard"],
  });
  try {
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    const section = popup.querySelector(".popup-section");
    const statusCells = () =>
      section
        .querySelector(".popup-product-table")
        .children[1].children.find((row) => row.children[0].textContent === "Status").children;
    const actions = () => popup.querySelectorAll(".popup-action-bar__action");
    const controls = actions();
    const availability = () => actions().map((button) => button.getAttribute("aria-disabled"));
    assert.deepEqual(availability(), ["false", "false", "true", null]);

    const error = statusCells()[2].querySelector(".popup-product-error");
    assert.equal(error.textContent, "Error");
    error.click();
    assert.equal(
      h.doc.body.querySelector(".popup-error-details__text").textContent,
      "Current S-57 failure"
    );
    const reportLink = () => section.querySelector(".popup-validation-file__actions").children[0];
    assert.ok(reportLink().href.endsWith(report.url));

    const { exportMetadata, ...sourceAttributes } = h.graphic.attributes;
    assert.ok(exportMetadata);
    h.graphic.attributes = {
      ...sourceAttributes,
      workUnitStatus: {
        ...sourceAttributes.workUnitStatus,
        members: [
          sourceAttributes.workUnitStatus.members[0],
          { key: "s57", datasetName: "SECONDARY", status: 99, errorMessage: null },
        ],
      },
    };
    await refreshOpenProductPopup("PRIMARY");
    await h.settle();
    assert.equal(statusCells()[2].textContent, "Unknown");
    assert.equal(statusCells()[2].querySelector(".popup-product-error"), null);
    assert.equal(h.doc.body.querySelector(".popup-error-details"), null);
    assert.equal(h.doc.activeElement, section);
    assert.ok(reportLink().href.endsWith(report.url));

    h.graphic.attributes.workUnitStatus.members[1] = {
      key: "s57",
      datasetName: "SECONDARY",
      status: 15,
      errorMessage: "New S-57 failure",
    };
    await refreshOpenProductPopup("PRIMARY");
    await h.settle();
    const restored = statusCells()[2].querySelector(".popup-product-error");
    restored.click();
    assert.equal(
      h.doc.body.querySelector(".popup-error-details__text").textContent,
      "New S-57 failure"
    );
    assert.ok(reportLink().href.endsWith(report.url));
    assert.deepEqual(actions(), controls);
    assert.deepEqual(availability(), ["false", "false", "true", null]);
    controls[2].click();
    assert.equal(
      h.requests.some(({ method }) => method === "POST"),
      false
    );
  } finally {
    h.destroy();
  }
});

test("actual popup distinguishes nonfailure status details from verified member errors", async () => {
  const h = createHarness({
    diagnosticLookup: [
      { Id: 5, Name: "Hold" },
      { Id: 6, Name: "In Transit" },
      { Id: 7, Name: "Rejected" },
    ],
  });
  try {
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    const getMemberStatus = () =>
      popup
        .querySelector(".popup-product-table")
        .children[1].children.find((row) => row.children[0].textContent === "Status").children[2];

    for (const [status, message, label, isError] of [
      [6, "<b>Delivery uncertain</b>", "In Transit", false],
      [7, "Rejected by IC-ENC", "Rejected", true],
      [15, "Validation failed", "Error", true],
      [5, "Awaiting operator", "Hold", false],
      [99, "Public source diagnostic", "Unknown", false],
      [null, null, "Unknown", false],
    ]) {
      Object.assign(h.graphic.attributes.workUnitStatus.members[1], {
        status,
        errorMessage: message,
      });
      await refreshOpenProductPopup("PRIMARY");
      await h.settle();
      const cell = getMemberStatus();
      const trigger = cell.querySelector(".popup-product-error");
      if (!message) {
        assert.equal(cell.textContent, label);
        assert.equal(trigger, null);
        continue;
      }
      assert.equal(trigger.textContent, label);
      assert.equal(
        trigger.getAttribute("aria-label"),
        isError ? "S-57: show full error" : `S-57: ${label}. Show status details`
      );
      trigger.focus();
      const dialog = h.doc.body.querySelector(".popup-error-details");
      assert.equal(
        dialog.getAttribute("aria-label"),
        isError ? "S-57 error details" : "S-57 status details"
      );
      assert.equal(dialog.querySelector(".popup-error-details__text").textContent, message);
      trigger.click();
      h.doc.emit("keydown", { key: "Escape", target: dialog });
      assert.equal(h.doc.body.querySelector(".popup-error-details"), null);
      assert.equal(h.doc.activeElement, trigger);
    }
  } finally {
    h.destroy();
  }
});

test("Main Map shows activity separately from Idle and preserves unchanged metadata", async () => {
  const h = createHarness();
  try {
    const status = h.graphic.attributes.workUnitStatus;
    status.packageStatus = 0;
    status.members[0].status = 9;
    status.members[1].status = 1;
    const popup = h.open();
    await h.settle();
    const section = popup.querySelector(".popup-section");
    const count = h.requests.length;
    const rows = () => section.children.map((row) => row.children[1]?.textContent);
    assert.deepEqual(rows().slice(0, 2), ["Idle", "In production"]);
    const [packageRow, activityRow] = section.children;
    assert.ok(packageRow.classList.contains("popup-status-summary"));
    assert.ok(activityRow.classList.contains("popup-status-summary"));
    assert.ok(activityRow.children[1].style["--pc-popup-status-background"]);
    assert.notEqual(
      activityRow.children[1].style["--pc-popup-status-background"],
      packageRow.children[1].style["--pc-popup-status-background"]
    );
    const table = section.children[2];
    const tools = popup.querySelector(".popup-action-bar__action");
    tools.focus();
    await refreshOpenProductPopup("PRIMARY");
    assert.equal(section.children[2], table);
    assert.equal(h.doc.activeElement, tools);
    h.graphic.attributes.workUnitStatus.members[0].status = 10;
    await refreshOpenProductPopup("PRIMARY");
    assert.deepEqual(rows().slice(0, 2), ["Idle", "In production"]);
    assert.notEqual(section.children[2], table);
    h.graphic.attributes.workUnitStatus.members[0].status = 13;
    await refreshOpenProductPopup("PRIMARY");
    assert.equal(rows()[0], "Idle");
    assert.equal(rows().includes("In production"), false);
    // Each source publication already refreshes action eligibility once.
    assert.deepEqual(
      h.requests.slice(count),
      Array(3).fill({ url: "/products/PRIMARY/status", method: "GET" })
    );
  } finally {
    h.destroy();
  }
});

test("overlap picker retains Idle marker and distinguishes the producing member", async () => {
  const h = createHarness();
  const layer = h.graphic.layer;
  let cleanup;
  try {
    const status = h.graphic.attributes.workUnitStatus;
    status.packageStatus = 0;
    status.members[1].status = 10;
    h.graphic.attributes.featureKey = "first";
    const second = structuredClone(h.graphic.attributes);
    second.featureKey = "second";
    second.workUnitStatus.members[1].status = 14;
    layer.graphics.push({ layer, attributes: second });
    Object.assign(layer, {
      type: "graphics",
      layerType: "graphics",
      appLayerCapabilities: { supportsOverlapPicker: true },
      appSymbolization: layer.appSourceDefinition.layerDefinitions[0].symbolization,
    });
    registerLayer(layer);
    const handlers = new Map();
    const view = {
      popup: { container: h.doc.body },
      on(name, callback) {
        handlers.set(name, callback);
        return { remove: () => handlers.delete(name) };
      },
      hitTest: async () => ({ results: layer.graphics.map((graphic) => ({ graphic })) }),
      openPopup(options) {
        Object.assign(this.popup, options, { visible: true });
      },
    };
    cleanup = bindOverlapPicker(view);
    await handlers.get("click")({ mapPoint: {} });
    const picker = view.popup.content;
    const subtitles = picker.querySelectorAll(".overlap-picker__subtitle");
    assert.equal(subtitles.length, 2);
    assert.equal(subtitles[0].textContent, "Package status: Idle · Activity: In production");
    assert.equal(subtitles[1].textContent, "Package status: Idle");
    for (const marker of picker.querySelectorAll(".overlap-picker__status-marker")) {
      assert.equal(marker.style.backgroundColor, packageStatusColorConfig[0].outline);
    }
    assert.equal(h.requests.length, 0);
  } finally {
    cleanup?.();
    unregisterLayer(layer);
    h.destroy();
  }
});

test("SevenCs failure stays visible after successful validation job reconciliation", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const job = {
    jobId: "71ccb411-30f7-4b58-bb85-4af5f6c9872a",
    operationId: "110c365f-6320-4465-92a1-7051c9aeb104",
    packageId: "01aa1316-fd99-4911-9772-f53d74ab9bce",
    packageName: "PRIMARY",
    datasetName: "SECONDARY",
    productSpecification: "S-57",
    revisionId: "54c1b019-c741-408a-903c-4c0a6404ed97",
    jobType: "ValidateDataset",
    state: "Running",
  };
  let finished = false;
  const h = createHarness({
    readJobs: (url) => {
      if (url.startsWith("/jobs?")) return finished ? [] : [job];
      assert.equal(url, "/jobs/" + job.jobId);
      return { ...job, state: "Succeeded" };
    },
  });
  try {
    h.actions({
      PackageId: job.packageId,
      SourceDatasetName: "PRIMARY",
      Paused: false,
      AvailableActions: ["Discard"],
    });
    await loadStatuses();
    h.graphic.attributes.workUnitStatus.members[1].errorMessage = "SevenCs validation failed";
    const popup = h.open();
    await h.settle();
    const section = popup.querySelector(".popup-section");
    const memberTable = section.querySelector(".popup-product-table-wrapper");
    assert.equal(section.querySelector(".popup-job-row"), null);
    const error = popup.querySelector(".popup-product-error");
    assert.ok(error);
    error.focus();
    finished = true;
    t.mock.timers.tick(15000);
    await h.settle();
    assert.equal(section.querySelector(".popup-job-row"), null);
    assert.equal(section.querySelector(".popup-product-table-wrapper"), memberTable);
    assert.equal(popup.querySelector(".popup-product-error"), error);
    assert.equal(h.doc.activeElement, error);
    error.click();
    assert.ok(h.doc.body.querySelector(".popup-error-details"));
  } finally {
    h.destroy();
  }
});

test("live S-102 popup requests canonical detail only while connected, excluding fixtures", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const h = createHarness();
  const observations = [];
  const unregister = registerPopupSourceStatusRefreshHandler((observation) => {
    observations.push(observation);
    return { success: true };
  });
  try {
    for (const isDevelopment of [true, false]) {
      const source = createDataSourceRegistry({
        isDevelopment,
        env: { VITE_ENABLE_S102: "true" },
      }).byId.get("s102");
      const layer = {
        appSourceDefinition: source,
        appSourceId: source.id,
        appProductType: source.productType,
        customId: source.layerDefinitions[0].id,
        visible: true,
      };
      const graphic = {
        layer,
        attributes: {
          sourceId: source.id,
          productType: source.productType,
          productKey: "CELL",
          productIdentityKey: JSON.stringify([source.id, "CELL"]),
          datasetName: "CELL",
          packageId: "11111111-1111-1111-1111-111111111111",
          packageLifecycleLabel: "Idle",
        },
      };
      layer.graphics = [graphic];
      const element = createDataSourcePopupTemplate(source).content({ graphic });
      assert.equal(observations.length, 0);
      h.doc.body.appendChild(element);
      h.notify();
      await h.settle();
      if (isDevelopment) {
        assert.equal(observations.length, 0);
      } else {
        assert.equal(element.querySelector(".popup-action-bar"), null);
        assert.deepEqual(observations, [{ sourceId: "s102", datasetName: "CELL" }]);
        t.mock.timers.tick(30_000);
        await h.settle();
        assert.equal(observations.length, 2);
        layer.visible = false;
        t.mock.timers.tick(60_000);
        await h.settle();
        assert.equal(observations.length, 2);
      }
      element.remove();
      h.notify();
    }
    assert.deepEqual(h.requests, []);
  } finally {
    unregister();
    h.destroy();
  }
});

test("canonical ENC popup polls only its package and stops on close", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const h = createHarness();
  const observations = [];
  let pending;
  const unregister = registerPopupSourceStatusRefreshHandler((observation) => {
    observations.push(observation);
    pending = Promise.withResolvers();
    return pending.promise;
  });
  try {
    const attributes = h.graphic.attributes;
    attributes.packageId = "11111111-1111-1111-1111-111111111111";
    attributes.workUnitStatus.lifecycleStatus = "Validating";
    attributes.workUnitStatus.packageStatus = 9;
    h.open();
    await h.settle();
    assert.deepEqual(observations, [{ sourceId: "s101", datasetName: "PRIMARY" }]);
    t.mock.timers.tick(90_000);
    await h.settle();
    assert.equal(observations.length, 1);
    pending.resolve({ success: false });
    await h.settle();
    t.mock.timers.tick(30_000);
    await h.settle();
    assert.equal(observations.length, 2);
    // Closing during an outstanding read cannot restart its timer.
    h.close();
    pending.resolve({ success: true });
    await h.settle();
    t.mock.timers.tick(90_000);
    await h.settle();
    assert.equal(observations.length, 2);
    assert.deepEqual(h.requests, []);
  } finally {
    unregister();
    h.destroy();
  }
});

test("Main Map shows the unbound export issue without active Package actions", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  let overdue = false;
  const h = createHarness({
    readJobs: (url) => {
      if (url !== "/jobs?active=true&packageName=PRIMARY") return [];
      return [
        {
          JobId: "02e30bdf-92c8-4ee9-953d-98326b5b8586",
          OperationId: "3bbc3ab8-ee69-429c-9ebb-0685762aabad",
          JobType: "ExportDataset",
          State: "Pending",
          PackageName: "PRIMARY",
          PackageId: null,
          DatasetName: null,
          ProductSpecification: null,
          RevisionId: null,
          LongPending: overdue,
          CapabilityObservation: "NotRecentlyObserved",
        },
      ];
    },
  });
  try {
    h.graphic.attributes.hasActivePackage = false;
    await loadStatuses();
    const popup = h.open();
    await h.settle();
    assert.equal(popup.querySelector(".popup-job-row"), null);
    overdue = true;
    t.mock.timers.tick(15000);
    await h.settle();
    const issue = popup.querySelector(".popup-job-status");
    assert.equal(issue?.textContent, "Export waiting 5+ min: no recent claim observed");
    assert.equal(issue.getAttribute("role"), "status");
    assert.ok(!h.requests.some(({ url }) => url.endsWith("/status")));
    overdue = false;
    t.mock.timers.tick(15000);
    await h.settle();
    assert.equal(popup.querySelector(".popup-job-row"), null);
    h.close();
    const count = h.requests.filter(({ url }) => url.startsWith("/jobs")).length;
    t.mock.timers.tick(90000);
    await h.settle();
    assert.equal(h.requests.filter(({ url }) => url.startsWith("/jobs")).length, count);
  } finally {
    h.destroy();
  }
});

test("canonical ENC popup dispatches Hold through the existing detail refresh owner", async () => {
  const h = createHarness();
  const packageId = "11111111-1111-1111-1111-111111111111";
  const products = Object.values(h.graphic.attributes.workUnitMetadata.members).map(
    (member, index) => {
      member.productId =
        index === 0
          ? "22222222-2222-2222-2222-222222222222"
          : "33333333-3333-3333-3333-333333333333";
      return {
        productId: member.productId,
        datasetName: member.datasetName,
        productSpecification: index === 0 ? "S-101" : "S-57",
        currentCandidate: null,
      };
    }
  );
  const detail = {
    packageId,
    packageName: "PRIMARY",
    status: "Idle",
    held: false,
    products,
    availableActions: ["Hold"],
  };
  const observations = [];
  const unregister = registerPopupSourceStatusRefreshHandler((observation) => {
    observations.push(observation);
    return { success: true, packageDetail: detail };
  });
  const originalFetch = globalThis.fetch;
  globalThis.fetch = async (url, options) => {
    if (url !== "/packages/PRIMARY/hold") return originalFetch(url, options);
    h.requests.push({ url, method: options.method });
    detail.held = true;
    detail.availableActions = ["Release"];
    return new Response(null, { status: 204 });
  };
  try {
    h.graphic.attributes.packageId = packageId;
    h.graphic.attributes.workUnitStatus.lifecycleStatus = "Idle";
    const popup = h.open();
    await h.settle();
    const hold = popup
      .querySelectorAll(".popup-action-bar__action")
      .find((button) => button.dataset.popupActionId === "package-pause-resume");
    assert.equal(hold.getAttribute("aria-label"), "Hold");
    assert.equal(hold.getAttribute("aria-disabled"), "false");
    hold.click();
    await h.settle();
    assert.deepEqual(
      h.requests.filter(({ method }) => method !== "GET"),
      [{ url: "/packages/PRIMARY/hold", method: "PUT" }]
    );
    assert.equal(
      h.requests.filter(({ url }) => url === "/jobs?active=true&packageName=PRIMARY").length,
      1
    );
    assert.equal(hold.getAttribute("aria-label"), "Release");
    assert.equal(observations.length, 3);
    assert.equal(observations[1].force, true);
    assert.equal(observations[2].force, true);
  } finally {
    unregister();
    h.destroy();
  }
});

test("canonical ENC job warnings update in place without refreshing unchanged detail", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const packageId = "11111111-1111-1111-1111-111111111111";
  const candidateId = "33333333-3333-3333-3333-333333333333";
  const job = {
    jobId: "71ccb411-30f7-4b58-bb85-4af5f6c9872a",
    operationId: "110c365f-6320-4465-92a1-7051c9aeb104",
    packageId,
    packageName: "PRIMARY",
    datasetName: "SECONDARY",
    productSpecification: "S-57",
    candidateId,
    jobType: "ExportDataset",
    state: "Pending",
    longPending: true,
  };
  const artifactId = "55555555-5555-5555-5555-555555555555";
  const artifact = {
    artifactId,
    candidateId,
    kind: "ExchangeSet",
    fileName: "SECONDARY.zip",
    bytes: 42,
    sha256: "a".repeat(64),
    createdAtUtc: "2026-12-17T10:00:00Z",
  };
  let finished = false;
  const h = createHarness({
    readArtifacts: () => [
      artifact,
      { ...artifact, artifactId: packageId, candidateId: packageId, fileName: "OLD.zip" },
    ],
    readJobs: (url) =>
      url.startsWith("/jobs?") ? (finished ? [] : [job]) : { ...job, state: "Succeeded" },
  });
  const products = Object.values(h.graphic.attributes.workUnitMetadata.members).map(
    (member, index) => {
      member.productId =
        index === 0
          ? "22222222-2222-2222-2222-222222222222"
          : "44444444-4444-4444-4444-444444444444";
      return {
        productId: member.productId,
        datasetName: member.datasetName,
        productSpecification: index === 0 ? "S-101" : "S-57",
        currentCandidate:
          index === 0
            ? null
            : {
                candidateId,
                packageId,
                productId: member.productId,
                status: "Exporting",
                deliveries: [],
              },
      };
    }
  );
  const detail = {
    packageId,
    packageName: "PRIMARY",
    status: "Exporting",
    held: false,
    products,
    availableActions: [],
  };
  const observations = [];
  const unregister = registerPopupSourceStatusRefreshHandler((observation) => {
    observations.push(observation);
    return { success: true, packageDetail: detail };
  });
  try {
    h.graphic.attributes.packageId = packageId;
    h.graphic.attributes.workUnitStatus.lifecycleStatus = "Exporting";
    const popup = h.open();
    await h.settle();
    const files = popup.querySelector(".popup-candidate-artifacts");
    assert.ok(files);
    assert.deepEqual(
      files.querySelectorAll(".popup-validation-file__download").map((link) => link.href),
      [`/artifacts/${artifactId}/download`]
    );
    assert.equal(h.requests.filter(({ url }) => url.endsWith("/artifacts")).length, 1);
    const issue = popup.querySelector(".popup-job-status");
    assert.equal(issue?.textContent, "S-57 Export waiting 5+ min");
    const progress = popup.querySelector(".popup-job-progress-row");
    assert.equal(progress?.children[0].textContent, "Job status");
    assert.equal(progress?.children[1].textContent, "S-57 Export queued");
    const table = popup.querySelector(".popup-product-table-wrapper");
    const count = observations.length;
    job.longPending = false;
    t.mock.timers.tick(15000);
    await h.settle();
    assert.equal(popup.querySelector(".popup-job-row"), null);
    assert.equal(observations.length, count);
    assert.equal(popup.querySelector(".popup-candidate-artifacts"), files);
    assert.equal(h.requests.filter(({ url }) => url.endsWith("/artifacts")).length, 1);
    assert.equal(popup.querySelector(".popup-job-progress-row"), progress);
    assert.equal(progress.children[1].textContent, "S-57 Export queued");
    const forcedCount = observations.filter(({ force }) => force).length;
    job.state = "Running";
    t.mock.timers.tick(15000);
    await h.settle();
    assert.equal(popup.querySelector(".popup-job-progress-row"), progress);
    assert.equal(progress.children[1].textContent, "S-57 Export in progress");
    assert.equal(observations.filter(({ force }) => force).length, forcedCount + 1);
    assert.equal(popup.querySelector(".popup-product-table-wrapper"), table);
    assert.equal(h.requests.filter(({ url }) => url.endsWith("/artifacts")).length, 1);
    finished = true;
    t.mock.timers.tick(15000);
    await h.settle();
    assert.ok(observations.some(({ force }) => force));
    assert.equal(popup.querySelector(".popup-job-row"), null);
    assert.equal(popup.querySelector(".popup-job-progress-row"), null);
    assert.equal(h.requests.filter(({ url }) => url.endsWith("/artifacts")).length, 2);
    h.close();
    const requests = h.requests.length;
    t.mock.timers.tick(90000);
    await h.settle();
    assert.equal(h.requests.length, requests);
  } finally {
    unregister();
    h.destroy();
  }
});

test("canonical ENC artifacts render exact member downloads and report actions and retire on candidate removal", async () => {
  const packageId = "11111111-1111-1111-1111-111111111111";
  const reportId = "55555555-5555-5555-5555-555555555555";
  const exchangeId = "66666666-6666-6666-6666-666666666666";
  const candidateIds = [
    "33333333-3333-3333-3333-333333333333",
    "77777777-7777-7777-7777-777777777777",
  ];
  const artifact = {
    bytes: 42,
    sha256: "a".repeat(64),
    createdAtUtc: "2026-12-17T10:00:00Z",
  };
  const h = createHarness({
    readArtifacts: (url) =>
      url.includes("/PRIMARY/")
        ? [
            {
              ...artifact,
              artifactId: packageId,
              candidateId: candidateIds[0],
              kind: "ExchangeSet",
              fileName: "PRIMARY.zip",
            },
            {
              ...artifact,
              artifactId: reportId,
              candidateId: candidateIds[0],
              kind: "ValidationDiagnostic",
              fileName: "PRIMARY.vld",
            },
          ]
        : [
            {
              ...artifact,
              artifactId: exchangeId,
              candidateId: candidateIds[1],
              kind: "ExchangeSet",
              fileName: "SECONDARY.zip",
            },
          ],
  });
  const products = Object.values(h.graphic.attributes.workUnitMetadata.members).map(
    (member, index) => {
      member.productId =
        index === 0
          ? "22222222-2222-2222-2222-222222222222"
          : "44444444-4444-4444-4444-444444444444";
      return {
        productId: member.productId,
        datasetName: member.datasetName,
        productSpecification: index === 0 ? "S-101" : "S-57",
        currentCandidate: {
          candidateId: candidateIds[index],
          packageId,
          productId: member.productId,
          status: "ReadyForDistribution",
          deliveries: [],
        },
      };
    }
  );
  const detail = {
    packageId,
    packageName: "PRIMARY",
    status: "ReadyForDistribution",
    held: false,
    products,
    availableActions: [],
  };
  let skippedReason;
  const unregister = registerPopupSourceStatusRefreshHandler(() =>
    skippedReason
      ? { success: false, reason: skippedReason }
      : { success: true, packageDetail: detail }
  );
  try {
    h.graphic.attributes.packageId = packageId;
    h.graphic.attributes.workUnitStatus.lifecycleStatus = "ReadyForDistribution";
    const popup = h.open();
    await h.settle();
    const files = popup.querySelector(".popup-candidate-artifacts");
    assert.equal(files.children[0].textContent, "Artifacts");
    assert.equal(files.children.length, 3);
    assert.equal(
      files.children[1].children[0].dataset.validationViewerKey,
      `/artifacts/${reportId}/download`
    );
    assert.equal(files.children[1].children[1].children[1].children[0].download, "PRIMARY.zip");
    const menu = files.children[2].querySelector(".popup-artifact-download");
    assert.equal(menu.children[0].textContent, "Download");
    assert.deepEqual(
      files.querySelectorAll(".popup-validation-file__download").map((link) => link.href),
      [`/artifacts/${packageId}/download`, `/artifacts/${exchangeId}/download`]
    );
    const panel = menu.children[1];
    assert.equal(menu.children[0].popoverTargetElement, panel);
    assert.equal(panel.popover, "auto");
    panel.matches = (selector) => selector === ":popover-open" && panel.visible;
    panel.hidePopover = () => {
      panel.visible = false;
      panel.emit("beforetoggle", { newState: "closed" });
    };
    for (const reason of [
      "refresh-in-progress",
      "source-unavailable",
      "superseded",
      "inactive-or-loading",
    ]) {
      skippedReason = reason;
      await refreshOpenProductPopup("PRIMARY");
      await h.settle();
      assert.equal(popup.querySelector(".popup-candidate-artifacts") === files, true, reason);
    }
    skippedReason = undefined;
    panel.visible = true;
    panel.emit("beforetoggle", { newState: "open" });
    assert.equal(panel.style.top, "286px");
    assert.equal(panel.style.width, "352px");
    await refreshOpenProductPopup("PRIMARY");
    await h.settle();
    assert.equal(popup.querySelector(".popup-candidate-artifacts"), files);
    assert.equal(files.children[2].querySelector(".popup-artifact-download"), menu);
    assert.equal(panel.visible, true);
    menu.emit("keydown", { key: "Escape" });
    assert.equal(panel.visible, false);
    menu.children[0].getBoundingClientRect = () => ({ top: 550, bottom: 577, left: 510 });
    panel.emit("beforetoggle", { newState: "open" });
    assert.equal(panel.style.top, "auto");
    assert.equal(panel.style.bottom, "54px");
    assert.equal(panel.style.left, "276px");
    panel.hidePopover();
    assert.equal(h.doc.activeElement, menu.children[0]);
    assert.deepEqual(
      h.requests.filter(({ url }) => url.endsWith("/artifacts")).map(({ url }) => url),
      ["/products/PRIMARY/artifacts", "/products/SECONDARY/artifacts"]
    );
    products[0].currentCandidate = null;
    await refreshOpenProductPopup("PRIMARY");
    await h.settle();
    assert.equal(files.querySelector(".pc-validation-viewer-action"), null);
    assert.equal(files.children[2].querySelector(".popup-artifact-download"), menu);
  } finally {
    unregister();
    h.destroy();
  }
});
