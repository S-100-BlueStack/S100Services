import assert from "node:assert/strict";
import test from "node:test";
import { isSafeDescriptionUrl, renderPackageDescriptions } from "./renderPackageDescriptions.js";

test("HTML description links allow HTTP and HTTPS but reject executable URLs", () => {
  assert.equal(isSafeDescriptionUrl("https://example.com/document"), true);
  assert.equal(isSafeDescriptionUrl("/about", "https://example.com/"), true);
  assert.equal(isSafeDescriptionUrl("mailto:contact@example.com"), true);
  assert.equal(isSafeDescriptionUrl("javascript:alert(1)"), false);
  assert.equal(isSafeDescriptionUrl("data:text/html,<script>alert(1)</script>"), false);
  assert.equal(isSafeDescriptionUrl("vbscript:msgbox(1)"), false);
});

test("A missing Package description language does not manufacture an unspecified label", () => {
  const originalDocument = globalThis.document;
  const makeNode = (tag) => ({
    tagName: tag,
    children: [],
    childNodes: [],
    replaceChildren() {
      this.children = [];
      this.childNodes = [];
    },
    append(...nodes) {
      this.children.push(...nodes);
      this.childNodes.push(...nodes);
    },
    get textContent() {
      return this._textContent ?? "";
    },
    set textContent(value) {
      this._textContent = value;
    },
  });
  globalThis.document = {
    createElement(tag) {
      const node = makeNode(tag);
      if (tag === "template") node.content = { childNodes: [] };
      return node;
    },
    createDocumentFragment: () => makeNode("fragment"),
    createTextNode: (value) => ({ nodeType: 3, textContent: value }),
  };
  try {
    const container = makeNode("div");
    renderPackageDescriptions(container, [
      { language: null, description: "First" },
      { language: "  en  ", description: "Second" },
    ]);
    assert.equal(container.children.length, 2);
    assert.equal(container.children[0].children.length, 1);
    assert.equal(container.children[0].children[0].className, "dc-package-description__body");
    assert.equal(container.children[1].children[0].textContent, "en");
  } finally {
    globalThis.document = originalDocument;
  }
});

test("imported Editor tables scroll within their own sanitized, keyboard-accessible boundary", () => {
  const prior = globalThis.document;
  const makeNode = (tagName, attrs = {}, childNodes = []) => ({
    nodeType: 1,
    tagName: tagName.toUpperCase(),
    attrs,
    childNodes,
    getAttribute(key) {
      return this.attrs[key] ?? null;
    },
    setAttribute(key, value) {
      this.attrs[key] = value;
    },
    append(...children) {
      this.childNodes.push(...children);
    },
    replaceChildren() {
      this.childNodes = [];
    },
  });
  const input = [
    makeNode("p", {}, [{ nodeType: 3, textContent: "Notice text" }]),
    makeNode("table", { class: "position-table injected", onclick: "alert(1)" }, [
      makeNode("tbody", {}, [
        makeNode("tr", {}, [
          makeNode("th", { colspan: "2" }, [{ nodeType: 3, textContent: "Positions" }]),
          makeNode("script", {}, [{ nodeType: 3, textContent: "unsafe" }]),
        ]),
      ]),
    ]),
  ];
  globalThis.document = {
    createElement(tag) {
      const result = makeNode(tag);
      if (tag === "template") result.content = { childNodes: input };
      return result;
    },
    createDocumentFragment: () => makeNode("fragment"),
    createTextNode: (textContent) => ({ nodeType: 3, textContent }),
  };
  try {
    const render = (options) => {
      const root = makeNode("div");
      renderPackageDescriptions(root, [{ description: "formatted source" }], null, options);
      return root.childNodes[0].childNodes[0].childNodes[0].childNodes;
    };
    const [paragraph, wrapper] = render({ scrollTables: true });
    assert.equal(paragraph.tagName, "P");
    assert.equal(wrapper.className, "dc-package-editor__description-table");
    assert.equal(wrapper.tabIndex, 0);
    const [table] = wrapper.childNodes;
    assert.equal(table.tagName, "TABLE");
    assert.equal(table.className, "position-table");
    assert.equal(table.getAttribute("onclick"), null);
    const cells = table.childNodes[0].childNodes[0].childNodes;
    assert.deepEqual(
      cells.map((child) => child.tagName),
      ["TH"]
    );
    assert.equal(cells[0].getAttribute("colspan"), "2");
    assert.equal(
      render()[1].tagName,
      "TABLE",
      "Other Details consumers retain their existing structure"
    );
  } finally {
    globalThis.document = prior;
  }
});
