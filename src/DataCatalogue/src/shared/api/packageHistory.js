import {
  derivedQcStatus,
  isNonemptyGuid,
  isQcReason,
  isWireJobStatus,
  isWorkflowActor,
  trimQcReason,
} from "./jobStatusEvidence.js";
import { isGeometryHistoryChange } from "./packageGeometryEvidence.js";
import {
  exceedsDescriptionSnapshotBound,
  isDescriptionSnapshot,
} from "../domain/packageDescriptions.js";
import { historyUtcKey, isUtcTimestamp } from "../domain/historyPresentation.js";
import { isPackageOperationId } from "./packageComments.js";
import { METADATA_FIELDS } from "../domain/packageMetadata.js";
import { normalizeSeverity } from "../domain/severity.js";
import { hasBindingCommentText } from "./bindingComments.js";

const EVENT_TYPES = new Set([
  "packageCreated",
  "severityUpdated",
  "metadataUpdated",
  "descriptionsUpdated",
  "detailedGeometryAdded",
  "geometryReplaced",
  "pipelineAssigned",
  "pipelineUnassigned",
  "bindingCommentAdded",
  "jobStatusChanged",
  "jobQcChanged",
  "packageDiscarded",
  "packageReopened",
]);
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
function invalidHistory() {
  return new Error("API returned invalid Package history.");
}

function optionalText(value) {
  if (value === null || value === undefined) return null;
  if (typeof value !== "string" || !value.trim()) throw invalidHistory();
  return value;
}

function normalizeEditFields(item, severity, actor) {
  const { changes, editOperationId } = item;
  const isMetadata = item.eventType === "metadataUpdated";
  const allowed = isMetadata ? METADATA_FIELDS : severity !== null ? ["severity"] : [];
  if (
    editOperationId !== undefined &&
    (!allowed.length ||
      !actor ||
      !isPackageOperationId(editOperationId) ||
      editOperationId.toLowerCase() === item.id.toLowerCase())
  ) {
    throw invalidHistory();
  }
  const normalized = editOperationId ? { editOperationId: editOperationId.toLowerCase() } : {};
  if (changes === undefined) return normalized;
  if (
    !allowed.length ||
    !Array.isArray(changes) ||
    changes.length > allowed.length ||
    (!isMetadata && changes.length !== 1)
  ) {
    throw invalidHistory();
  }
  const seen = new Set();
  normalized.changes = changes.map((change) => {
    const { field, previousValueAvailable, before, after } = change ?? {};
    if (
      !allowed.includes(field) ||
      seen.has(field) ||
      typeof previousValueAvailable !== "boolean" ||
      (!previousValueAvailable && before !== null) ||
      (previousValueAvailable && before === after) ||
      (before !== null && typeof before !== "string") ||
      (after !== null && typeof after !== "string") ||
      (!isMetadata && (after !== severity || normalizeSeverity(before) !== before))
    ) {
      throw invalidHistory();
    }
    seen.add(field);
    return { field, previousValueAvailable, before, after };
  });
  return normalized;
}

function normalizeDescriptionChange(item, actor) {
  if (item.eventType !== "descriptionsUpdated") {
    if (Object.hasOwn(item, "descriptionChange")) throw invalidHistory();
    return {};
  }
  const { descriptionChange, editOperationId } = item;
  const { previousValueAvailable, before, after } = descriptionChange ?? {};
  if (
    !actor ||
    !isPackageOperationId(editOperationId) ||
    editOperationId.toLowerCase() === item.id.toLowerCase() ||
    Object.hasOwn(item, "changes") ||
    Object.hasOwn(item, "operationId") ||
    typeof previousValueAvailable !== "boolean" ||
    (!previousValueAvailable && before !== null) ||
    !isDescriptionSnapshot(before) ||
    !Array.isArray(after) ||
    !isDescriptionSnapshot(after) ||
    exceedsDescriptionSnapshotBound(before) ||
    exceedsDescriptionSnapshotBound(after)
  ) {
    throw invalidHistory();
  }
  return {
    editOperationId: editOperationId.toLowerCase(),
    descriptionChange: { previousValueAvailable, before, after },
  };
}

function normalizeJobStatusChange(item, actor) {
  if (item.eventType !== "jobStatusChanged") {
    if (Object.hasOwn(item, "jobStatusChange")) throw invalidHistory();
    return {};
  }
  const { workspaceId, assignmentRoundId, before, after, workspaceName } =
    item.jobStatusChange ?? {};
  if (
    !actor ||
    !/^[^\p{Cc}]+$/u.test(actor) ||
    typeof workspaceId !== "string" ||
    workspaceId.length !== 36 ||
    !GUID.test(workspaceId) ||
    typeof assignmentRoundId !== "string" ||
    assignmentRoundId.length !== 36 ||
    !GUID.test(assignmentRoundId) ||
    assignmentRoundId === "00000000-0000-0000-0000-000000000000" ||
    !isWireJobStatus(before) ||
    !isWireJobStatus(after) ||
    before === after ||
    Object.hasOwn(item, "operationId")
  ) {
    throw invalidHistory();
  }
  return {
    jobStatusChange: {
      workspaceId,
      assignmentRoundId,
      before,
      after,
      workspaceName: optionalText(workspaceName),
    },
  };
}

