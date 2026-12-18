import { loadCanonicalHistory } from "../services/canonicalHistory.js";
import assert from "node:assert/strict";
import test from "node:test";
import { readFile } from "node:fs/promises";
import {
  createCompatibilityWorkspaceProductContext,
  createProductContextIdentityAttributes,
  createWorkspaceProductContext,
  registerGraphicProductContext,
} from "../../products/domain/productContext.js";
import { loadPackageHistory } from "../services/packageHistoryLoader.js";
import { fetchProductHistory } from "../api/productHistoryApi.js";
import { openProductHistoryPanel } from "../events/productHistoryEvents.js";
import { createPopupActionGroups } from "../../map/popups/popupActionConfig.js";
import {
  createPackageHarness,
  emptyHistory,
  deferred,
} from "../tests/packageHistoryTestSupport.js";

// Exercise the public owner and real renderers without external component code.
const moduleUrl = (source) =>
  `data:text/javascript;base64,${Buffer.from(source).toString("base64")}`;
const renderer = (
  await readFile(new URL("./productHistoryRenderers.js", import.meta.url), "utf8")
).replace(/import "@esri[^;]+;/, "");
let source = (await readFile(new URL("./productHistoryPanel.js", import.meta.url), "utf8"))
  .replace(/import "@esri[^;]+;/, "")
  .replace(
    /import \{ watch \} from "@arcgis[^;]+;/,
    "const watch = () => { throw new Error('Inject watcher'); };"
  );
source = source.replace(
  /from "(\.[^"]+)"/g,
  (_, path) =>
    `from "${path === "./productHistoryRenderers.js" ? moduleUrl(renderer) : new URL(path, import.meta.url).href}"`
);
const { initProductHistoryPanel } = await import(moduleUrl(source));
class Element extends EventTarget {
  constructor(tag) {
    super();
    this.tagName = tag;
    this.style = {};
    this.children = [];
    this.dataset = {};
    this.attributes = new Map();
    this.hidden = false;
    this.textContent = "";
  }
  get childElementCount() {
    return this.children.length;
  }
  append(...children) {
    this.children.push(...children);
    children.forEach((child) => {
      child.parent = this;
    });
  }
  appendChild(child) {
    this.append(child);
    return child;
  }
  replaceChildren(...children) {
    this.children = [];
    this.append(...children);
  }
  setAttribute(key, value) {
    this.attributes.set(key, String(value));
  }
  getAttribute(key) {
    return this.attributes.get(key);
  }
  toggleAttribute(key, value) {
    if (value) this.setAttribute(key, "");
    else this.attributes.delete(key);
  }
  remove() {
    if (this.parent) this.parent.children = this.parent.children.filter((child) => child !== this);
  }
  querySelector(selector) {
    return walk(this).find((element) => element !== this && element.tagName === selector) ?? null;
  }
}
const walk = (element) => [element, ...element.children.flatMap(walk)];
const text = (element) => [element.textContent, ...element.children.map(text)].join(" ");
const find = (root, name) => walk(root).find((element) => element.className === name);
const settle = () => new Promise((resolve) => setImmediate(resolve));
async function harness(t, options = {}) {
  const h = createPackageHarness();
  if (options.configureRegistry) h.registry = options.configureRegistry(h.registry);
  const context = (await h.workUnitService.resolveWorkUnit(h.names.s101)).product;
  const layer = { appSourceDefinition: h.registry.byId.get("s101"), graphics: [] };
  const graphic = { layer, attributes: createProductContextIdentityAttributes(context) };
  registerGraphicProductContext(graphic, context);
  layer.graphics.push(graphic);
  const oldDocument = globalThis.document,
    oldFrame = globalThis.requestAnimationFrame;
  const doc = new EventTarget();
  doc.body = new Element("body");
  doc.createElement = (tag) => Object.assign(new Element(tag), { ownerDocument: doc });
  doc.createDocumentFragment = () => new Element("fragment");
  globalThis.document = doc;
  const frames = [];
  globalThis.requestAnimationFrame = (callback) => frames.push(callback);
  const watchers = [],
    notices = [],
    calls = [];
  let click;
  const view = {
    popup: { visible: true, selectedFeature: graphic },
    map: { allLayers: [layer] },
    on: (_, callback) => {
      click = callback;
      return { remove() {} };
    },
  };
  const state = { enabled: true, generation: 1 };
  const watchPopup = (read, callback) => {
    const entry = { read, callback, value: read() };
    watchers.push(entry);
    return {
      remove() {
        entry.removed = true;
      },
    };
  };
  const fetchHistory =
    options.fetchHistory ??
    (async (name, args) => {
      calls.push([name, args]);
      return emptyHistory(name);
    });
  const panel = initProductHistoryPanel({
    view,
    registry: h.registry,
    loadCanonical: options.loadCanonical,
    dataSourceController: { getState: () => state },
    watchPopup,
    notifyError: (...args) => notices.push(args),
    fetchHistory,
    loadPackage:
      options.loadPackage ?? ((name, args) => loadPackageHistory(name, { ...h, ...args })),
  });
  const root = doc.body.children[0];
  t.after(() => {
    panel.destroy();
    globalThis.document = oldDocument;
    globalThis.requestAnimationFrame = oldFrame;
  });
  return {
    ...h,
    context,
    graphic,
    layer,
    state,
    panel,
    root,
    view,
    notices,
    calls,
    tick() {
      for (const entry of watchers) {
        const value = entry.read();
        if (!entry.removed && value !== entry.value) {
          entry.value = value;
          entry.callback(value);
        }
      }
    },
    mapClick() {
      click();
      frames.splice(0).forEach((callback) => callback());
    },
  };
}
const pin = (h) => find(h.root, "pc-product-history-panel__pin").dispatchEvent(new Event("click"));

