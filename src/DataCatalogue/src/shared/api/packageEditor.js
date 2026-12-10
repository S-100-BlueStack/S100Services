import {
  METADATA_FIELDS,
  PACKAGE_EDIT_FIELDS,
  PACKAGE_FIELD_LABELS,
} from "../domain/packageMetadata.js";
import { normalizeSeverity } from "../domain/severity.js";
import {
  DESCRIPTION_FIELD,
  DESCRIPTION_SCOPE,
  equivalentDescriptions,
  exceedsDescriptionSnapshotBound,
  isDescriptionSnapshot,
  sameDescriptionSnapshot,
  validateDescriptionDraft,
} from "../domain/packageDescriptions.js";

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
const validRevision = (value) => typeof value === "string" && /^[0-9A-F]{64}$/.test(value);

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

function sameFields(actual, expected) {
  return (
    Array.isArray(actual) &&
    actual.length === expected.length &&
    expected.every((field, index) => actual[index] === field)
  );
}

export function normalizePackageEdit(raw, item) {
  const context = raw.editContext;
  if (
    !isObject(context) ||
    context.contractVersion !== 2 ||
    ![SCOPE, DESCRIPTION_SCOPE].includes(context.comparisonScope) ||
    !isObject(context.descriptionEdit) ||
    !Object.hasOwn(context.descriptionEdit, "readOnlyReason") ||
    !nullableText(raw.category) ||
    !utc(item.lastUpdatedUtc) ||
    !item.assignmentStatus
  ) {
    throw invalidContext();
  }
  const { editRevision, editableFields, readOnlyReason, modifiedFields } = context;
  const general = item.category === "GeneralSubmission";
  const comparesDescriptions = context.comparisonScope === DESCRIPTION_SCOPE;
  const descriptionReason = context.descriptionEdit.readOnlyReason;
  const currentDescriptions = isDescriptionSnapshot(raw.descriptions)
    ? raw.descriptions
    : undefined;
  const scalarFields = general ? PACKAGE_EDIT_FIELDS : ["metaData.title", "severity"];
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
    readOnlyReason !== reason ||
    (!general && comparesDescriptions) ||
    (comparesDescriptions && currentDescriptions === undefined) ||
    (general &&
      !comparesDescriptions &&
      currentDescriptions !== undefined &&
      context.original === null) ||
    (modifiedFields !== null && !Array.isArray(modifiedFields))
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
    const descriptionSnapshot = evidence.descriptionSnapshot;
    if (
      comparesDescriptions
        ? !isObject(descriptionSnapshot) || !isDescriptionSnapshot(descriptionSnapshot.entries)
        : Object.hasOwn(evidence, "descriptionSnapshot")
    )
      throw invalidContext();
    original = {
      ...(comparesDescriptions ? { descriptions: descriptionSnapshot.entries } : {}),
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
  const exceedsBound =
    comparesDescriptions &&
    (exceedsDescriptionSnapshotBound(currentDescriptions) ||
      exceedsDescriptionSnapshotBound(original?.descriptions));
  let expectedDescriptionReason = reason;
  if (reason === null) {
    if (!general) expectedDescriptionReason = "importedCategory";
    else if (!comparesDescriptions) expectedDescriptionReason = "descriptionDataUnavailable";
    else if (
      exceedsBound ||
      (descriptionReason === "descriptionLimitExceeded" &&
        (currentDescriptions?.length || original?.descriptions?.length))
    ) {
      // Only the server knows whether a structurally valid legacy snapshot
      // exceeded the limit after default Web JSON escaping.
      expectedDescriptionReason = "descriptionLimitExceeded";
    }
  }
  const allowed = reason === null ? [...scalarFields] : [];
  if (expectedDescriptionReason === null) allowed.push(DESCRIPTION_FIELD);
  if (descriptionReason !== expectedDescriptionReason || !sameFields(editableFields, allowed))
    throw invalidContext();

  if (editRevision === null) {
    if (modifiedFields !== null) throw invalidContext();
  } else {
    if (!original?.severityAvailable || modifiedFields === null) throw invalidContext();
    const differences = PACKAGE_EDIT_FIELDS.filter(
      (field) => current[field] !== original.values[field]
    );
    if (
      comparesDescriptions &&
      !equivalentDescriptions(currentDescriptions, original.descriptions)
    ) {
      differences.push(DESCRIPTION_FIELD);
    }
    if (!sameFields(modifiedFields, differences)) throw invalidContext();
  }
  return {
    contractVersion: 2,
    comparisonScope: context.comparisonScope,
    descriptionReadOnlyReason: descriptionReason,
    currentDescriptions,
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
    if (field === DESCRIPTION_FIELD) {
      const { error, resolved } = validateDescriptionDraft(
        value,
        context.currentDescriptions,
        context.original?.descriptions
      );
      if (error) errors[field] = error;
      else if (!equivalentDescriptions(resolved, context.currentDescriptions))
        changes[field] = value;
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
  if (
    context?.editRevision &&
    Object.keys(changes).length &&
    new TextEncoder().encode(editBody(context.editRevision, changes)).length > 65536
  ) {
    errors.descriptions = "The Package edit exceeds the 65536-byte request limit.";
  }
  return { changes, errors };
}

export function serializePackageEdit(item, values) {
  const expectedRevision = item?.editContext?.editRevision;
  if (
    item?.editContext?.contractVersion !== 2 ||
    !validRevision(expectedRevision) ||
    item.editContext.readOnlyReason !== null ||
    !isObject(values)
  )
    throw invalidContext();
  const { errors, changes } = validatePackageEditDraft(item, values);
  if (Object.keys(errors).length || !Object.keys(changes).length) {
    throw new Error("Supply valid changed Package fields.");
  }
  return editBody(expectedRevision, changes);
}

function editBody(expectedRevision, changes) {
  const metaData = Object.fromEntries(
    METADATA_FIELDS.filter((field) => Object.hasOwn(changes, field)).map((field) => [
      field.slice(9),
      changes[field],
    ])
  );
  let json = JSON.stringify({
    expectedRevision,
    ...(Object.keys(metaData).length ? { metaData } : {}),
    ...(Object.hasOwn(changes, DESCRIPTION_FIELD) ? { descriptions: changes.descriptions } : {}),
  });
  if (Object.hasOwn(changes, "severity"))
    json = `${json.slice(0, -1)},"severity":${changes.severity}}`;
  return json;
}

export function validatePackageEditReceipt(before, receipt, changes) {
  const previous = before.editContext;
  const next = receipt.editContext;
  const { changes: effective, errors } = validatePackageEditDraft(before, changes);
  const expectedDescriptions = Object.hasOwn(effective, DESCRIPTION_FIELD)
    ? validateDescriptionDraft(
        effective.descriptions,
        previous.currentDescriptions,
        previous.original?.descriptions
      ).resolved
    : previous.currentDescriptions;
  if (
    Object.keys(errors).length ||
    next?.contractVersion !== 2 ||
    !validRevision(next.editRevision) ||
    previous.comparisonScope !== next.comparisonScope ||
    previous.descriptionReadOnlyReason !== next.descriptionReadOnlyReason ||
    !sameDescriptionSnapshot(expectedDescriptions, next.currentDescriptions) ||
    (expectedDescriptions === undefined &&
      JSON.stringify(before.descriptionProjection) !==
        JSON.stringify(receipt.descriptionProjection)) ||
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
        (Object.hasOwn(effective, field) ? effective[field] : previous.current[field])
    ) ||
    (Object.keys(effective).length && previous.editRevision === next.editRevision)
  ) {
    throw new Error("The API returned an invalid Package edit receipt.");
  }
  return receipt;
}
