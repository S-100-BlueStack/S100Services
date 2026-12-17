import { apiGet } from "../../../shared/api/apiClient.js";
import {
  PRODUCT_HISTORY_EVENT_TYPE,
  PRODUCT_HISTORY_SOURCE,
  normalizeProductHistoryResponse,
} from "../../timeline/model/productHistoryTypes.js";
import { formatDashboardStatus } from "../domain/dashboardStatus.js";

export async function fetchDashboardProductHistory(datasetName, { get = apiGet } = {}) {
  const name = String(datasetName ?? "").trim();
  if (!name) throw new Error("The activity does not identify a Product.");

  const payload = await get(
    `products/${encodeURIComponent(name)}/history`,
    `Product history request failed for ${name}`
  );
  const records = payload?.events ?? payload?.Events;
  const candidates = payload?.candidates ?? payload?.Candidates;
  if (!Array.isArray(records) || !Array.isArray(candidates)) {
    throw new Error("Product History response is invalid.");
  }

  // Events carry historical state; a candidate's current status is not the event's outcome.
  const read = (record, field) =>
    record?.[field] ?? record?.[field[0].toUpperCase() + field.slice(1)];
  const byCandidate = new Map(
    candidates.map((candidate) => [read(candidate, "candidateId"), candidate])
  );
  const events = records.map((record) => {
    const id = read(record, "eventId");
    const timestamp = read(record, "atUtc");
    const operation = read(record, "operation");
    if (
      id == null ||
      typeof operation !== "string" ||
      !operation.trim() ||
      typeof timestamp !== "string" ||
      !Number.isFinite(Date.parse(timestamp))
    ) {
      throw new Error("Product History contains an invalid event.");
    }
    const candidateId = read(record, "candidateId");
    const candidate = candidateId ? byCandidate.get(candidateId) : null;
    const productId = read(record, "productId");
    const packageId = read(record, "packageId");
    const ownsCandidate =
      candidate &&
      productId &&
      packageId &&
      read(candidate, "productId") === productId &&
      read(candidate, "packageId") === packageId;
    const status = formatDashboardStatus(read(record, "status"));
    return {
      id: String(id),
      datasetName: name,
      timestamp,
      type: PRODUCT_HISTORY_EVENT_TYPE.NOTE,
      sourceKind: "package-history",
      source: "Backend",
      title: operation,
      actor: read(record, "actor"),
      description: `Status: ${status}`,
      details: [
        { label: "Status", value: status },
        ...(ownsCandidate
          ? [
              { label: "Edition", value: read(candidate, "edition") },
              { label: "Update", value: read(candidate, "update") },
            ]
          : []),
      ],
    };
  });

  return normalizeProductHistoryResponse({
    endpointAvailable: true,
    datasetName: name,
    source: PRODUCT_HISTORY_SOURCE.BACKEND,
    events,
  });
}