function normalizeJobQcChange(item, actor) {
  if (item.eventType !== "jobQcChanged") {
    if (Object.hasOwn(item, "jobQcChange")) throw invalidHistory();
    return {};
  }
  const {
    workspaceId,
    workspaceName,
    assignmentRoundId,
    action,
    compilationBefore,
    compilationAfter,
    qcBefore,
    qcAfter,
    reason,
  } = item.jobQcChange ?? {};
  if (
    !isNonemptyGuid(item.id) ||
    !isWorkflowActor(actor) ||
    !isNonemptyGuid(workspaceId) ||
    !isNonemptyGuid(assignmentRoundId) ||
    !isWireJobStatus(compilationBefore) ||
    !isWireJobStatus(compilationAfter) ||
    compilationBefore === "open" ||
    Object.hasOwn(item, "operationId") ||
    Object.hasOwn(item, "editOperationId")
  ) {
    throw invalidHistory();
  }
  const sameCompilation = compilationBefore === compilationAfter;
  const valid = {
    approve: sameCompilation && qcBefore === "pending" && qcAfter === "approved",
    undoApproval: sameCompilation && qcBefore === "approved" && qcAfter === "pending",
    reject: compilationAfter === "open" && qcBefore === "pending" && qcAfter === "notReady",
    compilationChanged:
      !sameCompilation && qcBefore === "approved" && qcAfter === derivedQcStatus(compilationAfter),
  };
  if (
    typeof action !== "string" ||
    !Object.hasOwn(valid, action) ||
    !valid[action] ||
    (action === "reject" ? !isQcReason(reason) || reason !== trimQcReason(reason) : reason !== null)
  ) {
    throw invalidHistory();
  }
  return {
    jobQcChange: {
      workspaceId,
      workspaceName: optionalText(workspaceName),
      assignmentRoundId,
      action,
      compilationBefore,
      compilationAfter,
      qcBefore,
      qcAfter,
      reason,
    },
  };
}

export function normalizePackageHistoryPage(value, packageId, pageSize, before) {
  if (
    value?.contractVersion !== 5 ||
    value.packageId !== packageId ||
    !Array.isArray(value.items) ||
    value.items.length > pageSize ||
    (value.nextBefore !== null &&
      (typeof value.nextBefore !== "string" || !GUID.test(value.nextBefore)))
  ) {
    throw invalidHistory();
  }
  const seen = new Set();
  const items = value.items.map((item) => {
    const id = item?.id;
    if (
      typeof id !== "string" ||
      !GUID.test(id) ||
      id.toLowerCase() === before?.toLowerCase() ||
      seen.has(id.toLowerCase()) ||
      !EVENT_TYPES.has(item.eventType) ||
      !isUtcTimestamp(item.occurredAtUtc) ||
      (Object.hasOwn(item, "geometryChange") &&
        (item.eventType !== "geometryReplaced" || !isGeometryHistoryChange(item.geometryChange)))
    ) {
      throw invalidHistory();
    }
    seen.add(id.toLowerCase());
    const pipelineId = optionalText(item.pipelineId);
    const pipelineName = optionalText(item.pipelineName);
    const isComment = ["bindingCommentAdded", "packageDiscarded"].includes(item.eventType);
    const isOperation = ["packageDiscarded", "packageReopened"].includes(item.eventType);
    const isBinding = [
      "bindingCommentAdded",
      "pipelineAssigned",
      "pipelineUnassigned",
      "jobStatusChanged",
      "jobQcChanged",
    ].includes(item.eventType);
    const commentText = item.commentText ?? null;
    const actor = optionalText(item.actor);
    const severity = normalizeSeverity(item.severity);
    if (
      (isComment ? !hasBindingCommentText(commentText) || !actor : commentText !== null) ||
      (isOperation &&
        (!actor ||
          !isPackageOperationId(item.operationId) ||
          item.operationId.toLowerCase() === id.toLowerCase())) ||
      isBinding !== Boolean(pipelineId) ||
      (!pipelineId && pipelineName) ||
      (item.eventType === "severityUpdated") !== (severity !== null) ||
      (severity !== null && typeof item.severity !== "string")
    ) {
      throw invalidHistory();
    }
    return {
      id,
      eventType: item.eventType,
      occurredAtUtc: item.occurredAtUtc,
      actor,
      pipelineId,
      pipelineName,
      severity,
      ...(item.eventType === "descriptionsUpdated"
        ? {}
        : normalizeEditFields(item, severity, actor)),
      ...normalizeDescriptionChange(item, actor),
      ...normalizeJobStatusChange(item, actor),
      ...normalizeJobQcChange(item, actor),
      ...(item.geometryChange && { geometryChange: item.geometryChange }),
      ...(isComment ? { commentText } : {}),
      ...(isOperation ? { operationId: item.operationId.toLowerCase() } : {}),
    };
  });
  const nextBefore = value.nextBefore;
  if (
    nextBefore &&
    (items.length !== pageSize || nextBefore.toLowerCase() !== items.at(-1)?.id.toLowerCase())
  ) {
    throw invalidHistory();
  }
  // The API owns sub-millisecond ordering and ties; do not resort by JS Date.
  if (
    items.some(
      (item, i) =>
        i > 0 && historyUtcKey(item.occurredAtUtc) > historyUtcKey(items[i - 1].occurredAtUtc)
    )
  ) {
    throw invalidHistory();
  }
  return { items, nextBefore };
}

export function validateHistoryRequest(pageSize, before) {
  if (!Number.isSafeInteger(pageSize) || pageSize < 1 || pageSize > 100) {
    throw new Error("Package history pageSize must be from 1 to 100.");
  }
  if (before != null && (typeof before !== "string" || !GUID.test(before))) {
    throw new Error("Invalid Package history continuation.");
  }
}
