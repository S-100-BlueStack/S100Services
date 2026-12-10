import { compareSeverity } from "../../../shared/domain/severity.js";

export function compareLiveJobs(a, b) {
  return compareSeverity(a.severity, b.severity) || a.id.localeCompare(b.id);
}
