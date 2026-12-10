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

test("Only equal description preimages permit explicit reapply; discarding descriptions keeps other drafts", async (t) => {
  const a = { language: null, description: "<b>A</b>\r\n" };
  const b = { language: "", description: "<b>B</b>\r\n" };
  const withDescriptions = (revision, current, original = [a], allowed = true) => {
    const source = item("A", "Before", revision);
    return {
      ...source,
      lastUpdatedUtc: "2026-12-01T10:00:00.1234567Z",
      editContext: {
        ...source.editContext,
        original: { descriptions: original },
        currentDescriptions: current,
        editableFields: allowed ? [field, "descriptions"] : [field],
      },
    };
  };
  const cases = [
    ["equal snapshots", [a, a, b], [a], true, true],
    ["reordered at the same timestamp", [b, a, a], [a], true, false],
    ["entry removed", [a, b], [a], true, false],
    ["creation evidence changed", [a, a, b], [b], true, false],
    ["editing no longer allowed", [a, a, b], [a], false, false],
  ];
  for (const [label, current, original, allowed, safe] of cases) {
    await t.test(label, async () => {
      const reads = [
        withDescriptions("first", [a, a, b]),
        withDescriptions("fresh", current, original, allowed),
      ];
      const calls = [];
      const descriptions = [{ currentIndex: 1 }, { currentIndex: 2, language: "en" }];
      const editor = createPackageEditorSession({
        onChange() {},
        service: {
          async read(id) {
            calls.push(["GET", id]);
            return reads.shift();
          },
          async save(base, changes) {
            calls.push(["PATCH", base.editContext.editRevision, changes]);
            if (base.editContext.editRevision === "first")
              throw Object.assign(new Error("Conflict"), { status: 409, reason: "staleRevision" });
            return base;
          },
        },
      });
      editor.open("A");
      await flush();
      editor.set("descriptions", descriptions);
      editor.set(field, "Draft");
      await editor.save();
      const review = editor.snapshot();
      assert.equal(review.review, "conflict");
      assert.deepEqual(review.base.editContext.currentDescriptions, [a, a, b]);
      assert.deepEqual(review.fresh.editContext.currentDescriptions, current);
      assert.deepEqual(review.draft.descriptions, descriptions);
      assert.equal(review.descriptionReapplyBlocked, !safe);
      assert.equal(editor.reapply(), safe);
      if (!safe) {
        assert.equal(await editor.save(), false);
        assert.equal(editor.discardDescriptionDraft(), true);
        assert.equal(editor.snapshot().fresh, review.fresh);
        assert.deepEqual(editor.snapshot().draft, { [field]: "Draft" });
        assert.equal(editor.reapply(), true);
      }
      assert.equal(calls.length, 3);
      assert.equal(await editor.save(), true);
      assert.deepEqual(calls, [
        ["GET", "A"],
        ["PATCH", "first", { descriptions, [field]: "Draft" }],
        ["GET", "A"],
        ["PATCH", "fresh", safe ? { descriptions, [field]: "Draft" } : { [field]: "Draft" }],
      ]);
    });
  }
  t.diagnostic(
    "Conflict: one PATCH and one read-only review GET. Discard and Reapply issue no requests; a new Save issues a separate PATCH."
  );
});

test("Definitive description rejection retains the draft without an automatic read or write", async () => {
  for (const status of [400, 401, 403, 415]) {
    const initial = item("A", "Before", "opened");
    initial.editContext.editableFields.push("descriptions");
    initial.editContext.currentDescriptions = null;
    const calls = [];
    const editor = createPackageEditorSession({
      onChange() {},
      service: {
        async read() {
          calls.push("GET");
          return initial;
        },
        async save() {
          calls.push("PATCH");
          throw Object.assign(new Error("API rejected the draft"), { status });
        },
      },
    });
    editor.open("A");
    await flush();
    const draft = [{ language: null, text: "Draft" }];
    editor.set("descriptions", draft);
    assert.equal(await editor.save(), false);
    assert.deepEqual(editor.snapshot().draft.descriptions, draft);
    assert.equal(editor.snapshot().review, null);
    assert.match(editor.snapshot().message, /API rejected/);
    assert.deepEqual(calls, ["GET", "PATCH"]);
  }
});
