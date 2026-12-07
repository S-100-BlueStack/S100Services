import assert from "node:assert/strict";
import test from "node:test";
import { createPackageEditorSession } from "./createPackageEditorSession.js";

const field = "metaData.title";
const item = (id, value, editRevision, readOnlyReason = null) => ({
  id,
  category: "GeneralSubmission",
  editContext: {
    current: { [field]: value },
    editRevision,
    editableFields: readOnlyReason ? [] : [field],
    readOnlyReason,
  },
});
const flush = () => new Promise((resolve) => setImmediate(resolve));

test("Stale revision retains the preimage and draft until explicit reapply followed by a separate Save", async () => {
  const calls = [];
  const reads = [item("A", "Before", "older"), item("A", "Other user", "fresh")];
  const editor = createPackageEditorSession({
    service: {
      async read(id) {
        calls.push(["GET", id]);
        return reads.shift();
      },
      async save(base, changes) {
        calls.push(["PATCH", base.editContext.editRevision, changes[field]]);
        if (base.editContext.editRevision === "older")
          throw Object.assign(new Error("Conflict"), { status: 409, reason: "staleRevision" });
        return item("A", changes[field], "saved");
      },
    },
    onChange() {},
  });
  editor.open("A");
  await flush();
  assert.equal(await editor.save(), false);
  editor.set(field, "Draft");
  const save = editor.save();
  assert.equal(await editor.save(), false);
  assert.equal(await save, false);
  const review = editor.snapshot();
  assert.equal(review.review, "conflict");
  assert.equal(review.base.editContext.current[field], "Before");
  assert.equal(review.fresh.editContext.current[field], "Other user");
  assert.equal(review.draft[field], "Draft");
  assert.equal(await editor.save(), false);
  assert.equal(calls.length, 3);
  assert.equal(editor.reapply(), true);
  assert.equal(calls.length, 3);
  assert.equal(await editor.save(), true);
  assert.deepEqual(calls, [
    ["GET", "A"],
    ["PATCH", "older", "Draft"],
    ["GET", "A"],
    ["PATCH", "fresh", "Draft"],
  ]);
});

test("An ambiguous response reconciles once without confirming authorship or replaying a write", async () => {
  for (const error of [
    new TypeError("Network error"),
    new Error("Malformed receipt"),
    Object.assign(new Error("Server unavailable"), { status: 500 }),
  ]) {
    const calls = [];
    let prior = true;
    const editor = createPackageEditorSession({
      service: {
        async read(id) {
          calls.push("GET");
          if (prior) return item(id, "Before", "open");
          return item(id, "Draft", "external");
        },
        async save() {
          calls.push("PATCH");
          prior = false;
          throw error;
        },
      },
      onChange() {},
      onConfirmed() {
        assert.fail("Matching values do not prove this edit committed");
      },
    });
    editor.open("A");
    await flush();
    editor.set(field, "Draft");
    assert.equal(await editor.save(), false);
    assert.equal(editor.snapshot().review, "uncertain");
    assert.match(editor.snapshot().message, /do not identify/);
    assert.equal(await editor.save(), false);
    assert.equal(editor.reapply(), true);
    assert.equal(await editor.save(), false, "A reviewed matching draft has no changed fields");
    assert.deepEqual(calls, ["GET", "PATCH", "GET"]);
  }
});

test("Read-only conflict retains draft, allows read retry, and blocks further writes", async () => {
  let reads = 0;
  let writes = 0;
  const editor = createPackageEditorSession({
    service: {
      async read(id) {
        reads++;
        if (reads === 2) throw new Error("readback unavailable");
        return reads === 1 ? item(id, "Before", "open") : item(id, "Before", "closed", "discarded");
      },
      async save() {
        writes++;
        throw Object.assign(new Error("Discarded"), { status: 409, reason: "discarded" });
      },
    },
    onChange() {},
  });
  editor.open("A");
  await flush();
  editor.set(field, "Draft");
  await editor.save();
  assert.match(editor.snapshot().readError, /unavailable/);
  assert.equal(editor.reapply(), false);
  await editor.read();
  assert.equal(editor.reapply(), false);
  assert.equal(await editor.save(), false);
  assert.deepEqual([reads, writes, editor.snapshot().draft[field]], [3, 1, "Draft"]);
});

test("Closing retires a pending read and disposal retires a late write receipt", async () => {
  let completeRead;
  let completeWrite;
  const accepted = [];
  const editor = createPackageEditorSession({
    service: {
      read(id, { signal }) {
        if (id === "A") {
          return new Promise((resolve) => {
            completeRead = () => {
              assert.equal(signal.aborted, true);
              resolve(item("A", "Obsolete", "retired"));
            };
          });
        }
        return Promise.resolve(item(id, "Before", "open"));
      },
      save() {
        return new Promise((resolve) => {
          completeWrite = resolve;
        });
      },
    },
    onChange() {},
    onConfirmed: (receipt) => accepted.push(receipt),
  });
  editor.open("A");
  assert.equal(editor.close(), true);
  editor.open("B");
  completeRead();
  await flush();
  assert.equal(editor.snapshot().base.id, "B");
  editor.set(field, "Draft");
  const save = editor.save();
  assert.equal(editor.close(), false);
  editor.destroy();
  completeWrite(item("B", "Draft", "saved"));
  assert.equal(await save, false);
  assert.equal(editor.snapshot(), null);
  assert.deepEqual(accepted, []);
});
