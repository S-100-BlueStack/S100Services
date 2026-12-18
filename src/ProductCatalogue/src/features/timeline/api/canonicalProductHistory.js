import { projectProductionHistory } from "../model/productionHistory.js";
import { apiGet } from "../../../shared/api/apiClient.js";
import { lifecycleLabel } from "../../dataSources/domain/packageLifecycle.js";
import { validId } from "../../products/domain/schedulerJob.js";
import { normalizeProductHistoryResponse } from "../model/productHistoryTypes.js";

function requireEvidence(condition) {
  if (!condition) throw new Error("Product History contains invalid or contradictory evidence.");
}

const read = (row, key) => row?.[key] ?? row?.[key[0].toUpperCase() + key.slice(1)];
const identity = (row, key) => {
  const value = read(row, key);
  if (value == null) return null;
  requireEvidence(typeof value === "string" && value.trim());
  return value.toLowerCase();
};

export async function fetchCanonicalProductHistory(
  name,
  { get = apiGet, productId, signal, specification } = {}
) {
  const payload = await get(
    `products/${encodeURIComponent(name)}/history`,
    `Product history request failed for ${name}`,
    { signal, timeoutMs: 15000, cache: "no-store" }
  );
  const records = read(payload, "events");
  const candidates = read(payload, "candidates");
  requireEvidence(Array.isArray(records) && Array.isArray(candidates));
  const attempts = new Map();
  let owner = productId?.toLowerCase();
  function ownership(row) {
    const product = identity(row, "productId");
    const packageId = identity(row, "packageId");
    const candidateId = identity(row, "candidateId");
    if (productId) {
      requireEvidence(
        validId(product) && validId(packageId) && (!candidateId || validId(candidateId))
      );
    }
    if (product) {
      owner ??= product;
      requireEvidence(product === owner);
    }
    return { productId: product, packageId, candidateId };
  }
  for (const row of candidates) {
    const ids = ownership(row);
    const edition = read(row, "edition");
    const update = read(row, "update");
    requireEvidence(
      ids.candidateId && ids.productId && ids.packageId && !attempts.has(ids.candidateId)
    );
    requireEvidence([edition, update].every((v) => Number.isSafeInteger(v) && v >= 0));
    attempts.set(ids.candidateId, {
      ...ids,
      number: attempts.size + 1,
      edition,
      update,
      outcome: read(row, "outcome"),
      validationPassed: read(row, "validationPassed"),
      files: [],
    });
  }

  const seen = new Set();
  const events = records.map((row) => {
    const ids = ownership(row);
    const id = read(row, "eventId");
    const timestamp = read(row, "atUtc");
    const operation = read(row, "operation");
    const actor = read(row, "actor");
    requireEvidence(actor == null || typeof actor === "string");
    requireEvidence(Number.isSafeInteger(id) && id > 0 && !seen.has(id));
    seen.add(id);
    requireEvidence(typeof timestamp === "string" && Number.isFinite(Date.parse(timestamp)));
    requireEvidence(typeof operation === "string" && operation.trim());
    const attempt = attempts.get(ids.candidateId);
    // Membership may change. Match the package recorded at the time of the event.
    if (ids.candidateId) {
      requireEvidence(
        attempt && attempt.packageId === ids.packageId && attempt.productId === ids.productId
      );
    }
    const raw = read(row, "status");
    const label = lifecycleLabel(raw);
    const status = label === "Unknown" && typeof raw === "string" ? raw : label;
    return {
      ...ids,
      attemptNumber: attempt?.number,
      id: String(id),
      datasetName: name,
      timestamp,
      actor,
      type: "note",
      rawType: operation,
      rawStatus: raw,
      sourceKind: "package-history",
      source: "Backend",
      title: operation.replace(/([a-z])([A-Z])/g, "$1 $2"),
      description: `Status: ${status}`,
      details: [
        { label: "Status", value: status },
        ...(attempt
          ? [
              { label: "Edition", value: attempt.edition },
              { label: "Update", value: attempt.update },
            ]
          : []),
      ],
    };
  });
  events.sort((a, b) => Number(b.id) - Number(a.id));
  const history = normalizeProductHistoryResponse({
    endpointAvailable: true,
    datasetName: name,
    source: "backend",
    events,
  });
  history.specification = specification;
  history.deliveries = projectDeliveries(candidates, attempts);
  history.attempts = [...attempts.values()].reverse();
  return projectProductionHistory(history, specification);
}

function validInstant(value) {
  return (
    typeof value === "string" &&
    /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$/.test(value) &&
    Number.isFinite(Date.parse(value))
  );
}

// Delivery IDs are unique across the Product. Never pick a winner among conflicting rows.
function projectDeliveries(candidates, attempts) {
  const unavailable = { unavailable: true, items: [] };
  const seen = new Set();
  const items = [];
  for (const candidate of candidates) {
    const rows = read(candidate, "deliveries");
    if (rows === undefined) continue;
    if (!Array.isArray(rows)) return unavailable;
    const attempt = attempts.get(identity(candidate, "candidateId"));
    const { candidateId, productId, packageId, edition, update } = attempt;
    const jobs = new Set();
    for (const row of rows) {
      const deliveryId = read(row, "deliveryId");
      const jobId = read(row, "jobId");
      const owner = read(row, "candidateId");
      const state = read(row, "state");
      const mode = read(row, "mode");
      const decision = read(row, "decision") ?? null;
      const reservedAt = read(row, "reservedAtUtc");
      const completedAt = read(row, "completedAtUtc") ?? null;
      const acknowledgedAt = read(row, "acknowledgedAtUtc") ?? null;
      const reason = read(row, "reason");
      if (
        ![deliveryId, jobId, owner, productId, packageId].every(validId) ||
        owner.toLowerCase() !== candidateId ||
        seen.has(deliveryId.toLowerCase()) ||
        jobs.has(jobId.toLowerCase()) ||
        !["Live", "Simulation"].includes(mode) ||
        !["Reserved", "Uncertain", "Absent", "Delivered"].includes(state) ||
        ![null, "Accepted", "Rejected"].includes(decision) ||
        !validInstant(reservedAt) ||
        (completedAt !== null &&
          (state !== "Delivered" ||
            !validInstant(completedAt) ||
            Date.parse(completedAt) < Date.parse(reservedAt))) ||
        (decision !== null) !== (acknowledgedAt !== null) ||
        (acknowledgedAt !== null &&
          (state !== "Delivered" ||
            !validInstant(acknowledgedAt) ||
            Date.parse(acknowledgedAt) < Date.parse(completedAt ?? reservedAt)))
      ) {
        return unavailable;
      }
      seen.add(deliveryId.toLowerCase());
      jobs.add(jobId.toLowerCase());
      items.push({
        deliveryId,
        candidateId,
        jobId,
        edition,
        update,
        mode,
        state,
        decision,
        reservedAt,
        completedAt,
        acknowledgedAt,
        reason: decision && typeof reason === "string" ? reason.trim() : null,
      });
    }
  }
  items.sort((a, b) => Date.parse(b.reservedAt) - Date.parse(a.reservedAt));
  return items.length ? { unavailable: false, items } : null;
}
