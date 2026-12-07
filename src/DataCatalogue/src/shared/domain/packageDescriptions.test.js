import assert from "node:assert/strict";
import test from "node:test";
import {
  equivalentDescriptions,
  exceedsDescriptionSnapshotBound,
  sameDescriptionSnapshot,
  validateDescriptionDraft,
} from "./packageDescriptions.js";

const current = [
  { language: "", description: " <b>&amp;</b>\r\n " },
  { language: "", description: " <b>&amp;</b>\r\n " },
];
const original = [{ language: "\u0085", description: " \r\n\t" }];
const validate = (commands) => validateDescriptionDraft(commands, current, original);

test("Description draft resolves only indexed preimages and encodes supplied plain text once", () => {
  const { resolved } = validate([
    { currentIndex: 1, language: null },
    { originalIndex: 0 },
    { currentIndex: 0 },
    { language: "da", text: "  <B>&amp;</B>\r\n\t🚢 " },
  ]);
  assert.deepEqual(resolved, [
    { ...current[1], language: null },
    original[0],
    current[0],
    { language: "da", description: "  &lt;B&gt;&amp;amp;&lt;/B&gt;\r\n\t🚢 " },
  ]);
  assert.equal(sameDescriptionSnapshot(null, []), false);
  assert.equal(equivalentDescriptions(null, []), true);
  assert.equal(equivalentDescriptions(current, [...current].reverse()), true);
  assert.equal(equivalentDescriptions(current, resolved.slice(0, 2)), false);
});

test("Description draft rejects unsupported shapes and duplicate or out of range indices", () => {
  for (const commands of [
    null,
    {},
    [null],
    [[]],
    [{}],
    [{ currentIndex: 0 }, { currentIndex: 0 }],
    [{ originalIndex: 0 }, { originalIndex: 0 }],
    [{ originalIndex: 0, language: "da" }],
    [{ currentIndex: 0, originalIndex: 0 }],
    [{ currentIndex: 0, id: "unexpected" }],
    [{ currentIndex: 2 }],
    [{ originalIndex: 1 }],
    [{ currentIndex: -1 }],
    [{ currentIndex: -0 }],
    [{ currentIndex: 0.1 }],
    [{ currentIndex: "1" }],
    [{ language: "da" }],
    [{ text: "missing language" }],
    Array.from({ length: 17 }, () => ({ language: null, text: "x" })),
  ]) {
    assert.ok(validate(commands).error, JSON.stringify(commands));
  }
});

test("Description input uses .NET whitespace and UTF-16 limits only for supplied values", () => {
  for (const language of ["", "a\u0085b", "a\u00a0b", "en gb", "a\tb", "\ud800", "🚢".repeat(33)]) {
    assert.ok(validate([{ currentIndex: 0, language }]).error, JSON.stringify(language));
  }
  for (const text of [
    "",
    "\r\n\t\u00a0\u0085",
    "\u0000x",
    "\u0085x",
    "\udc00",
    "🚢".repeat(2049),
  ]) {
    assert.ok(validate([{ currentIndex: 0, text }]).error, JSON.stringify(text));
  }
  for (const [language, text] of [
    ["\ufeff", "\ufeff"],
    ["🚢".repeat(32), "🚢".repeat(2048)],
    [null, " \tA\r\n "],
  ]) {
    assert.deepEqual(validate([{ language, text }]).resolved, [{ language, description: text }]);
  }
  assert.deepEqual(validate([{ currentIndex: 0 }, { originalIndex: 0 }]).resolved, [
    current[0],
    original[0],
  ]);
});

test("Snapshot lower bound counts UTF-8 bytes and JSON escaping at the 8192-byte boundary", () => {
  const cases = [
    ["ASCII", "a".repeat(8156), "a"],
    ["Supplementary Unicode", "🚢".repeat(2039), "🚢"],
    ["Multibyte BMP Unicode", "漢".repeat(2718) + "ab", "漢"],
    ["JSON escape sequences", '"\\\r\n'.repeat(1019) + "abcd", "\n"],
  ];
  for (const [label, description, extra] of cases) {
    const snapshot = [{ language: null, description }];
    assert.equal(Buffer.byteLength(JSON.stringify(snapshot), "utf8"), 8192, label);
    assert.equal(exceedsDescriptionSnapshotBound(snapshot), false, label);
    assert.equal(
      exceedsDescriptionSnapshotBound([{ language: null, description: description + extra }]),
      true,
      label
    );
  }
  assert.equal(
    exceedsDescriptionSnapshotBound([{ language: null, description: "🚢".repeat(3000) }]),
    true
  );
  assert.equal(
    exceedsDescriptionSnapshotBound([{ language: "漢".repeat(3000), description: "" }]),
    true
  );
  assert.equal(
    exceedsDescriptionSnapshotBound([{ language: null, description: "a".repeat(9000) }]),
    true
  );
  assert.equal(
    exceedsDescriptionSnapshotBound(Array(17).fill({ language: null, description: "" })),
    true
  );
  assert.equal(exceedsDescriptionSnapshotBound(null), false);
  assert.equal(exceedsDescriptionSnapshotBound([]), false);
});
