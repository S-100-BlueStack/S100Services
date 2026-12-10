import { CatalogueApiError } from "./catalogueClient.js";

// After control characters are rejected, this is the .NET Trim whitespace set.
// U+FEFF is deliberately preserved, unlike String.trim().
const OUTER_WHITESPACE =
  /^[ \u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]+|[ \u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]+$/gu;

export function normalizePackageSearchQuery(q) {
  if (typeof q !== "string" || q.length > 200 || /[\p{Cc}\p{Cs}]/u.test(q)) {
    throw new CatalogueApiError(
      "Enter at most 200 UTF-16 code units without control characters or invalid Unicode.",
      { kind: "validation" }
    );
  }
  return q.replace(OUTER_WHITESPACE, "");
}

export function requirePackageSearchPage(value, appliedQuery, { page, pageSize }) {
  if (value && Array.isArray(value.items) && !Object.hasOwn(value, "appliedQuery")) {
    throw new CatalogueApiError("Package search requires an updated Data Catalogue API.", {
      kind: "unsupported",
    });
  }
  if (
    !Array.isArray(value?.items) ||
    !Object.hasOwn(value, "appliedQuery") ||
    value.appliedQuery !== appliedQuery ||
    value.page !== page ||
    value.pageSize !== pageSize ||
    !Number.isSafeInteger(value.totalCount) ||
    value.totalCount < 0 ||
    value.totalPages !== Math.ceil(value.totalCount / pageSize) ||
    value.items.length !== Math.min(pageSize, Math.max(0, value.totalCount - (page - 1) * pageSize))
  ) {
    throw new CatalogueApiError("The API returned an invalid Package search page.", {
      kind: "contract",
    });
  }
}
