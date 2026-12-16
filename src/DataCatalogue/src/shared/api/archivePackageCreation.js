import { requireReferenceAcknowledgement } from "./packageReferences.js";
import { normalizePackage } from "./catalogueService.js";
import { UNPRIORITIZED_SEVERITY } from "../domain/severity.js";

const DATABASE = /^database:\/\/([a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12})\/?$/i;
const canonical = (id) => typeof id === "string" && /^[a-z0-9]{18}$/.test(id);

function attachment(uri) {
  const uuid = typeof uri === "string" && DATABASE.exec(uri)?.[1];
  return uuid && /[1-9a-f]/i.test(uuid) ? uuid.toLowerCase() : null;
}

function locationId(location, endpoint) {
  if (!location || /[\s\\?#]/.test(location)) return null;
  try {
    const request = new URL(endpoint, globalThis.location?.href ?? "https://local.invalid");
    const id = location.split("/").at(-1);
    const path = `${request.pathname}/${id}`;
    // Compare the actual route before URL parsing can erase credentials or dot segments.
    if (canonical(id) && [path, request.origin + path, `packages/${id}`].includes(location)) {
      return id;
    }
  } catch {
    // An inaccessible Location is normal across origins.
  }
  return null;
}

function verifyMetadata(item, id, receipt) {
  requireReferenceAcknowledgement(item, receipt);
  if (
    !canonical(id) ||
    item.id !== id ||
    item.category !== receipt.category ||
    !attachment(receipt.absoluteUri) ||
    attachment(item.sourceReadback) !== attachment(receipt.absoluteUri) ||
    typeof item.shortId !== "string" ||
    !/^.+-\d{3,}-\d{2}$/.test(item.shortId) ||
    typeof item.assignmentStatus !== "string" ||
    [item.title, item.references, item.type, item.publication].some(
      (value) => value != null && typeof value !== "string"
    ) ||
    !Array.isArray(item.pipelineIds)
  ) {
    throw new Error("Package identity, source or metadata could not be verified.");
  }
  return item;
}

function createOutcome(raw, receipt, code, routeId, invalidLocation, message) {
  const bodyId = canonical(raw?.id) ? raw.id : null;
  const matches = attachment(raw?.absoluteUri) === attachment(receipt.absoluteUri);
  const evidence = { code, routeId, bodyId, invalidLocation };
  if (
    (routeId && bodyId && bodyId !== routeId) ||
    (raw?.category != null && raw.category !== receipt.category) ||
    (raw?.absoluteUri != null && !matches)
  ) {
    return {
      status: "unknown",
      evidence,
      message: "Conflicting Package receipt. Review with an operator.",
    };
  }
  const knownId = routeId ?? (matches && raw?.category === receipt.category ? bodyId : null);
  const acknowledged = code === 201 && Boolean(knownId);
  if (acknowledged && bodyId && !invalidLocation) {
    try {
      const item = verifyMetadata(
        { ...normalizePackage(raw), sourceReadback: raw.absoluteUri, fileName: raw.fileName },
        knownId,
        receipt
      );
      if (
        item.severity === UNPRIORITIZED_SEVERITY &&
        [item.title, item.references, item.type, item.publication, item.fileName].every(
          (value) => typeof value === "string" && value.trim()
        ) &&
        typeof raw.metaData?.title === "string" &&
        item.descriptionEntries.length > 0 &&
        item.descriptionEntries.length === raw.descriptions.length &&
        item.descriptionEntries.every((entry) => entry.description.trim())
      ) {
        return { status: "confirmed", item, evidence, knownId, acknowledged };
      }
    } catch (error) {
      // The write acknowledgement survives a malformed metadata projection.
      message ??= error.message;
    }
  }
  return {
    status: "unknown",
    knownId,
    acknowledged,
    evidence,
    message: message || "Incomplete Package receipt.",
  };
}

export function createArchivePackageService({ client, catalogue, timeoutMs = 30_000 }) {
  return {
    async upload(file, category) {
      let code;
      try {
        const signal = AbortSignal.timeout(timeoutMs);
        const raw = await client.uploadPackageArchive(file, {
          signal,
          onResponse: (status) => (code = status),
        });
        signal.throwIfAborted();
        if (code === 201 && attachment(raw?.absoluteUri)) {
          return { receipt: { category, absoluteUri: raw.absoluteUri } };
        }
        throw new Error("No usable upload receipt.");
      } catch (error) {
        return {
          status: [400, 401, 403, 413].includes(code) ? "rejected" : "unknown",
          code,
          message: code === 413 ? "The host rejected the request size." : error.message,
        };
      }
    },
    async create(receipt) {
      let code;
      let routeId = null;
      let invalidLocation = false;
      let raw;
      try {
        const signal = AbortSignal.timeout(timeoutMs);
        raw = await client.postArchivePackage(receipt, {
          signal,
          onResponse(status, location, endpoint) {
            code = status;
            routeId = locationId(location, endpoint);
            invalidLocation = location != null && !routeId;
          },
        });
        signal.throwIfAborted();
      } catch (error) {
        if ([400, 401, 403, 404, 409].includes(code)) {
          return { status: "rejected", code, unavailable: code === 404, message: error.message };
        }
        return createOutcome(raw, receipt, code, routeId, invalidLocation, error.message);
      }
      return createOutcome(raw, receipt, code, routeId, invalidLocation);
    },
    async reconcile(id, receipt, { signal }) {
      if (!canonical(id)) throw new Error("No trusted Package ID.");
      const read = AbortSignal.any([signal, AbortSignal.timeout(timeoutMs)]);
      const item = await catalogue.package(id, { archiveReadback: true, signal: read });
      read.throwIfAborted();
      // Current descriptions, severity and assignments can differ after authorized edits.
      return verifyMetadata(item, id, receipt);
    },
  };
}
