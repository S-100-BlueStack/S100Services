import assert from "node:assert/strict";
import test from "node:test";
import {
  createMainMapRefreshCoordinator,
  DEFAULT_REFRESH_INTERVAL_MS,
} from "./createMainMapRefreshCoordinator.js";

function fixture() {
  let time = 0;
  let nextId = 0;
  let busy = false;
  let reads = 0;
  let finish;
  const timers = new Map();
  const listeners = new Set();
  const doc = {
    hidden: false,
    addEventListener(type, callback) {
      assert.equal(type, "visibilitychange");
      listeners.add(callback);
    },
    removeEventListener(type, callback) {
      assert.equal(type, "visibilitychange");
      listeners.delete(callback);
    },
  };
  const coordinator = createMainMapRefreshCoordinator({
    now: () => time,
    timer: {
      setTimeout(run, delay) {
        timers.set(++nextId, { at: time + delay, run });
        return nextId;
      },
      clearTimeout: (id) => timers.delete(id),
    },
    documentRef: doc,
    canRefresh: () => !busy,
    refresh() {
      reads++;
      return new Promise((resolve) => {
        finish = resolve;
      });
    },
  });
  return {
    coordinator,
    counts: () => [reads, timers.size, listeners.size],
    async settle() {
      finish();
      await Promise.resolve();
    },
    setBusy: (next) => (busy = next),
    setHidden(hidden) {
      doc.hidden = hidden;
      for (const listener of listeners) listener();
    },
    advance(ms) {
      const end = time + ms;
      while (timers.size) {
        const [id, { at, run }] = timers.entries().next().value;
        if (at > end) break;
        time = at;
        timers.delete(id);
        run();
      }
      time = end;
    },
  };
}

test("Main Map uses one 120-second timer after the first catalogue attempt settles", () => {
  const f = fixture();
  f.coordinator.setActive(true);
  f.coordinator.setActive(true);
  f.advance(300_000);
  assert.deepEqual(f.counts(), [0, 0, 1]);
  assert.equal(DEFAULT_REFRESH_INTERVAL_MS, 120_000);
  f.coordinator.catalogueSettled({ loadedAt: null });
  f.advance(119_999);
  assert.deepEqual(f.counts(), [0, 1, 1]);
  f.advance(1);
  assert.deepEqual(f.counts(), [1, 1, 1]);
  f.coordinator.destroy();
  assert.deepEqual(f.counts(), [1, 0, 0]);
});

test("Hidden and inactive intervals coalesce on return, and disposal retires pending work", async () => {
  const f = fixture();
  f.coordinator.setActive(true);
  f.coordinator.catalogueSettled({ loadedAt: 0 });
  f.setHidden(true);
  f.advance(480_000);
  assert.deepEqual(f.counts(), [0, 0, 1]);
  f.setHidden(false);
  f.advance(0);
  assert.deepEqual(f.counts(), [1, 1, 1]);
  f.advance(480_000);
  assert.deepEqual(f.counts(), [1, 1, 1], "the slow read still owns refresh");
  await f.settle();
  f.coordinator.setActive(false);
  f.advance(480_000);
  assert.deepEqual(f.counts(), [1, 0, 0]);
  f.coordinator.setActive(true);
  f.advance(0);
  assert.deepEqual(f.counts(), [2, 1, 1]);
  f.coordinator.destroy();
  await f.settle();
  f.coordinator.catalogueSettled({ loadedAt: null });
  f.coordinator.setActive(true);
  f.advance(480_000);
  assert.deepEqual(f.counts(), [2, 0, 0]);
});

test("A successful user read resets a due automatic slot; busy ticks do not queue", async () => {
  const f = fixture();
  f.coordinator.setActive(true);
  f.coordinator.catalogueSettled({ loadedAt: 0 });
  f.setHidden(true);
  f.advance(180_000);
  f.coordinator.catalogueSettled({ loadedAt: 180_000 });
  f.setHidden(false);
  f.advance(119_999);
  assert.deepEqual(f.counts(), [0, 1, 1]);
  f.setBusy(true);
  f.advance(1);
  f.setBusy(false);
  f.advance(119_999);
  assert.deepEqual(f.counts(), [0, 1, 1]);
  f.advance(1);
  assert.deepEqual(f.counts(), [1, 1, 1]);
  await f.settle();
});
