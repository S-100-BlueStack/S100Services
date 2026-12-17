// Named wire lifecycle values are independent of historical numeric presentation IDs.
const lifecycle = Object.freeze({
  Idle: [1, 0, "Idle"],
  ChangesDetected: [8, 8, "Changes detected"],
  Exporting: [9, 9, "Exporting"],
  Exported: [2, 9, "Exported"],
  Validating: [10, 9, "Validating"],
  ReadyForDistribution: [11, 2, "Ready for distribution"],
  InTransit: [6, 3, "In transit"],
  AcceptedForDistribution: [12, 12, "Accepted for distribution"],
  Cataloguing: [16, 16, "Cataloguing"],
  Error: [15, 4, "Error"],
  Rejected: [7, 7, "Rejected"],
});

function readLifecycle(value) {
  return typeof value === "string" && Object.hasOwn(lifecycle, value)
    ? lifecycle[value]
    : undefined;
}

export function lifecycleProductStatus(value) {
  return readLifecycle(value)?.[0];
}

export function lifecyclePackageStatus(value, held) {
  return held === true ? 5 : readLifecycle(value)?.[1];
}

export function lifecycleLabel(value) {
  return readLifecycle(value)?.[2] ?? "Unknown";
}

export function packageLifecycleLabel(observation) {
  const label = lifecycleLabel(observation?.lifecycleStatus);
  const held = observation?.held ? `Hold · ${label}` : label;
  return observation?.catalogueConflict ? `${held} · Catalogue conflict` : held;
}

export const PACKAGE_LIFECYCLE_OPTIONS = Object.freeze([
  { Id: 0, Name: "Idle" },
  { Id: 8, Name: "Changes detected" },
  { Id: 9, Name: "In production" },
  { Id: 2, Name: "Ready" },
  { Id: 3, Name: "In transit" },
  { Id: 12, Name: "Accepted for distribution" },
  { Id: 16, Name: "Cataloguing" },
  { Id: 4, Name: "Error" },
  { Id: 7, Name: "Rejected" },
  { Id: 5, Name: "Hold" },
  { Id: "unknown", Name: "Unknown" },
]);

export function migratePackageLifecycleFilter(values) {
  const old = new Set(values);
  const oldDefault = ["2", "3", "4", "5"];
  if (
    !old.has("0") &&
    oldDefault.every((value) => old.has(value)) &&
    [...old].every((value) => [...oldDefault, "8", "in-production", "unknown"].includes(value))
  ) {
    return PACKAGE_LIFECYCLE_OPTIONS.filter(({ Id }) => Id !== 0).map(({ Id }) => String(Id));
  }
  const mapped = new Set();
  for (const value of old) {
    if (value === "in-production") mapped.add("9");
    else if (value === "2") {
      mapped.add("2");
      mapped.add("12");
      mapped.add("16");
    } else if (value === "4") {
      mapped.add("4");
      mapped.add("7");
    } else if (["0", "3", "5", "8", "unknown"].includes(value)) mapped.add(value);
  }
  return [...mapped];
}

export function createPackageLifecycleFilter() {
  return {
    fieldName: "packageLifecycleMapState",
    options: PACKAGE_LIFECYCLE_OPTIONS,
    readValues: (graphic) => [
      String(graphic?.attributes?.workUnitStatus?.packageStatus ?? "unknown"),
    ],
    legacyFields: ["packageMapState", "packageStatus"],
    migrateValues: migratePackageLifecycleFilter,
  };
}

// S-128 specificUsage navigation purposes; unknown codes remain visible as raw values.
export const SPECIFIC_USAGE_OPTIONS = Object.freeze([
  { Id: 1, Name: "Overview" },
  { Id: 2, Name: "General" },
  { Id: 3, Name: "Coastal" },
  { Id: 4, Name: "Approach" },
  { Id: 5, Name: "Harbour" },
]);