test("one canonical panel, exact ordered sections and independently collapsed real event details", async (t) => {
  const h = await harness(t, {
    fetchHistory: async (name) =>
      emptyHistory(name, {
        events: [
          {
            id: name,
            title: name,
            timestamp: "2026-10-08T08:00:00Z",
            actor: name,
            details: [{ label: "Edition", value: name }],
          },
        ],
      }),
  });
  await h.panel.openHistory(h.names.s101);
  assert.equal(document.body.children.length, 1);
  assert.equal(find(h.root, "pc-product-history-panel__title").textContent, h.names.s101);
  assert.deepEqual(
    walk(h.root)
      .filter((e) => e.className === "pc-product-history-member__heading")
      .map((e) => text(e).trim()),
    [`S-101 · ${h.names.s101}`, `S-57 · ${h.names.s57}`]
  );
  const details = walk(h.root).filter(
    (e) => e.className === "pc-product-history-list__details-panel"
  );
  assert.equal(details.length, 2);
  assert.ok(details.every((e) => e.hidden));
  walk(h.root)
    .find((e) => e.className === "pc-product-history-list__summary")
    .dispatchEvent(new Event("click"));
  assert.equal(details[0].hidden, false);
  assert.equal(details[1].hidden, true);
});
test("package members toggle independently without removing or reordering their events", async (t) => {
  const reads = [];
  const h = await harness(t, {
    fetchHistory: async (name) => {
      reads.push(name);
      return emptyHistory(name, {
        events: [
          {
            id: `${name}-new`,
            title: `${name} latest`,
            timestamp: "2026-10-09T08:00:00Z",
            details: [{ label: "Edition", value: "2" }],
          },
          {
            id: `${name}-old`,
            title: `${name} older`,
            timestamp: "2026-10-08T08:00:00Z",
            details: [],
          },
        ],
      });
    },
  });
  await h.panel.openHistory(h.names.s101);

  const sections = walk(h.root).filter(
    (element) => element.className === "pc-product-history-member"
  );
  assert.equal(sections.length, 2);
  const toggles = sections.map((section) => find(section, "pc-product-history-member__toggle"));
  const contents = sections.map((section) => find(section, "pc-product-history-member__content"));
  assert.deepEqual(reads, [h.names.s101, h.names.s57]);
  assert.deepEqual(
    toggles.map((button) => text(button).trim()),
    [`S-101 · ${h.names.s101}`, `S-57 · ${h.names.s57}`]
  );
  toggles.forEach((button, index) => {
    assert.equal(button.tagName, "button");
    assert.equal(button.type, "button");
    assert.equal(button.getAttribute("aria-expanded"), "true");
    assert.equal(button.getAttribute("aria-controls"), contents[index].id);
    assert.equal(contents[index].hidden, false);
    assert.equal(sections[index].getAttribute("aria-labelledby"), sections[index].children[0].id);
  });
  const originalItems = contents.map((content) =>
    walk(content).filter((element) =>
      element.className?.startsWith("pc-product-history-list__item ")
    )
  );
  assert.deepEqual(
    originalItems.map((items) => items.length),
    [2, 2]
  );
  assert.match(text(originalItems[0][0]), /latest/);
  assert.match(text(originalItems[0][1]), /older/);

  toggles[0].dispatchEvent(new Event("click"));
  assert.equal(toggles[0].getAttribute("aria-expanded"), "false");
  assert.equal(contents[0].hidden, true);
  assert.equal(toggles[0].children[1].icon, "chevron-down");
  assert.equal(contents[1].hidden, false);
  assert.deepEqual(reads, [h.names.s101, h.names.s57]);

  toggles[1].dispatchEvent(new Event("click"));
  assert.equal(contents[0].hidden, true);
  assert.equal(contents[1].hidden, true);
  toggles[0].dispatchEvent(new Event("click"));
  assert.equal(contents[0].hidden, false);
  assert.equal(contents[1].hidden, true);
  assert.equal(toggles[0].children[1].icon, "chevron-up");
  assert.deepEqual(
    contents.map((content) =>
      walk(content).filter((element) =>
        element.className?.startsWith("pc-product-history-list__item ")
      )
    ),
    originalItems
  );
});

