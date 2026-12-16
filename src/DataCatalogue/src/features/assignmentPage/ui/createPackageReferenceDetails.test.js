import assert from "node:assert/strict";
import test from "node:test";
import { createPackageReferenceDetails } from "./createPackageReferenceDetails.js";

class Element {
  children = [];
  listeners = {};
  append(...nodes) {
    this.children.push(...nodes);
  }
  replaceChildren(...nodes) {
    this.children = nodes;
  }
  setAttribute() {}
  addEventListener(type, fn) {
    this.listeners[type] = fn;
  }
  remove() {}
}
const tick = () => new Promise((resolve) => setImmediate(resolve));

test("one ordered batch per selection; stale reads, missing targets and retired links are safe", async () => {
  const original = globalThis.document;
  globalThis.document = { createElement: () => new Element() };
  try {
    const calls = [];
    const navigation = [];
    const view = createPackageReferenceDetails({
      read(ids, { signal }) {
        return new Promise((resolve) => calls.push({ ids, signal, resolve }));
      },
      navigate(...args) {
        navigation.push(args);
      },
    });
    view.update({ id: "A", referencedPackageIds: ["old"] });
    view.update({ id: "B", referencedPackageIds: ["second", "first", "missing"] });
    view.update({ id: "B", referencedPackageIds: ["second", "first", "missing"] });
    assert.equal(calls.length, 2);
    assert.equal(calls[0].signal.aborted, true);
    calls[1].resolve({
      items: [
        { id: "first", shortId: "F" },
        { id: "second", shortId: "S" },
      ],
      missingPackageIds: ["missing"],
    });
    await tick();
    const [second, first, missing] = view.element.children;
    assert.equal(second.children[0].textContent, "S");
    assert.equal(second.children[0].href, "/assignments/packages/second");
    assert.equal(first.children[0].textContent, "F");
    assert.equal(missing.textContent, "Referenced Package unavailable");
    second.children[0].listeners.click({
      button: 0,
      ctrlKey: true,
      preventDefault: () => assert.fail("modified click"),
    });
    assert.deepEqual(navigation, []);
    let prevented = false;
    second.children[0].listeners.click({
      button: 0,
      preventDefault() {
        prevented = true;
      },
    });
    assert.equal(prevented, true);
    assert.deepEqual(navigation, [["second", "B"]]);
    calls[0].resolve({ items: [{ id: "old", shortId: "OLD" }] });
    await tick();
    assert.equal(view.element.children[0], second);
    view.clear();
    second.children[0].listeners.click({ button: 0, preventDefault() {} });
    assert.equal(navigation.length, 1);
    assert.equal(view.element.hidden, true);
    view.destroy();
  } finally {
    globalThis.document = original;
  }
});
