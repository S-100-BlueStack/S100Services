import assert from "node:assert/strict";
import test from "node:test";
import { parseExactJson } from "./catalogueClient.js";
import {
  packageReferenceRequest,
  requireReferenceAcknowledgement,
  validPackageReferences,
} from "./packageReferences.js";

test("reference validation preserves ordinal opaque IDs and the exact UTF-16 limit", () => {
  const ids = ["A", "a", "\ufeffid", "😀".repeat(100)];
  assert.deepEqual(packageReferenceRequest(ids), { referencedPackageIds: ids });
  for (const invalid of [
    null,
    ["x", "x"],
    [" x"],
    ["x "],
    ["x::y"],
    ["\ud800"],
    ["a\n"],
    ["😀".repeat(101)],
    Array.from({ length: 201 }, (_, index) => String(index)),
    Array(1),
  ]) {
    assert.equal(validPackageReferences(invalid), false);
    assert.throws(() => packageReferenceRequest(invalid));
  }
  assert.deepEqual(packageReferenceRequest([]), {});
});

test("numeric IDs cannot masquerade as string IDs through exact integer parsing", () => {
  const result = parseExactJson(
    '{"severity":9007199254740993,"referencedPackageIds":[9007199254740993]}'
  );
  assert.equal(result.severity, "9007199254740993");
  assert.throws(() =>
    requireReferenceAcknowledgement(result, { referencedPackageIds: ["9007199254740993"] })
  );
  assert.throws(() => requireReferenceAcknowledgement({ referencedPackageIds: null }, {}));
  assert.doesNotThrow(() => requireReferenceAcknowledgement({}, {}));
});
