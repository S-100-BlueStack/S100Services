const STATUS_PRESENTATION = new Map([
  ["idle", ["Idle", "neutral"]],
  ["changesdetected", ["Changes detected", "neutral"]],
  ["exporting", ["Exporting", "active"]],
  ["exported", ["Exported", "neutral"]],
  ["validating", ["Validating", "active"]],
  ["readyfordistribution", ["Ready for distribution", "neutral"]],
  ["intransit", ["In transit", "active"]],
  ["acceptedfordistribution", ["Accepted for distribution", "neutral"]],
  ["cataloguing", ["Cataloguing", "active"]],
  ["error", ["Error", "danger"]],
  ["rejected", ["Rejected", "danger"]],
  ["active", ["Active", "active"]],
  ["completed", ["Completed", "positive"]],
  ["failed", ["Failed", "danger"]],
]);

export function normalizeDashboardStatus(value) {
  const token = typeof value === "string" ? value.trim().toLowerCase() : "";
  return STATUS_PRESENTATION.has(token) ? token : null;
}

export function formatDashboardStatus(value) {
  return STATUS_PRESENTATION.get(normalizeDashboardStatus(value))?.[0] ?? "Unknown";
}

export function getDashboardStatusTone(value) {
  return STATUS_PRESENTATION.get(normalizeDashboardStatus(value))?.[1] ?? "neutral";
}
