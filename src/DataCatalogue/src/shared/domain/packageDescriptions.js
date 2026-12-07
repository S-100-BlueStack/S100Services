export const DESCRIPTION_FIELD = "descriptions";
export const DESCRIPTION_SCOPE = "metadataSeverityAndDescriptions";
export const MAX_DESCRIPTION_ENTRIES = 16;

const MAX_SNAPSHOT_BYTES = 8192;
const wellFormed = (value) => typeof value === "string" && value.isWellFormed();
const object = (value) => value !== null && typeof value === "object" && !Array.isArray(value);
const whitespace = /\p{White_Space}/u;

export function isDescriptionSnapshot(entries) {
  return (
    entries === null ||
    (Array.isArray(entries) &&
      entries.every(
        (entry) =>
          object(entry) &&
          Object.keys(entry).length === 2 &&
          Object.hasOwn(entry, "language") &&
          (entry.language === null || wellFormed(entry.language)) &&
          Object.hasOwn(entry, "description") &&
          wellFormed(entry.description)
      ))
  );
}

export function sameDescriptionSnapshot(left, right) {
  return (
    left === right ||
    (Array.isArray(left) &&
      Array.isArray(right) &&
      left.length === right.length &&
      left.every(
        (entry, i) =>
          entry.language === right[i].language && entry.description === right[i].description
      ))
  );
}

export function equivalentDescriptions(left, right) {
  if (left === null) return right === null || (Array.isArray(right) && right.length === 0);
  if (right === null) return Array.isArray(left) && left.length === 0;
  return sameDescriptionSnapshot(left, right);
}

export function exceedsDescriptionSnapshotBound(entries) {
  if (!entries) return false;
  if (entries.length > MAX_DESCRIPTION_ENTRIES) return true;

  let remainingUnits = MAX_SNAPSHOT_BYTES;
  for (const { description, language } of entries) {
    remainingUnits -= description.length + (language?.length ?? 0);
    if (remainingUnits < 0) return true;
  }

  // Compact JSON captures UTF-8 and basic escapes. The backend's default Web
  // JSON encoder can add further escapes and owns the exact eligibility limit.
  return new TextEncoder().encode(JSON.stringify(entries)).byteLength > MAX_SNAPSHOT_BYTES;
}

export function currentDescriptionReferences(entries) {
  return (entries ?? []).map((_, currentIndex) => ({ currentIndex }));
}

export function originalDescriptionReferences(entries) {
  return (entries ?? []).map((_, originalIndex) => ({ originalIndex }));
}

function validLanguage(value) {
  return (
    value === null ||
    (wellFormed(value) &&
      value.length > 0 &&
      value.length <= 64 &&
      !whitespace.test(value) &&
      !/\p{Cc}/u.test(value))
  );
}

function validText(value) {
  return (
    wellFormed(value) &&
    value.length <= 4096 &&
    /\P{White_Space}/u.test(value) &&
    !/\p{Cc}/u.test(value.replace(/[\t\n\r]/g, ""))
  );
}

const escapes = { "&": "&amp;", "<": "&lt;", ">": "&gt;" };

function resolveEntry(command, retained) {
  return {
    language: Object.hasOwn(command, "language") ? command.language : retained?.language,
    description: Object.hasOwn(command, "text")
      ? command.text.replace(/[&<>]/g, (character) => escapes[character])
      : retained.description,
  };
}

export function validateDescriptionDraft(commands, current, original) {
  if (!Array.isArray(commands) || commands.length > MAX_DESCRIPTION_ENTRIES) {
    return { error: "Supply an ordered list of at most 16 descriptions." };
  }
  const seenCurrent = new Set();
  const seenOriginal = new Set();
  const resolved = [];
  for (const command of commands) {
    if (
      !object(command) ||
      Object.keys(command).some(
        (key) => !["currentIndex", "originalIndex", "language", "text"].includes(key)
      )
    ) {
      return { error: "Invalid description entry." };
    }
    const fromCurrent = Object.hasOwn(command, "currentIndex");
    const fromOriginal = Object.hasOwn(command, "originalIndex");
    const hasLanguage = Object.hasOwn(command, "language");
    const hasText = Object.hasOwn(command, "text");
    if (
      (fromOriginal && Object.keys(command).length !== 1) ||
      (!fromCurrent && !fromOriginal && !(hasLanguage && hasText))
    ) {
      return { error: "Invalid description reference." };
    }

    let retained;
    if (fromCurrent || fromOriginal) {
      const index = fromOriginal ? command.originalIndex : command.currentIndex;
      const snapshot = fromOriginal ? original : current;
      const seen = fromOriginal ? seenOriginal : seenCurrent;
      if (
        !Number.isSafeInteger(index) ||
        index < 0 ||
        Object.is(index, -0) ||
        !snapshot?.[index] ||
        seen.has(index)
      ) {
        return { error: "Description references must be distinct and within their snapshot." };
      }
      seen.add(index);
      retained = snapshot[index];
    }
    if (hasLanguage && !validLanguage(command.language)) {
      return {
        error:
          "Language must be absent or up to 64 UTF-16 code units without whitespace or controls.",
      };
    }
    if (hasText && !validText(command.text)) {
      return {
        error: "Enter nonblank text up to 4096 UTF-16 code units. Use only TAB, LF or CR controls.",
      };
    }
    resolved.push(fromOriginal ? retained : resolveEntry(command, retained));
  }
  return { resolved };
}
