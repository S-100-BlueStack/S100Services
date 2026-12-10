import assert from "node:assert/strict";
import test from "node:test";
import { bindPackageEditorBackdrop } from "./bindPackageEditorBackdrop.js";

test("only a primary backdrop tap routes through the Editor close policy", () => {
  const handlers = {};
  const dialog = {
    addEventListener(name, callback) {
      handlers[name] = callback;
    },
    getBoundingClientRect: () => ({ top: 10, left: 10, right: 90, bottom: 90 }),
  };
  let attempts = 0;
  let allowed = false;
  let closed = false;
  bindPackageEditorBackdrop(dialog, () => {
    attempts++;
    if (allowed) closed = true;
  });
  function fire(name, target, x = 5, extra = {}) {
    handlers[name]({
      target,
      clientX: x,
      clientY: 5,
      pointerId: 1,
      button: 0,
      isPrimary: true,
      preventDefault() {},
      ...extra,
    });
  }
  fire("pointerdown", { geometry: true }, 50);
  fire("pointerup", dialog);
  fire("pointerdown", dialog, 50, { clientY: 50 });
  fire("pointerup", dialog);
  fire("pointerdown", dialog);
  fire("pointerup", dialog, 110);
  fire("pointerdown", dialog);
  fire("pointercancel", dialog);
  fire("pointerup", dialog);
  fire("pointerdown", dialog, 5, { isPrimary: false });
  fire("pointerup", dialog);
  assert.equal(attempts, 0);

  fire("pointerdown", dialog);
  fire("pointerup", dialog);
  assert.equal(attempts, 1);
  assert.equal(closed, false, "The close lifecycle can decline a dirty or pending dialog");
  allowed = true;
  fire("pointerdown", dialog);
  fire("pointerup", dialog);
  assert.equal(attempts, 2);
  assert.equal(closed, true);
});
