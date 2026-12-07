import {
  METADATA_FIELDS,
  PACKAGE_EDIT_FIELDS,
  PACKAGE_FIELD_LABELS,
} from "../domain/packageMetadata.js";
import { normalizeSeverity } from "../domain/severity.js";

const SCOPE = "metadataAndSeverity";
const IMPORTED = new Set([
  "NoticeToMariners",
  "MarineAggregateExtraction",
  "WorkZone",
  "ENC",
  "Landdata",
  "CoastAndRock",
]);
const TEXT_LIMITS = [512, 128, 512, 256];
const UTC = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/;

function invalidContext() {
  return new Error("The API returned an unavailable or invalid Package edit context.");
}

const isObject = (value) => value !== null && typeof value === "object" && !Array.isArray(value);
const nullableText = (value) => value === null || typeof value === "string";
const validRevision = (value) =>
  typeof value === "string" &&
  value.length === 64 &&
  value.trim().length > 0 &&
  !/\p{Cc}/u.test(value);
function utc(value) {
  if (typeof value !== "string" || !UTC.test(value)) return false;
  const time = new Date(value);
  return Number.isFinite(time.getTime()) && time.toISOString().slice(0, 19) === value.slice(0, 19);
}

function sourceReference(value) {
  const { fileName, absoluteUri } = value;
  // The backend projects public path text (including legacy file paths) or a
  // database scheme/server reference. Keep it as text and never resolve it.
  if (
    typeof fileName !== "string" ||
    (/^file:\/\/\//i.test(absoluteUri ?? "") && /[?#]/.test(absoluteUri)) ||
    !nullableText(absoluteUri) ||
    /^(?!(?:database:\/\/|file:\/\/\/))[a-z][a-z\d+.-]*:\/\//i.test(absoluteUri ?? "") ||
    (/^database:\/\//i.test(absoluteUri ?? "") && !/^database:\/\/[^@/?#]+$/i.test(absoluteUri))
  )
    throw invalidContext();
  return { fileName, absoluteUri };
}

function rawValues(value, original = false) {
  const { metaData } = value;
  if ((metaData != null || original) && !isObject(metaData)) throw invalidContext();
  const values = {};
  for (const field of METADATA_FIELDS) {
    const raw = metaData == null ? null : metaData[field.slice(9)];
    if (!nullableText(raw)) throw invalidContext();
    values[field] = raw;
  }
  if (!Object.hasOwn(value, "severity")) throw invalidContext();
  values.severity = normalizeSeverity(value.severity);
  return values;
}

function orderedFields(value, allowed) {
  return (
    Array.isArray(value) &&
    value.every(
      (field, index) =>
        allowed.indexOf(field) >= 0 &&
        (index === 0 || allowed.indexOf(value[index - 1]) < allowed.indexOf(field))
    )
  );
}

export function normalizePackageEdit(raw, item) {
  const context = raw.editContext;
  if (
    !isObject(context) ||
    context.comparisonScope !== SCOPE ||
    !nullableText(raw.category) ||
    !utc(item.lastUpdatedUtc) ||
    !item.assignmentStatus
  ) {
    throw invalidContext();
  }
  const { editRevision, editableFields, readOnlyReason, modifiedFields } = context;
  const general = item.category === "GeneralSubmission";
  const allowed = general ? PACKAGE_EDIT_FIELDS : ["metaData.title", "severity"];
  const reason =
    item.assignmentStatus === "discarded"
      ? "discarded"
      : !general && !IMPORTED.has(item.category)
        ? "unsupportedCategory"
        : editRevision === null
          ? "originalUnavailable"
          : null;
  if (
    (editRevision !== null && !validRevision(editRevision)) ||
    !orderedFields(editableFields, allowed) ||
    readOnlyReason !== reason ||
    Boolean(editableFields.length) !== (reason === null) ||
    (modifiedFields !== null && !orderedFields(modifiedFields, PACKAGE_EDIT_FIELDS))
  )
    throw invalidContext();

  const current = rawValues(raw);
  const source = sourceReference(raw);
  let original = null;
  if (context.original !== null) {
    const evidence = context.original;
    if (
      !isObject(evidence) ||
      !utc(evidence.createdAtUtc) ||
      typeof evidence.severityAvailable !== "boolean" ||
      (!evidence.severityAvailable && evidence.severity !== null)
    )
      throw invalidContext();
    original = {
      values: rawValues(evidence, true),
      severityAvailable: evidence.severityAvailable,
      source: sourceReference(evidence),
      createdAtUtc: evidence.createdAtUtc,
    };
    if (
      original.source.fileName !== source.fileName ||
      original.source.absoluteUri !== source.absoluteUri
    )
      throw invalidContext();
  }
  if (editRevision === null) {
    if (modifiedFields !== null) throw invalidContext();
  } else {
    if (!original?.severityAvailable || modifiedFields === null) throw invalidContext();
    const differences = PACKAGE_EDIT_FIELDS.filter(
      (field) => current[field] !== original.values[field]
    );
    if (
      differences.length !== modifiedFields.length ||
      differences.some((field, index) => field !== modifiedFields[index])
    )
      throw invalidContext();
  }
  return {
    current,
    original,
    source,
    editRevision,
    editableFields,
    readOnlyReason,
    modifiedFields,
  };
}

export function validatePackageEditDraft(item, values) {
  const errors = {};
  const changes = {};
  const context = item?.editContext;
  for (const [field, value] of Object.entries(values)) {
    if (!context?.editableFields.includes(field)) {
      errors[field] = "This field is read-only.";
      continue;
    }
    if (value === context.current[field]) continue;
    if (field === "severity") {
      try {
        if (typeof value !== "string" || value.length > 20) throw new Error();
        changes[field] = normalizeSeverity(value);
      } catch {
        errors[field] = "Enter an exact unsigned integer from 0 to 18446744073709551615.";
      }
      continue;
    }
    if (value === null && item.category === "GeneralSubmission") {
      changes[field] = null;
      continue;
    }
    const limit = TEXT_LIMITS[METADATA_FIELDS.indexOf(field)];
    if (
      typeof value !== "string" ||
      !value.trim() ||
      value.length > limit ||
      !value.isWellFormed() ||
      /\p{Cc}/u.test(value)
    ) {
      errors[field] =
        `${PACKAGE_FIELD_LABELS[field]} requires nonblank text, up to ${limit} UTF-16 code units, without control characters.`;
      continue;
    }
    changes[field] = value;
  }
  return { changes, errors };
}

export function serializePackageEdit(item, values) {
  const expectedRevision = item?.editContext?.editRevision;
  if (
    !validRevision(expectedRevision) ||
    item.editContext.readOnlyReason !== null ||
    !isObject(values)
  )
    throw invalidContext();
  const { errors, changes } = validatePackageEditDraft(item, values);
  if (Object.keys(errors).length || !Object.keys(changes).length) {
    throw new Error("Supply valid changed Package fields.");
  }
  const metaData = Object.fromEntries(
    METADATA_FIELDS.filter((field) => Object.hasOwn(changes, field)).map((field) => [
      field.slice(9),
      changes[field],
    ])
  );
  let json = JSON.stringify({
    expectedRevision,
    ...(Object.keys(metaData).length ? { metaData } : {}),
  });
  if (Object.hasOwn(changes, "severity"))
    json = `${json.slice(0, -1)},"severity":${changes.severity}}`;
  if (new TextEncoder().encode(json).length > 16384)
    throw new Error("Package edit exceeds 16384 bytes.");
  return json;
}

export function validatePackageEditReceipt(before, receipt, changes) {
  const previous = before.editContext;
  const next = receipt.editContext;
  if (
    !next ||
    !next.editRevision ||
    next.readOnlyReason !== null ||
    before.id !== receipt.id ||
    before.category !== receipt.category ||
    before.shortId !== receipt.shortId ||
    before.createdAt !== receipt.createdAt ||
    (before.assignmentStatus === "discarded") !== (receipt.assignmentStatus === "discarded") ||
    JSON.stringify(previous.original) !== JSON.stringify(next.original) ||
    JSON.stringify(previous.source) !== JSON.stringify(next.source) ||
    JSON.stringify(previous.editableFields) !== JSON.stringify(next.editableFields) ||
    PACKAGE_EDIT_FIELDS.some(
      (field) =>
        next.current[field] !==
        (Object.hasOwn(changes, field) ? changes[field] : previous.current[field])
    ) ||
    (Object.keys(changes).length && previous.editRevision === next.editRevision)
  ) {
    throw new Error("The API returned an invalid Package edit receipt.");
  }
  return receipt;
}
