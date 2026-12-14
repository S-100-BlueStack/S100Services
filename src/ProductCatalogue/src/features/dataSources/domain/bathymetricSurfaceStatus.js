import {
  packageStatusColorConfig,
  statusColorConfig,
} from "../../../shared/config/colorsConfig.js";

// These are presentation references, not conversions to ProductState or EncPackageStatus.
// Submitted does not establish acceptance or publication.
const STATUS_HEADER_COLORS = new Map([
  ["Idle", statusColorConfig[1].header],
  ["Exporting", statusColorConfig[9].header],
  ["ChangesDetected", statusColorConfig[9].header],
  ["Hold", packageStatusColorConfig[5].header],
  ["Error", statusColorConfig[15].header],
  ["ReadyForDistribution", statusColorConfig[11].header],
  ["Sending", statusColorConfig[6].header],
  ["Submitted", statusColorConfig[6].header],
  ["AcceptedForDistribution", statusColorConfig[6].header],
  ["RegistrationFailed", statusColorConfig[15].header],
  ["ValidationNeedsReview", packageStatusColorConfig[5].header],
  ["DeliveryNeedsReview", packageStatusColorConfig[5].header],
]);

const STATUS_LABELS = Object.freeze({
  Idle: "Idle",
  Exporting: "Exporting",
  ChangesDetected: "Changes detected",
  Hold: "Hold",
  Error: "Export failed",
  ReadyForDistribution: "Ready for distribution",
  Sending: "Sending",
  Submitted: "Submitted",
  AcceptedForDistribution: "Accepted - awaiting registration",
  RegistrationFailed: "Registration needs recovery",
  ValidationNeedsReview: "Validation needs review",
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

export function readBathymetricSurfaceStatusHeaderColor(value) {
  return STATUS_HEADER_COLORS.get(value) ?? null;
}
