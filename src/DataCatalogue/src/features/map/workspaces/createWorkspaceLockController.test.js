import assert from "node:assert/strict";
import test from "node:test";
import { createWorkspaceLockController } from "./createWorkspaceLockController.js";
import { workspaceSelectionKey } from "./pipelineVisibility.js";

const a = { pipelineId: "a", workspaceId: "workspace" };
const b = { ...a, pipelineId: "b" };
const aKey = workspaceSelectionKey(a);
const bKey = workspaceSelectionKey(b);
const ownership = (owner, isOwnedByCurrentUser = false) => ({ owner, isOwnedByCurrentUser });
const flush = () => new Promise(setImmediate);

function fixture() {
  const calls = [];
  const timers = new Map();
  let time = 0;
  let nextTimer = 0;
  const enqueue = (kind, scope, options, owner) => {
    const { promise, resolve, reject } = Promise.withResolvers();
    calls.push({ kind, scope, signal: options?.signal, owner, resolve, reject });
    return promise;
  };
  const controller = createWorkspaceLockController({
    service: {
      read: (scope, options) => enqueue("read", scope, options),
      profile: (scope, owner, options) => enqueue("profile", scope, options, owner),
      claim: (scope, owner) => enqueue("claim", scope, null, owner),
      release: (scope) => enqueue("release", scope),
    },
    schedule(callback, delay) {
      assert.equal(delay, 30_000);
      const id = ++nextTimer;
      timers.set(id, callback);
      return id;
    },
    unschedule: (id) => timers.delete(id),
    now: () => time,
  });
  return {
    ...controller,
    expectCalls: (...kinds) =>
      assert.deepEqual(
        calls.map(({ kind }) => kind),
        kinds
      ),
    last: () => calls.at(-1),
    poll() {
      assert.equal(timers.size, 1);
      const [[id, callback]] = timers;
      timers.delete(id);
      time += 30_000;
      callback();
    },
    timerCount: () => timers.size,
    state: (key = aKey) => controller.getState(key),
  };
}

test("open, poll, switch, hide and reopen share one read per active cycle", async () => {
  const f = fixture();
  f.setSelection(a);
  f.setSelection({ ...a });
  assert.equal(f.timerCount(), 0);
  f.expectCalls("read");
  f.last().resolve(ownership(null));
  await flush();
  f.poll();
  const old = f.last();
  assert.equal(f.timerCount(), 0);
  f.setSelection(b);
  assert.equal(old.signal.aborted, true);
  assert.deepEqual(f.last().scope, b);
  old.resolve(ownership("b123"));
  await flush();
  f.expectCalls("read", "read", "read");
  assert.equal(f.state(), null);
  const hidden = f.last();
  f.setEnabled(false);
  hidden.resolve(ownership(null));
  assert.equal(hidden.signal.aborted, true);
  await flush();
  assert.equal(f.state(bKey), null);
  assert.equal(f.timerCount(), 0);
  f.setEnabled(true);
  f.last().resolve(ownership(null));
  await flush();
  f.expectCalls("read", "read", "read", "read");
  assert.equal(f.timerCount(), 1);
  f.setSelection(null);
  assert.equal(f.timerCount(), 0);
});

test("claim sends explicit null and reconciles before owner-only release", async (t) => {
  const f = fixture();
  f.setSelection(a);
  f.last().resolve(ownership(null));
  await flush();
  f.poll();
  const olderPoll = f.last();
  f.act(aKey);
  f.act(aKey);
  assert.equal(olderPoll.signal.aborted, true);
  assert.equal(f.last().owner, null);
  assert.equal(f.state().busy, true);
  olderPoll.resolve(ownership("b9"));
  await flush();
  assert.equal(f.state().lock, null);
  f.last().resolve();
  await flush();
  assert.equal(f.state().checking, true);
  f.act(aKey);
  f.last().resolve(ownership("b1", true));
  await flush();
  f.last().resolve(null);
  await flush();
  f.act(aKey);
  f.last().resolve();
  await flush();
  f.last().resolve(ownership(null));
  await flush();
  assert.deepEqual(f.state().lock, ownership(null));
  f.expectCalls("read", "read", "claim", "read", "profile", "release", "read");
  t.diagnostic("1 opening GET, 1 poll GET, 2 writes, 2 reconciliation GETs, 1 profile GET");
  f.setSelection(null);
});

