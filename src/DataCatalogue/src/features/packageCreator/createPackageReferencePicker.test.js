import assert from "node:assert/strict";
import test from "node:test";
import { createPackageReferencePicker } from "./createPackageReferencePicker.js";

class Element {
  children = [];
  listeners = {};
  nodes = new Map();
  value = "";
  querySelector(key) {
    if (!this.nodes.has(key)) this.nodes.set(key, new Element());
    return this.nodes.get(key);
  }
  append(...nodes) {
    this.children.push(...nodes);
  }
  replaceChildren(...nodes) {
    this.children = nodes;
  }
  addEventListener(type, fn) {
    this.listeners[type] = fn;
  }
  setAttribute() {}
  focus() {
    this.focused = true;
  }
  remove() {}
  fire(type) {
    this.listeners[type]?.({ target: this, preventDefault() {} });
  }
}
const tick = () => new Promise((resolve) => setImmediate(resolve));
const item = (id) => ({ id, shortId: id + "-1", title: "Title " + id });
const page = (items, index = 0, total = items.length) => ({
  items,
  page: index,
  pageSize: 25,
  total,
});

function fixture(t) {
  const prior = globalThis.document;
  globalThis.document = { createElement: () => new Element() };
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const calls = [];
  let changes = 0;
  const picker = createPackageReferencePicker({
    read(options) {
      return new Promise((resolve, reject) => calls.push({ ...options, resolve, reject }));
    },
    onChange() {
      changes++;
    },
  });
  t.after(() => {
    picker.destroy();
    globalThis.document = prior;
  });
  picker.sync({ editable: true, visible: true });
  const trigger = picker.element.querySelector("[data-manage]");
  const dialog = picker.dialog;
  const input = dialog.querySelector("input");
  const results = dialog.querySelector("[data-results]");
  const selected = dialog.querySelector("[data-selected]");
  return {
    picker,
    trigger,
    dialog,
    input,
    results,
    selected,
    calls,
    changes: () => changes,
    open() {
      trigger.fire("click");
    },
    close() {
      dialog.fire("calciteDialogBeforeClose");
      dialog.open = false;
      dialog.fire("calciteDialogClose");
    },
    apply() {
      dialog.querySelector("[data-apply]").fire("click");
      dialog.fire("calciteDialogClose");
    },
    cancel() {
      dialog.querySelector("[data-cancel]").fire("click");
      dialog.fire("calciteDialogClose");
    },
    search(value) {
      input.value = value;
      input.fire("input");
    },
    toggle(index, checked = true) {
      const checkbox = results.children[index].children[0];
      checkbox.checked = checked;
      checkbox.fire("change");
    },
  };
}

test("open browses and typing debounces server-side; stale results cannot replace a newer query", async (t) => {
  const f = fixture(t);
  f.open();
  assert.equal(f.calls[0].q, "");
  f.search("old");
  assert.equal(f.calls[0].signal.aborted, true);
  t.mock.timers.tick(299);
  assert.equal(f.calls.length, 1);
  f.search("new");
  t.mock.timers.tick(299);
  assert.equal(f.calls.length, 1);
  t.mock.timers.tick(1);
  assert.equal(f.calls[1].q, "new");
  assert.equal(f.calls[1].pageSize, 25);
  f.calls[1].resolve(page([item("A"), item("B")], 0, 26));
  await tick();
  f.toggle(1);
  f.toggle(0);
  assert.deepEqual(f.picker.ids(), [], "Apply is the only commit");
  assert.equal(f.changes(), 0);
  f.calls[0].resolve(page([item("old")]));
  await tick();
  assert.equal(f.results.children.length, 2);
  f.dialog.querySelector("[data-next]").fire("click");
  assert.equal(f.calls[2].page, 1);
  f.calls[2].resolve(page([item("C")], 1, 26));
  await tick();
  assert.equal(f.selected.children.length, 2);
  f.toggle(0);
  f.apply();
  assert.deepEqual(f.picker.ids(), ["B", "A", "C"]);
  assert.equal(f.changes(), 1);
  assert.equal(f.trigger.focused, true);
});

test("cancel, Escape/close, lock, reset and destroy retire the working draft and obsolete reads", async (t) => {
  const f = fixture(t);
  f.open();
  f.calls[0].resolve(page([item("A"), item("B")]));
  await tick();
  f.toggle(0);
  f.apply();
  f.open();
  f.calls[1].resolve(page([item("A"), item("B")]));
  await tick();
  f.toggle(0, false);
  f.toggle(1);
  f.cancel();
  assert.deepEqual(f.picker.ids(), ["A"]);
  f.open();
  f.calls[2].resolve(page([item("B")]));
  await tick();
  f.toggle(0);
  f.close();
  assert.deepEqual(f.picker.ids(), ["A"]);
  f.open();
  f.search("pending");
  f.picker.sync({ editable: false, visible: true });
  assert.equal(f.calls[3].signal.aborted, true);
  t.mock.timers.tick(300);
  assert.equal(f.calls.length, 4);
  f.dialog.fire("calciteDialogClose");
  assert.deepEqual(f.picker.ids(), ["A"]);
  f.picker.sync({ editable: true, visible: true });
  f.open();
  f.picker.reset();
  assert.deepEqual(f.picker.ids(), []);
  assert.equal(f.calls[4].signal.aborted, true);
  f.calls[4].resolve(page([item("stale")]));
  await tick();
  assert.equal(f.results.children.length, 0);
  f.dialog.fire("calciteDialogClose");
  f.open();
  f.picker.destroy();
  assert.equal(f.calls[5].signal.aborted, true);
  assert.deepEqual(f.picker.ids(), []);
});

test("selection limit is enforced across pages; a failure and retry retain draft order", async (t) => {
  const f = fixture(t);
  f.open();
  for (let index = 0; index < 8; index++) {
    f.calls[index].resolve(
      page(
        Array.from({ length: 25 }, (_, offset) => item(String(index * 25 + offset))),
        index,
        201
      )
    );
    await tick();
    for (let offset = 0; offset < 25; offset++) f.toggle(offset);
    f.dialog.querySelector("[data-next]").fire("click");
  }
  f.calls[8].reject(new Error("offline"));
  await tick();
  assert.match(f.dialog.querySelector("[data-status]").textContent, /offline/);
  assert.equal(f.selected.children.length, 200);
  f.dialog.querySelector("[data-retry]").fire("click");
  assert.equal(f.calls[9].page, 8);
  f.calls[9].resolve(page([item("200")], 8, 201));
  await tick();
  assert.equal(f.results.children[0].children[0].disabled, true);
  f.toggle(0);
  assert.equal(f.selected.children.length, 200);
  f.selected.children[0].children[1].fire("click");
  assert.equal(f.results.children[0].children[0].disabled, false);
  f.toggle(0);
  f.apply();
  assert.deepEqual(
    f.picker.ids(),
    Array.from({ length: 200 }, (_, i) => String(i + 1))
  );
});

test("forced retirement does not depend on a close animation or let a stale close retire a reopened dialog", async (t) => {
  const f = fixture(t);
  f.open();
  f.picker.sync({ editable: false, visible: false });
  assert.equal(f.picker.isOpen(), false);
  f.picker.sync({ editable: true, visible: true });
  f.open();
  f.dialog.fire("calciteDialogClose");
  assert.equal(f.picker.isOpen(), true);
  f.calls[1].resolve(page([item("new")]));
  await tick();
  f.toggle(0);
  f.apply();
  assert.deepEqual(f.picker.ids(), ["new"]);
});
