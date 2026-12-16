export const PACKAGE_REFERENCE_LIMIT = 200;

export function isPackageReferenceId(id) {
  return (
    typeof id === "string" &&
    id.length > 0 &&
    id.length <= 200 &&
    !id.includes("::") &&
    !/[\p{Cc}\p{Cs}]|^\p{Z}|\p{Z}$/u.test(id)
  );
}

export function validPackageReferences(ids) {
  return (
    Array.isArray(ids) &&
    ids.length <= PACKAGE_REFERENCE_LIMIT &&
    Array.from(ids).every(isPackageReferenceId) &&
    new Set(ids).size === ids.length
  );
}

export function packageReferenceRequest(ids = []) {
  if (!validPackageReferences(ids)) throw new Error("Invalid Package references.");
  return ids.length ? { referencedPackageIds: [...ids] } : {};
}

export function requireReferenceAcknowledgement(item, request) {
  const expected = request.referencedPackageIds ?? [];
  const actual = item.referencedPackageIds;
  // Older servers remain compatible with submissions without references.
  if (actual === undefined && expected.length === 0) return;
  if (
    !validPackageReferences(actual) ||
    actual.length !== expected.length ||
    actual.some((id, index) => id !== expected[index])
  ) {
    throw new Error("Package references could not be verified. Do not submit again.");
  }
}
