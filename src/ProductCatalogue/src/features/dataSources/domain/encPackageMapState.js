import { ENC_PACKAGE_STATUSES, normalizeEncPackageStatus } from "./encPackageStatus.js";
import { findPackageStatusMember, packageDatasetKey } from "./encPackageStatusObservation.js";

const production = Object.freeze({ Id: "in-production", Name: "In production" });
const options = Object.freeze([
  ...ENC_PACKAGE_STATUSES.map(({ id, label }) => Object.freeze({ Id: id, Name: label })),
  production,
  Object.freeze({ Id: "unknown", Name: "Unknown" }),
]);

// Only committed, identity-matched candidate observations can refine Idle. They may
// describe reserved work, so this projection says nothing about worker execution.
export function projectEncPackageMapState(attributes, workUnit) {
  const observation = attributes?.workUnitStatus;
  if (observation?.lifecycleStatus !== undefined) {
    return { value: String(observation.packageStatus ?? "unknown"), activity: null };
  }
  const status = normalizeEncPackageStatus(observation?.packageStatus);
  if (status !== 0) {
    return { value: status === undefined ? "unknown" : String(status), activity: null };
  }

  const primary = packageDatasetKey(attributes.datasetName);
  if (primary && workUnit?.kind === "package") {
    for (const { key } of workUnit.members ?? []) {
      const name = packageDatasetKey(attributes.workUnitMetadata?.members?.[key]?.datasetName);
      if (!name || (key === workUnit.primaryMemberKey) !== (name === primary)) continue;
      const member = findPackageStatusMember(observation.members, key, name);
      if (member?.status === 9 || member?.status === 10) {
        return { value: production.Id, activity: production.Name };
      }
    }
  }
  return { value: "0", activity: null };
}

function migrateAggregateValues(values) {
  // Snapshots cannot distinguish either historical default from an identical manual set.
  const required = ["2", "3", "4", "5"];
  const expectedSize = required.length + Number(values.has("8")) + Number(values.has("unknown"));
  if (values.size === expectedSize && required.every((value) => values.has(value))) {
    return options.filter(({ Id }) => Id !== 0).map(({ Id }) => String(Id));
  }
  return values.has("0") ? [...values, production.Id] : values;
}

export function createEncPackageMapFilter(workUnit) {
  return {
    fieldName: "packageMapState",
    options,
    readValues: (graphic) => [projectEncPackageMapState(graphic?.attributes, workUnit).value],
    legacyField: "packageStatus",
    migrateValues: migrateAggregateValues,
  };
}
