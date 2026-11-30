const STATUS_LABELS = Object.freeze({
  Idle: "Idle",
  Exporting: "Exporting",
  Error: "Export failed",
  ReadyForDistribution: "Ready for distribution",
  Sending: "Sending",
  Submitted: "Submitted",
  DeliveryNeedsReview: "Delivery needs review",
  Unknown: "Unknown",
});

export const BATHYMETRIC_SURFACE_STATUS_OPTIONS = Object.freeze(
  Object.entries(STATUS_LABELS).map(([Id, Name]) => Object.freeze({ Id, Name }))
);

export function readBathymetricSurfaceStatus(value) {
  const status =
    typeof value === "string" && Object.hasOwn(STATUS_LABELS, value) ? value : "Unknown";
  return { status, label: STATUS_LABELS[status] };
}
