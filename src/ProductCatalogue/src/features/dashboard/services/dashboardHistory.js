import { fetchCanonicalProductHistory } from "../../timeline/api/canonicalProductHistory.js";

export async function fetchDashboardProductHistory(datasetName, options = {}) {
  const name = String(datasetName ?? "").trim();
  if (!name) throw new Error("The activity does not identify a Product.");
  return fetchCanonicalProductHistory(name, options);
}