test("member toggles retain event detail state and the pinned snapshot", async (t) => {
  const h = await harness(t, {
    fetchHistory: async (name) =>
      emptyHistory(name, {
        events: [
          {
            id: name,
            title: name,
            timestamp: "2026-10-08T08:00:00Z",
            details: [{ label: "Edition", value: "2" }],
          },
        ],
      }),
  });
  await h.panel.openHistory(h.names.s101);
  const section = find(h.root, "pc-product-history-member");
  const toggle = find(section, "pc-product-history-member__toggle");
  const content = find(section, "pc-product-history-member__content");
  const eventButton = find(section, "pc-product-history-list__summary");
  const details = find(section, "pc-product-history-list__details-panel");
  eventButton.dispatchEvent(new Event("click"));
  assert.equal(details.hidden, false);
  toggle.dispatchEvent(new Event("click"));
  assert.equal(content.hidden, true);
  assert.equal(details.hidden, false);
  pin(h);
  h.view.popup.visible = false;
  h.view.popup.selectedFeature = null;
  h.state.enabled = false;
  h.tick();
  assert.equal(h.root.hidden, false);
  assert.equal(content.hidden, true);
  toggle.dispatchEvent(new Event("click"));
  assert.equal(content.hidden, false);
  assert.equal(details.hidden, false);
  assert.equal(h.notices.length, 0);
});

test("a new History request resets only the newly rendered member disclosures", async (t) => {
  const h = await harness(t);
  await h.panel.openHistory(h.names.s101);
  const first = find(h.root, "pc-product-history-member__toggle");
  first.dispatchEvent(new Event("click"));
  assert.equal(first.getAttribute("aria-expanded"), "false");
  await h.panel.openHistory(h.names.s101);
  const second = find(h.root, "pc-product-history-member__toggle");
  assert.notEqual(second, first);
  assert.equal(second.getAttribute("aria-expanded"), "true");
  assert.equal(find(h.root, "pc-product-history-member__content").hidden, false);
  assert.equal(h.root.hidden, false);
});

