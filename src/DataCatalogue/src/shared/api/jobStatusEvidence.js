import { isUtcTimestamp } from "../domain/historyPresentation.js";

const STATUS_FROM_WIRE = new Map([
  ["open", "todo"],
  ["done", "done"],
  ["noUpdate", "noUpdate"],
]);
const STATUS_TO_WIRE = new Map([...STATUS_FROM_WIRE].map(([wire, status]) => [status, wire]));
const REVISION = /^[0-9A-F]{64}$/;
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function isWireJobStatus(value) {
  return STATUS_FROM_WIRE.has(value);
}

export function isNonemptyGuid(value) {
  return (
    typeof value === "string" && value.length === 36 && GUID.test(value) && /[1-9a-f]/i.test(value)
  );
}

export function isWorkflowActor(value) {
  return typeof value === "string" && Boolean(value.trim()) && /^[^\p{Cc}]+$/u.test(value);
}

function isRevision(value) {
  return typeof value === "string" && value.length === 64 && REVISION.test(value);
}

export const MAX_QC_REASON_LENGTH = 4000;

export function trimQcReason(reason) {
  // Match .NET Char.IsWhiteSpace, including NEL and excluding the BOM.
  return reason.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
}

export function isQcReason(reason) {
  return (
    typeof reason === "string" &&
    reason.length <= MAX_QC_REASON_LENGTH &&
    Boolean(trimQcReason(reason))
  );
}

export function derivedQcStatus(compilation) {
  return compilation === "open" || compilation === "todo" ? "notReady" : "pending";
}

function normalizeQc(value, compilation) {
  const { status, updatedAtUtc, updatedBy, rejection } = value ?? {};
  const derived = updatedAtUtc === null && updatedBy === null && rejection === null;
  const recorded = isUtcTimestamp(updatedAtUtc) && isWorkflowActor(updatedBy);
  const isOpen = compilation.status === "open";
  if (
    (isOpen ? status !== "notReady" : status !== "pending" && status !== "approved") ||
    (!derived && !recorded) ||
    (status === "approved" && !recorded) ||
    (isOpen && recorded && rejection === null)
  ) {
    throw invalidEvidence();
  }
  if (rejection === null) return { status, updatedAtUtc, updatedBy, rejection };
  const { eventId, reason, occurredAtUtc, actor } = rejection ?? {};
  if (
    !isOpen ||
    !recorded ||
    !isNonemptyGuid(eventId) ||
    !isQcReason(reason) ||
    reason !== trimQcReason(reason) ||
    occurredAtUtc !== updatedAtUtc ||
    occurredAtUtc !== compilation.updatedAtUtc ||
    actor !== updatedBy ||
    actor !== compilation.updatedBy
  ) {
    throw invalidEvidence();
  }
  return { status, updatedAtUtc, updatedBy, rejection: { eventId, reason, occurredAtUtc, actor } };
}

function invalidEvidence() {
  return new Error("API returned invalid Compilation or QC status evidence.");
}

export function normalizeJobStatusEvidence(value) {
  const { status, revision, updatedAtUtc, updatedBy, qc } = value ?? {};
  const initial = status === "open" && updatedAtUtc === null && updatedBy === null;
  const recorded = isUtcTimestamp(updatedAtUtc) && isWorkflowActor(updatedBy);
  if (!isWireJobStatus(status) || !isRevision(revision) || (!initial && !recorded)) {
    throw invalidEvidence();
  }
  const compilationEventId =
    recorded && isNonemptyGuid(value.compilationEventId)
      ? value.compilationEventId.toLowerCase()
      : null;
  const normalizedQc = normalizeQc(qc, value);
  if (
    compilationEventId &&
    normalizedQc.rejection &&
    compilationEventId !== normalizedQc.rejection.eventId.toLowerCase()
  ) {
    throw invalidEvidence();
  }
  return {
    status: STATUS_FROM_WIRE.get(status),
    revision,
    updatedAtUtc,
    updatedBy,
    qc: normalizedQc,
    ...(compilationEventId && { compilationEventId }),
  };
}

