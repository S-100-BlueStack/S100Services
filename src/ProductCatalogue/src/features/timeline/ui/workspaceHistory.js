import { createHistoryAttempts } from "./historyAttempts.js";
import { appendCandidateDeliveries } from "./icEncDeliveryHistoryView.js";

export function appendWorkspaceDeliveries(container, history) {
  appendCandidateDeliveries(container, history.deliveries, history.specification);
}

export function appendWorkspaceHistory(container, history) {
  const unmatched = history.unmatched?.filter((attempt) => attempt.files.length);
  if (unmatched?.length) container.appendChild(createHistoryAttempts({ ...history, unmatched }));
}