test("member presentation has visible keyboard focus and truly hidden collapsed content", async () => {
  const css = await readFile(
    new URL("../../../styles/product-history.css", import.meta.url),
    "utf8"
  );
  assert.match(css, /\.pc-product-history-member__toggle:focus-visible\s*\{[^}]*outline:/);
  assert.match(css, /\.pc-product-history-member__content\[hidden\]\s*\{\s*display:\s*none;/);
});

test("actual Tools action captures context and sends one explicit read per member", async (t) => {
  const h = await harness(t);
  createPopupActionGroups({ graphic: h.graphic, productContext: h.context })
    .flat()
    .find((g) => g.id === "tools")
    .items.find((i) => i.id === "history")
    .onClick({ anchorElement: { isConnected: true } });
  await settle();
  assert.deepEqual(
    h.calls.map(([name]) => name),
    [h.names.s101, h.names.s57]
  );
});
test("ordinary compatibility context retains one exact explicit read", async (t) => {
  const h = await harness(t);
  const context = createCompatibilityWorkspaceProductContext("Ordinary");
  await h.panel.openHistory("Ordinary", { source: "external", productContext: context });
  assert.equal(h.calls.length, 1);
  assert.equal(h.calls[0][1].productContext, context);
  assert.equal(walk(h.root).filter((e) => e.className === "pc-product-history-member").length, 0);
});
test("missing explicit source context never uses compatibility fallback", async (t) => {
  const h = await harness(t);
  await h.panel.openHistory("Missing", { source: "external" });
  assert.equal(h.calls.length, 0);
  assert.equal(h.notices.length, 1);
});
for (const end of [
  "close",
  "close-button",
  "destroy",
  "popup-close",
  "unrelated-selection",
  "map-click",
]) {
  test(`${end} revokes pending resolution without resurrection or stale notice`, async (t) => {
    const gate = deferred();
    const h = await harness(t, { loadPackage: () => gate.promise });
    const pending = h.panel.openHistory(h.names.s101);
    if (end === "close") h.panel.close();
    if (end === "close-button")
      find(h.root, "pc-product-history-panel__close").dispatchEvent(new Event("click"));
    if (end === "destroy") h.panel.destroy();
    if (end === "popup-close") {
      h.view.popup.visible = false;
      h.tick();
    }
    if (end === "unrelated-selection") {
      h.view.popup.selectedFeature = null;
      h.tick();
    }
    if (end === "map-click") {
      h.view.popup.visible = false;
      h.mapClick();
    }
    gate.reject(new Error("Obsolete"));
    await pending;
    assert.equal(h.root.hidden, true);
    assert.equal(h.root.attributes.has("aria-busy"), false);
    assert.equal(h.notices.length, 0);
  });
}
for (const sequence of [
  ["A", "B"],
  ["A", "B", "A"],
  ["A", "A", "A"],
]) {
  test(`${sequence.join(" -> ")} rejects all superseded successful and failed reads`, async (t) => {
    const gates = [];
    const h = await harness(t, {
      fetchHistory: () => {
        const gate = deferred();
        gates.push(gate);
        return gate.promise;
      },
    });
    const pending = sequence.map((name) =>
      h.panel.openHistory(name, {
        source: "external",
        productContext: createCompatibilityWorkspaceProductContext(name),
      })
    );
    assert.equal(gates.length, sequence.length);
    gates.at(-1).resolve(emptyHistory(sequence.at(-1)));
    await pending.at(-1);
    const accepted = text(h.root);
    gates
      .slice(0, -1)
      .forEach((gate, i) =>
        i % 2 ? gate.resolve(emptyHistory("Old")) : gate.reject(new Error("Stale"))
      );
    await Promise.all(pending);
    assert.equal(text(h.root), accepted);
    assert.equal(h.notices.length, 0);
  });
}
for (const change of [
  "deactivate",
  "generation",
  "layer-replacement",
  "definition-replacement",
  "graphic-removal",
  "mapping-change",
]) {
  for (const pinned of [false, true]) {
    test(`${change} blocks pending member publication (${pinned ? "pinned" : "unpinned"})`, async (t) => {
      const gate = deferred();
      const h = await harness(t, {
        fetchHistory: async (name) => {
          await gate.promise;
          return emptyHistory(name);
        },
      });
      const pending = h.panel.openHistory(h.names.s101);
      await settle();
      if (pinned) pin(h);
      if (change === "deactivate") h.state.enabled = false;
      if (change === "generation") h.state.generation++;
      if (change === "layer-replacement") h.view.map.allLayers = [];
      if (change === "definition-replacement") h.layer.appSourceDefinition = {};
      if (change === "graphic-removal") h.layer.graphics = [];
      if (change === "mapping-change")
        h.graphic.attributes = { ...h.graphic.attributes, workUnitMetadata: { changed: true } };
      gate.resolve();
      await pending;
      assert.equal(h.root.hidden, true);
      assert.equal(h.notices.length, 0);
    });
  }
}
test("same-identity popup rerender preserves unpinned panel; accepted pinned snapshot survives source removal", async (t) => {
  const h = await harness(t);
  await h.panel.openHistory(h.names.s101);
  const replacement = { layer: h.layer, attributes: h.graphic.attributes };
  registerGraphicProductContext(replacement, h.context);
  h.layer.graphics.push(replacement);
  h.view.popup.selectedFeature = replacement;
  h.tick();
  assert.equal(h.root.hidden, false);
  pin(h);
  const accepted = text(h.root);
  h.view.popup.visible = false;
  h.view.popup.selectedFeature = null;
  h.state.enabled = false;
  h.tick();
  h.mapClick();
  assert.equal(h.root.hidden, false);
  assert.equal(text(h.root), accepted);
});
test("new open supersedes pending pinned content even after original popup closes", async (t) => {
  const gate = deferred();
  const h = await harness(t, { loadPackage: () => gate.promise });
  const pending = h.panel.openHistory(h.names.s101);
  pin(h);
  h.view.popup.visible = false;
  h.view.popup.selectedFeature = null;
  h.tick();
  await h.panel.openHistory("New", {
    source: "external",
    productContext: createCompatibilityWorkspaceProductContext("New"),
  });
  gate.reject(new Error("Old"));
  await pending;
  assert.equal(find(h.root, "pc-product-history-panel__title").textContent, "New");
  assert.equal(h.notices.length, 0);
});
test("obsolete captured popup action cannot borrow another selection", async (t) => {
  const h = await harness(t);
  h.view.popup.selectedFeature = null;
  openProductHistoryPanel(h.names.s101, { productContext: h.context, graphic: h.graphic });
  await settle();
  assert.equal(h.calls.length, 0);
  assert.equal(h.root.hidden, true);
  assert.equal(h.notices.length, 0);
});

for (const state of ["empty", "unavailable", "rejected"]) {
  test(`visible ${state} member state preserves successful sibling summary and notices`, async (t) => {
    let secondary;
    const h = await harness(t, {
      fetchHistory: async (name) => {
        if (name === secondary) {
          if (state === "rejected") throw new Error("Member endpoint failed");
          return emptyHistory(name, {
            endpointAvailable: state !== "unavailable",
            warnings: ["Member note"],
          });
        }
        return emptyHistory(name, {
          events: [
            { id: "event", title: "Own event", timestamp: "2026-10-08T08:00:00Z", details: [] },
          ],
        });
      },
    });
    secondary = h.names.s57;
    await h.panel.openHistory(h.names.s101);
    assert.match(text(h.root), /Own event/);
    assert.match(
      text(h.root),
      state === "rejected"
        ? /Member endpoint failed/
        : state === "empty"
          ? /No historical changes found/
          : /Historical changes are not available yet/
    );
    assert.equal(h.notices.length, 0);
    if (state !== "rejected") assert.match(text(h.root), /Member note/);
  });
}
for (const sequence of [
  ["A", "B"],
  ["A", "B", "A"],
  ["A", "A", "A"],
]) {
  test(`package resolution ${sequence.join(" -> ")} starts no superseded member reads`, async (t) => {
    const gates = [];
    const h = await harness(t, {
      loadPackage: async (name, options) => {
        const gate = deferred();
        gates.push(gate);
        await gate.promise;
        options.assertCurrent();
        await Promise.all(
          [name, `${name} legacy`].map((datasetName) =>
            options.fetchHistory(datasetName, {
              productContext: { ...options.productContext, datasetName },
            })
          )
        );
        options.assertCurrent();
        return {
          datasetName: name,
          workUnit: { kind: "package" },
          members: [
            { label: "S-101", datasetName: name, history: emptyHistory(name) },
            {
              label: "S-57",
              datasetName: `${name} legacy`,
              history: emptyHistory(`${name} legacy`),
            },
          ],
        };
      },
    });
    const pending = sequence.map((name) =>
      h.panel.openHistory(name, {
        source: "external",
        productContext: { ...h.context, datasetName: name },
      })
    );
    gates.at(-1).resolve();
    await pending.at(-1);
    const accepted = text(h.root);
    gates.slice(0, -1).forEach((gate) => gate.resolve());
    await Promise.all(pending);
    assert.equal(text(h.root), accepted);
    assert.equal(h.notices.length, 0);
    assert.equal(h.calls.length, 2);
  });
}
for (const end of ["close", "destroy"]) {
  test(`${end} revokes pending real package member reads`, async (t) => {
    const gate = deferred();
    const h = await harness(t, {
      fetchHistory: async (name) => {
        await gate.promise;
        return emptyHistory(name);
      },
    });
    const pending = h.panel.openHistory(h.names.s101);
    await settle();
    h.panel[end]();
    gate.resolve();
    await pending;
    assert.equal(h.root.hidden, true);
    assert.equal(h.notices.length, 0);
  });
}

test("existing Main-map Escape priority closes and revokes a pending package", async (t) => {
  const gate = deferred();
  const h = await harness(t, { loadPackage: () => gate.promise });
  const initMap = await readFile(new URL("../../../app/initMap.js", import.meta.url), "utf8");
  const keyboardSource = initMap.slice(
    initMap.indexOf("function bindMainMapKeyboardClose("),
    initMap.indexOf("function closePopupDropdownOnly(")
  );
  const keyboard = await import(
    moduleUrl(`
    const closePopupDropdownOnly = () => false;
    const closeNoticePanel = () => false;
    const hasVisibleElement = (selector) => selector === '#product-history-panel' && !document.body.children[0].hidden;
    export ${keyboardSource}
  `)
  );
  const remove = keyboard.bindMainMapKeyboardClose({ view: h.view, productHistoryPanel: h.panel });
  const pending = h.panel.openHistory(h.names.s101);
  const event = new Event("keydown", { cancelable: true });
  Object.defineProperty(event, "key", { value: "Escape" });
  document.dispatchEvent(event);
  remove();
  assert.equal(event.defaultPrevented, true);
  gate.reject(new Error("Obsolete"));
  await pending;
  assert.equal(h.root.hidden, true);
  assert.equal(h.notices.length, 0);
});

test("loading and publication preserve application focus and accessible member landmarks", async (t) => {
  const h = await harness(t);
  const focus = new Element("button");
  document.activeElement = focus;
  await h.panel.openHistory(h.names.s101);
  assert.equal(document.activeElement, focus);
  const members = walk(h.root).filter((e) => e.className === "pc-product-history-member");
  members.forEach((member) =>
    assert.equal(member.getAttribute("aria-labelledby"), member.children[0].id)
  );
  assert.equal(h.root.attributes.has("aria-busy"), false);
});

test("expanding actual History details reveals only that member's public state diagnostic as text", async (t) => {
  const h = await harness(t, {
    fetchHistory: (name) =>
      fetchProductHistory(name, {
        get: async () => ({
          Data: [
            {
              Name: name,
              Status: 15,
              From: "2026-10-08T08:00:00Z",
              ErrorCode: "EXPORT_FAILED",
              ErrorMessage: `<b>${name}</b> failed`,
            },
          ],
        }),
      }),
  });
  await h.panel.openHistory(h.names.s101);
  const panels = walk(h.root).filter(
    (element) => element.className === "pc-product-history-list__details-panel"
  );
  const [first, second] = panels;
  assert.ok(first.hidden && second.hidden);
  find(h.root, "pc-product-history-list__summary").dispatchEvent(new Event("click"));
  assert.equal(first.hidden, false);
  assert.equal(second.hidden, true);
  assert.match(text(first), /Error code EXPORT_FAILED/);
  assert.ok(
    walk(first).some(
      (node) => node.tagName === "dd" && node.textContent === `<b>${h.names.s101}</b> failed`
    )
  );
  assert.ok(!text(first).includes(h.names.s57));
});

for (const [decisionSource, expectedSource] of [
  ["Email", "Decision by email"],
  ["Manual", "Manual decision"],
  ["Simulation", null],
]) {
  test(`each member opts in once and renders a neutral delivery section for ${decisionSource} decisions`, async (t) => {
    const paths = [];
    const deliveryId = "10000000-0000-4000-8000-000000000001";
    const artifactId = "20000000-0000-4000-8000-000000000001";
    const time = "2026-11-25T10:15:00Z";
    const h = await harness(t, {
      fetchHistory: (name, options) =>
        fetchProductHistory(name, {
          ...options,
          get: async (path) => {
            paths.push(path);
            const primary = options.productContext.sourceId === "s101";
            return {
              Data: [],
              Events: [],
              IcEncDeliveries: {
                DatasetName: primary ? name : "Wrong owner",
                ProductSpecification: primary ? "S101" : "S57",
                Availability: "Available",
                HasMore: true,
                Items: [
                  {
                    DeliveryId: deliveryId,
                    Edition: 2,
                    Update: 0,
                    ReservedAtUtc: time,
                    Decision: { Outcome: "Rejected", Source: decisionSource, RecordedAtUtc: time },
                    ReportsAvailability: "Partial",
                    Reports: [
                      {
                        ArtifactId: artifactId,
                        FileName: `report-${artifactId}.DOC`,
                        StoredAtUtc: time,
                        DownloadUrl: `/artifact/${artifactId}/download`,
                        FromDecisionEmail: true,
                      },
                    ],
                  },
                  {
                    DeliveryId: "10000000-0000-4000-8000-000000000002",
                    Edition: 2,
                    Update: 1,
                    ReservedAtUtc: time,
                    TransportStatus: "Delivered",
                    ReportsAvailability: "Available",
                    Reports: [],
                  },
                ],
              },
            };
          },
        }),
    });

    await h.panel.openHistory(h.names.s101, { productContext: h.context, graphic: h.graphic });
    assert.deepEqual(paths, [
      `products/${encodeURIComponent(h.names.s101)}/history?includeIcEncDeliveries=true&specification=S101`,
      `products/${encodeURIComponent(h.names.s57)}/history?includeIcEncDeliveries=true&specification=S57`,
    ]);
    const sections = walk(h.root).filter((e) => e.className === "pc-icenc-history");
    assert.equal(sections.length, 2);
    assert.ok(
      sections.every((section) => section.tagName === "details" && !section.getAttribute("open"))
    );
    assert.match(text(h.root), /No historical changes found/);
    assert.match(text(sections[0]), /Edition 2 \/ Update 0 · Rejected/);
    assert.equal(sections[0].querySelector("summary").textContent, "IC-ENC deliveries");
    assert.match(text(sections[0]), /Delivered · No recorded decision/);
    assert.match(text(sections[0]), /Decision recorded/);
    if (expectedSource) assert.ok(text(sections[0]).includes(expectedSource));
    else
      assert.doesNotMatch(
        text(sections[0]),
        /Decision source unknown|Decision by email|Manual decision/
      );
    assert.equal(/From decision email/.test(text(sections[0])), decisionSource === "Email");
    assert.match(text(sections[0]), /50 most recent delivery attempts/);
    assert.match(text(sections[0]), /Up to 20 reports are shown/);
    assert.match(text(sections[1]), /IC-ENC deliveries could not be loaded/);
    const link = sections[0].querySelector("a");
    assert.ok(link.getAttribute("href").endsWith(`/artifact/${artifactId}/download`));
    const viewer = walk(sections[0]).find((node) => node.textContent === "View report");
    assert.equal(viewer.dataset.icEncReportKey, link.getAttribute("href"));
    assert.ok(!walk(sections[1]).some((node) => node.textContent === "View report"));
    assert.ok(
      walk(sections[0]).some((e) => e.tagName === "time" && e.getAttribute("datetime") === time)
    );
    const presentation = [
      text(sections[0]),
      ...walk(sections[0]).flatMap((e) => [e.getAttribute("aria-label"), e.getAttribute("title")]),
    ].join(" ");
    assert.doesNotMatch(presentation, /\b(live|simulation|demo|preview|debug)\b/i);
    assert.ok(!presentation.includes(deliveryId) && !presentation.includes(artifactId));

    sections[0].setAttribute("open", "");
    assert.equal(sections[0].querySelector("a"), link);
    assert.equal(sections[1].getAttribute("open"), undefined);
    assert.equal(paths.length, 2);
  });
}

test("a registered standalone electronic Product uses one History request and one disclosure", async (t) => {
  const calls = [];
  const name = "Standalone ENC";
  const sourceId = "standalone-electronic";
  const h = await harness(t, {
    configureRegistry(registry) {
      const base = registry.byId.get("s101");
      const standalone = { ...base, id: sourceId, workUnit: null };
      return {
        definitions: [...registry.definitions, standalone],
        byId: new Map([...registry.byId, [sourceId, standalone]]),
      };
    },
    fetchHistory: (dataset, options) =>
      fetchProductHistory(dataset, {
        ...options,
        get: async (path) => {
          calls.push(path);
          return {
            Data: [],
            Events: [],
            IcEncDeliveries: {
              DatasetName: name,
              ProductSpecification: "S101",
              Availability: "Available",
              HasMore: false,
              Items: [],
            },
          };
        },
      }),
  });
  const source = h.registry.byId.get(sourceId);
  const context = createWorkspaceProductContext({
    sourceId,
    datasetName: name,
    productKey: name,
    productType: source.productType,
    capabilities: source.capabilities,
    contentConfiguration: source.contentConfiguration,
    data: { attributes: { productSpecification: "S101" } },
  });
  await h.panel.openHistory(name, { source: "external", productContext: context });
  assert.deepEqual(calls, [
    "products/Standalone%20ENC/history?includeIcEncDeliveries=true&specification=S101",
  ]);
  assert.equal(find(h.root, "pc-product-history-member"), undefined);
  assert.match(text(find(h.root, "pc-icenc-history")), /No IC-ENC deliveries found/);
});

test("canonical Main Map History reads one-member packages and renders each attempt once", async (t) => {
  const packageId = "11111111-1111-1111-1111-111111111111";
  const productId = "22222222-2222-2222-2222-222222222222";
  const candidateId = "33333333-3333-3333-3333-333333333333";
  const artifactId = "44444444-4444-4444-4444-444444444444";
  const calls = [];
  const h = await harness(t, {
    loadCanonical: (name, options) => loadCanonicalHistory(name, { ...options, get }),
  });
  const datasetName = h.names.s101;
  const product = {
    productId,
    datasetName,
    productSpecification: "S-101",
    publishedEdition: 0,
    publishedUpdate: 0,
    status: "Idle",
  };
  h.graphic.attributes = Object.assign({}, h.graphic.attributes, {
    packageId,
    workUnitStatus: { lifecycleStatus: "Idle" },
    workUnitMetadata: { members: { s101: product } },
  });
  const atUtc = "2026-12-01T10:00:00Z";
  const ids = { productId, packageId, candidateId };
  async function get(path, message, { signal }) {
    assert.equal(signal.aborted, false);
    calls.push(path);
    if (path.startsWith("packages/"))
      return {
        packageId,
        packageName: datasetName,
        held: false,
        catalogueConflict: false,
        status: "Idle",
        products: [product],
      };
    if (path.endsWith("/history"))
      return {
        candidates: [
          {
            ...ids,
            edition: 1,
            update: 0,
            outcome: "Superseded",
            deliveries: [
              {
                candidateId,
                deliveryId: "55555555-5555-5555-5555-555555555555",
                jobId: "66666666-6666-6666-6666-666666666666",
                state: "Delivered",
                mode: "Live",
                decision: "Rejected",
                reservedAtUtc: atUtc,
                completedAtUtc: atUtc,
                acknowledgedAtUtc: atUtc,
                reason: "<b>Recheck</b>",
              },
            ],
          },
        ],
        events: [1, 2].map((eventId) => ({
          ...ids,
          eventId,
          atUtc,
          operation: eventId === 1 ? "ExportDataset.Succeeded" : "ValidateDataset.Failed",
          actor: eventId === 1 ? "Operator" : "S-1-5-21-555",
          status: eventId === 1 ? "Validating" : "Error",
        })),
      };
    return [
      {
        artifactId,
        candidateId,
        kind: "ValidationReport",
        fileName: "report.vld",
        bytes: 42,
        sha256: "a".repeat(64),
        createdAtUtc: atUtc,
      },
      {
        artifactId: "77777777-7777-7777-7777-777777777777",
        candidateId,
        kind: "IcEncReport",
        fileName: "report.DOC",
        bytes: 42,
        sha256: "b".repeat(64),
        createdAtUtc: atUtc,
      },
    ];
  }
  await h.panel.openHistory(datasetName);
  assert.deepEqual(h.notices, []);
  const encoded = encodeURIComponent(datasetName);
  assert.deepEqual(calls, [
    `packages/${encoded}`,
    `products/${encoded}/history`,
    `products/${encoded}/artifacts`,
    `packages/${encoded}`,
  ]);
  assert.match(text(h.root), /Operator/);
  assert.match(text(h.root), /Superseded/);
  assert.match(text(h.root), /Validation failed/);
  assert.doesNotMatch(text(h.root), /Production attempts|S-1-5-21|Dataset\.Failed/);
  assert.equal(find(h.root, "pc-product-history-list__details-panel").hidden, false);
  assert.equal(
    walk(h.root).filter((e) => e.className === "pc-product-history-list__body").length,
    1
  );
  const actions = walk(h.root).filter((e) => e.className === "pc-validation-viewer-action");
  assert.equal(actions.length, 2);
  assert.equal(actions[0].dataset.validationViewerKey, `/artifacts/${artifactId}/download`);
  assert.equal(
    actions[1].dataset.icEncReportKey,
    "/artifacts/77777777-7777-7777-7777-777777777777/download"
  );
  assert.equal(actions[1].textContent, "View IC-ENC report");
  const deliveries = find(h.root, "pc-icenc-history");
  assert.match(text(deliveries), /IC-ENC deliveries .*Live · Delivered · Rejected/);
  assert.match(text(deliveries), /<b>Recheck<\/b>/);
  assert.doesNotMatch(text(deliveries), /report.DOC|55555555|66666666|View report/);
  assert.equal(
    walk(deliveries).some((node) => node.tagName === "a"),
    false
  );
  assert.equal(
    walk(h.root).find((node) => node.download === "report.DOC").href,
    actions[1].dataset.icEncReportKey
  );
});

test("closing canonical History aborts its snapshot and discards late results", async (t) => {
  const gate = deferred();
  let signal;
  const h = await harness(t, {
    loadCanonical: (_, options) => {
      signal = options.signal;
      return gate.promise;
    },
  });
  h.graphic.attributes = { ...h.graphic.attributes, workUnitStatus: { lifecycleStatus: "Idle" } };
  const pending = h.panel.openHistory(h.names.s101);
  h.panel.close();
  assert.equal(signal.aborted, true);
  gate.resolve(emptyHistory("Late"));
  await pending;
  assert.equal(h.root.hidden, true);
  assert.doesNotMatch(text(h.root), /Late/);
});
