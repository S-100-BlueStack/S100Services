import { severityChipPresentation } from "./severity.js";

export const METADATA_FIELDS = [
  "metaData.title",
  "metaData.type",
  "metaData.source",
  "metaData.refId",
];
export const PACKAGE_EDIT_FIELDS = [...METADATA_FIELDS, "severity"];
export const PACKAGE_FIELD_LABELS = Object.freeze({
  "metaData.title": "Title",
  "metaData.type": "Source type",
  "metaData.source": "Source name",
  "metaData.refId": "Reference ID",
  severity: "Severity",
  descriptions: "Descriptions",
});

export function packageValueLabel(field, value) {
  if (value === null) return "Unspecified";
  if (field !== "severity") return JSON.stringify(value);
  const { label, exactLabel } = severityChipPresentation(value);
  if (exactLabel) return `${label} (${exactLabel})`;
  return label === "Not prioritized" ? `${label} (${value})` : label;
}
