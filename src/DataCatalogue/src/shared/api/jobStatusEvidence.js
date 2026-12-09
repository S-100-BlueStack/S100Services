import { isUtcTimestamp } from "../domain/historyPresentation.js";

const STATUS_FROM_WIRE = new Map([
  ["open", "todo"],
  ["done", "done"],
  ["noUpdate", "noUpdate"],
]);
const STATUS_TO_WIRE = new Map([...STATUS_FROM_WIRE].map(([wire, status]) => [status, wire]));
const REVISION = /^[0-9A-F]{64}$/;

export function isWireJobStatus(value) {
  return STATUS_FROM_WIRE.has(value);
}

function isRevision(value) {
  return typeof value === "string" && value.length === 64 && REVISION.test(value);
}

export function normalizeJobStatusEvidence(value) {
  const { status, revision, updatedAtUtc, updatedBy } = value ?? {};
  const initial = status === "open" && updatedAtUtc === null && updatedBy === null;
  const recorded =
    isUtcTimestamp(updatedAtUtc) &&
    typeof updatedBy === "string" &&
    Boolean(updatedBy.trim()) &&
    /^[^\p{Cc}]+$/u.test(updatedBy);
  if (!isWireJobStatus(status) || !isRevision(revision) || (!initial && !recorded)) {
    throw new Error("API returned invalid Compilation status evidence.");
  }
  return { status: STATUS_FROM_WIRE.get(status), revision, updatedAtUtc, updatedBy };
}

export function jobStatusRequest(status, expectedRevision) {
  if (!STATUS_TO_WIRE.has(status) || !isRevision(expectedRevision)) {
    throw new Error("The Compilation status request has invalid revision or status.");
  }
  return { status: STATUS_TO_WIRE.get(status), expectedRevision };
}

export function normalizeJobStatusReceipt(value, request) {
  const evidence = normalizeJobStatusEvidence(value);
  const { changed } = value;
  if (
    typeof changed !== "boolean" ||
    value.status !== request.status ||
    changed !== (evidence.revision !== request.expectedRevision) ||
    (changed && evidence.updatedAtUtc === null)
  ) {
    throw new Error("API returned an invalid Compilation status receipt.");
  }
  return { ...evidence, changed };
}