test("takeover cancel is write-free; a new owner retires the captured confirmation", async () => {
  const f = fixture();
  f.setSelection(a);
  f.last().resolve(ownership("b1"));
  await flush();
  const oldProfile = f.last();
  f.act(aKey);
  const cancelled = f.state().confirmation;
  f.cancel(aKey, cancelled);
  f.confirm(aKey, cancelled);
  f.expectCalls("read", "profile");
  f.act(aKey);
  const obsolete = f.state().confirmation;
  f.poll();
  f.last().resolve(ownership("b2"));
  await flush();
  assert.equal(oldProfile.signal.aborted, true);
  oldProfile.resolve({ displayName: "Old owner" });
  await flush();
  assert.equal(f.state().profile, null);
  assert.equal(f.state().confirmation, null);
  f.confirm(aKey, obsolete);
  f.act(aKey);
  const valid = f.state().confirmation;
  assert.equal(valid.owner, "b2");
  f.cancel(aKey, obsolete);
  assert.equal(f.state().confirmation, valid);
  f.confirm(aKey, valid);
  f.confirm(aKey, valid);
  assert.deepEqual(f.last().scope, a);
  assert.equal(f.last().owner, "b2");
  f.last().reject({ status: 409 });
  await flush();
  f.last().resolve(ownership(null));
  await flush();
  assert.match(f.state().notice, /Ownership changed/);
  assert.equal(f.state().lock.owner, null);
  f.expectCalls("read", "profile", "read", "profile", "claim", "read");
  f.setSelection(null);
});

test("reopen waits for the pending write and reconciles an uncertain outcome", async () => {
  const f = fixture();
  f.setSelection(a);
  f.last().resolve(ownership(null));
  await flush();
  f.act(aKey);
  const write = f.last();
  f.setSelection(null);
  f.setSelection(b);
  const otherRead = f.last();
  otherRead.resolve(ownership(null));
  await flush();
  f.setSelection(a);
  assert.equal(f.state().busy, true);
  f.act(aKey);
  f.expectCalls("read", "claim", "read");
  write.reject(new Error("Connection interrupted"));
  await flush();
  assert.match(f.state().notice, /could not be confirmed/);
  f.last().reject({ status: 403 });
  await flush();
  assert.equal(f.state().lock, null);
  assert.match(f.state().readError, /access/);
  f.act(aKey);
  f.expectCalls("read", "claim", "read", "read");
  f.retry(aKey);
  f.retry(aKey);
  f.last().resolve(ownership("b1", true));
  await flush();
  assert.equal(f.state().lock.isOwnedByCurrentUser, true);
  assert.match(f.state().notice, /does not prove/);
  f.expectCalls("read", "claim", "read", "read", "read", "profile");
  f.setSelection(null);
});

test("late writes, profiles and reads cannot publish to another scope", async () => {
  const f = fixture();
  const published = [];
  const unsubscribe = f.subscribe((key, state) => published.push([key, state]));
  f.setSelection(a);
  f.last().resolve(ownership("b1", true));
  await flush();
  const profile = f.last();
  f.act(aKey);
  const write = f.last();
  f.setSelection(b);
  const read = f.last();
  const count = published.length;
  write.resolve();
  profile.resolve({ displayName: "Stale profile" });
  await flush();
  assert.equal(published.length, count);
  f.expectCalls("read", "profile", "release", "read");
  f.setSelection(null);
  unsubscribe();
  read.resolve(ownership(null));
  await flush();
  assert.equal(published.length, count + 1);
  assert.equal(f.timerCount(), 0);
});

test("profile lookups are independent of polling, with a bounded negative retry", async () => {
  const f = fixture();
  f.setSelection(a);
  f.last().resolve(ownership("b1"));
  await flush();
  const profile = f.last();
  assert.ok(f.state().lock);
  f.poll();
  f.last().resolve(ownership("b1"));
  await flush();
  f.expectCalls("read", "profile", "read");
  profile.resolve(null);
  await flush();
  for (let tick = 0; tick < 3; tick++) {
    f.poll();
    f.last().resolve(ownership("b1"));
    await flush();
  }
  f.expectCalls("read", "profile", "read", "read", "read", "read", "profile");
  f.last().resolve({ displayName: "Current owner" });
  await flush();
  assert.equal(f.state().profile.displayName, "Current owner");
  f.poll();
  f.last().resolve(ownership("b1"));
  await flush();
  f.expectCalls("read", "profile", "read", "read", "read", "read", "profile", "read");
  f.setSelection(null);
});