export function jobStatusRequest(status, expectedRevision) {
  if (!STATUS_TO_WIRE.has(status) || !isRevision(expectedRevision)) {
    throw new Error("The Compilation status request has invalid revision or status.");
  }
  return { status: STATUS_TO_WIRE.get(status), expectedRevision };
}

export function jobQcRequest(action, expectedRevision, reason) {
  if (
    !isRevision(expectedRevision) ||
    !["approve", "undoApproval", "reject"].includes(action) ||
    (action === "reject" ? !isQcReason(reason) : reason != null)
  ) {
    throw new Error("The QC request has an invalid action, revision or reason.");
  }
  return { action, expectedRevision, ...(action === "reject" && { reason }) };
}

export function normalizeJobStatusReceipt(value, request) {
  const evidence = normalizeWorkflowReceipt(value, request);
  if (
    value.status !== request.status ||
    (evidence.changed &&
      (evidence.updatedAtUtc === null ||
        evidence.qc.updatedAtUtc !== null ||
        evidence.qc.status !== derivedQcStatus(value.status)))
  ) {
    throw new Error("API returned an invalid Compilation status receipt.");
  }
  return evidence;
}

function normalizeWorkflowReceipt(value, request) {
  const evidence = normalizeJobStatusEvidence(value);
  const { changed } = value;
  if (
    typeof changed !== "boolean" ||
    changed !== (evidence.revision !== request.expectedRevision)
  ) {
    throw new Error("API returned an invalid work status receipt.");
  }
  return { ...evidence, changed };
}

// Only two valid references can contradict an otherwise compatible receipt.
export function hasConsistentCompilationEvent(before, after, compilationChanged) {
  const prior = before.compilationEventId;
  const next = after.compilationEventId;
  return (
    !isNonemptyGuid(prior) ||
    !isNonemptyGuid(next) ||
    (prior.toLowerCase() !== next.toLowerCase()) === compilationChanged
  );
}

export function sameJobStatusEvidence(before, after) {
  const oldQc = before.qc;
  const nextQc = after.qc;
  return (
    before.status === after.status &&
    before.revision === after.revision &&
    before.updatedAtUtc === after.updatedAtUtc &&
    before.updatedBy === after.updatedBy &&
    hasConsistentCompilationEvent(before, after, false) &&
    oldQc?.status === nextQc?.status &&
    oldQc?.updatedAtUtc === nextQc?.updatedAtUtc &&
    oldQc?.updatedBy === nextQc?.updatedBy &&
    oldQc?.rejection?.eventId?.toLowerCase() === nextQc?.rejection?.eventId?.toLowerCase() &&
    oldQc?.rejection?.reason === nextQc?.rejection?.reason &&
    oldQc?.rejection?.occurredAtUtc === nextQc?.rejection?.occurredAtUtc &&
    oldQc?.rejection?.actor === nextQc?.rejection?.actor
  );
}

export function normalizeJobQcReceipt(value, request, prior) {
  const { changed, ...next } = normalizeWorkflowReceipt(value, request);
  const { action, reason } = request;
  const targetQc = { approve: "approved", undoApproval: "pending", reject: "notReady" }[action];
  const priorQc = prior?.qc?.status;
  const invalid = () => new Error("API returned an invalid QC receipt.");
  if (
    !prior ||
    prior.revision !== request.expectedRevision ||
    prior.status === "todo" ||
    next.qc.status !== targetQc
  ) {
    throw invalid();
  }
  if (!changed) {
    if (action === "reject" || priorQc !== targetQc || !sameJobStatusEvidence(prior, next)) {
      throw invalid();
    }
  } else if (action === "reject") {
    if (
      priorQc !== "pending" ||
      next.status !== "todo" ||
      !hasConsistentCompilationEvent(prior, next, true) ||
      next.qc.rejection?.reason !== trimQcReason(reason)
    ) {
      throw invalid();
    }
  } else if (
    priorQc !== (action === "approve" ? "pending" : "approved") ||
    next.qc.updatedAtUtc === null ||
    next.status !== prior.status ||
    next.updatedAtUtc !== prior.updatedAtUtc ||
    next.updatedBy !== prior.updatedBy ||
    !hasConsistentCompilationEvent(prior, next, false)
  ) {
    throw invalid();
  }
  return { ...next, changed };
}
