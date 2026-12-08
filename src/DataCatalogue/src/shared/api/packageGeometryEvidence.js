export const GEOMETRY_FIELDS = [
  "aoi",
  "detailedGeometry.points",
  "detailedGeometry.curves",
  "detailedGeometry.surfaces",
];
export const GEOMETRY_LABELS = ["Simplified AOI", "Points", "Curves", "Surfaces"];
const TYPES = ["point", "multipoint", "polyline", "polygon", "other"];

export const geometryModes = (index) => [
  "replace",
  index === 0 ? "calculate" : "clear",
  "restoreOriginal",
];

export const isGeometryCount = (value) =>
  value === null || (Number.isInteger(value) && value >= 0 && value <= 2147483647);

export function isGeometrySummary(value, index, { allowMissingAoi = false } = {}) {
  const { present, featureCount, partCount, positionCount, geometryTypes } = value ?? {};
  if (
    typeof present !== "boolean" ||
    featureCount === null ||
    !isGeometryCount(featureCount) ||
    !isGeometryCount(partCount) ||
    !isGeometryCount(positionCount) ||
    !Array.isArray(geometryTypes)
  )
    return false;
  if (!present) {
    return (
      (index !== 0 || allowMissingAoi) &&
      featureCount === 0 &&
      partCount === 0 &&
      positionCount === 0 &&
      !geometryTypes.length
    );
  }
  const indices = geometryTypes.map((type) => TYPES.indexOf(type));
  if (
    featureCount < 1 ||
    (index !== 1 && featureCount !== 1) ||
    (positionCount !== null && positionCount < featureCount) ||
    !indices.length ||
    indices.length > featureCount ||
    indices.some((type, i) => type <= (indices[i - 1] ?? -1))
  )
    return false;
  const [type] = geometryTypes;
  if (partCount > 0 && geometryTypes.every((kind) => kind === "point" || kind === "multipoint"))
    return false;
  if (geometryTypes.some((kind) => kind === "polyline" || kind === "polygon") && partCount === 0)
    return false;
  if (geometryTypes.length !== 1 || positionCount === null) return true;
  if (type === "point") return positionCount === featureCount;
  return positionCount >= partCount * ({ polyline: 2, polygon: 4 }[type] ?? 0);
}

export function isGeometryHistoryChange(value) {
  const groups = value?.groups;
  if (!Array.isArray(groups) || !groups.length || groups.length > GEOMETRY_FIELDS.length)
    return false;
  let previous = -1;
  for (const group of groups) {
    const { field, mode, before, after } = group ?? {};
    const index = GEOMETRY_FIELDS.indexOf(field);
    if (
      index <= previous ||
      !geometryModes(index).includes(mode) ||
      !isGeometrySummary(before, index) ||
      !isGeometrySummary(after, index)
    )
      return false;
    previous = index;
    if (mode === "clear" && (!before.present || after.present)) return false;
    if (mode === "restoreOriginal" && !before.present && !after.present) return false;
    if (mode === "replace" || mode === "calculate") {
      const expected = [["polygon"], ["point", "multipoint"], ["polyline"], ["polygon"]][index];
      if (!after.present || !after.geometryTypes.every((type) => expected.includes(type)))
        return false;
    }
  }
  return true;
}

export function geometrySummaryLabel(summary) {
  if (!summary) return "Unavailable";
  if (!summary.present) return "Absent";
  return [
    `${summary.featureCount} feature(s)`,
    `${summary.partCount ?? "Unknown"} part(s)`,
    `${summary.positionCount ?? "Unknown"} position(s)`,
    summary.geometryTypes.join(", "),
  ].join(" · ");
}
