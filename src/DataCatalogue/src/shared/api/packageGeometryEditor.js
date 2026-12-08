import {
  GEOMETRY_FIELDS,
  geometryModes,
  isGeometryCount,
  isGeometrySummary,
} from "./packageGeometryEvidence.js";

const REVISION = /^[0-9A-F]{64}$/;
const MAX_BYTES = 8_000_000;
const MAX_POSITIONS = 150_000;
const MAX_UNITS = 10_000;
const record = (value) => Boolean(value && typeof value === "object" && !Array.isArray(value));
const reason = (value) => value === null || (typeof value === "string" && Boolean(value.trim()));
const invalid = () => new Error("API returned an invalid Package geometry edit context.");

export function sameGeometryValue(left, right) {
  if (left === right) return true;
  if (Array.isArray(left)) {
    return (
      Array.isArray(right) &&
      left.length === right.length &&
      left.every((value, i) => sameGeometryValue(value, right[i]))
    );
  }
  return (
    record(left) &&
    record(right) &&
    Object.keys(left).length === Object.keys(right).length &&
    Object.keys(left).every(
      (key) => Object.hasOwn(right, key) && sameGeometryValue(left[key], right[key])
    )
  );
}

function storedPosition(value) {
  return (
    Array.isArray(value) &&
    value.length >= 2 &&
    value.length <= 4 &&
    Number.isFinite(value[0]) &&
    Number.isFinite(value[1]) &&
    value.slice(2).every((ordinate) => ordinate === null || Number.isFinite(ordinate))
  );
}

function curveEnd(value) {
  if (storedPosition(value)) return value;
  if (!record(value)) return null;
  const keys = Object.keys(value);
  const [kind] = keys;
  const args = value[kind];
  if (keys.length !== 1 || !Array.isArray(args) || !storedPosition(args[0])) return null;
  if (kind === "c" || kind === "b") {
    const length = kind === "c" ? 2 : 3;
    return args.length === length && args.slice(1).every(storedPosition) ? args[0] : null;
  }
  if (
    kind !== "a" ||
    ![4, 7].includes(args.length) ||
    !storedPosition(args[1]) ||
    ![0, 1].includes(args[2]) ||
    ![0, 1].includes(args[3]) ||
    !args.slice(4).every(Number.isFinite)
  )
    return null;
  return args[0];
}

function storedPart(part, ring, curved) {
  if (!Array.isArray(part) || part.length < (ring && !curved ? 4 : 2) || !storedPosition(part[0]))
    return false;
  let end = part[0];
  let hasCurve = false;
  for (let index = 1; index < part.length; index++) {
    end = curved ? curveEnd(part[index]) : storedPosition(part[index]) && part[index];
    if (!end) return false;
    hasCurve ||= record(part[index]);
  }
  return (
    !ring || ((hasCurve || part.length >= 4) && end[0] === part[0][0] && end[1] === part[0][1])
  );
}

const STORAGE_MEMBERS = ["points", "paths", "curvePaths", "rings", "curveRings", "x", "y"];

function storedShape(value, members, expectedType) {
  if (!record(value) || !record(value.spatialReference)) return false;
  const { wkid, latestWkid, wkt, wkt2 } = value.spatialReference;
  const identifiers = [wkid, latestWkid];
  const definitions = [wkt, wkt2];
  if (
    identifiers.some((id) => id !== undefined && (!Number.isSafeInteger(id) || id <= 0)) ||
    definitions.some((text) => text !== undefined && (typeof text !== "string" || !text.trim())) ||
    ![...identifiers, ...definitions].some((entry) => entry !== undefined)
  )
    return false;
  if (["hasZ", "hasM"].some((key) => Object.hasOwn(value, key) && typeof value[key] !== "boolean"))
    return false;

  const storedMembers = STORAGE_MEMBERS.filter((key) => Object.hasOwn(value, key));
  if (
    expectedType === "point" &&
    storedMembers.length === 2 &&
    storedMembers[0] === "x" &&
    storedMembers[1] === "y"
  ) {
    return (
      Number.isFinite(value.x) &&
      Number.isFinite(value.y) &&
      ["z", "m"].every((key) => value[key] == null || Number.isFinite(value[key]))
    );
  }
  const [member] = storedMembers;
  if (storedMembers.length !== 1 || !members.includes(member)) return false;
  const parts = value[member];
  if (!Array.isArray(parts) || !parts.length) return false;
  if (member === "points") return parts.every(storedPosition);
  const ring = member === "rings" || member === "curveRings";
  const curved = member === "curvePaths" || member === "curveRings";
  return parts.every((part) => storedPart(part, ring, curved));
}

function readGroups(value) {
  if (
    !record(value) ||
    !storedShape(value.aoi, ["rings", "curveRings"]) ||
    !(value.detailedGeometry === null || record(value.detailedGeometry))
  )
    throw invalid();
  const details = value.detailedGeometry;
  if (
    details &&
    (!Array.isArray(details.points) ||
      !details.points.every((shape) => storedShape(shape, ["points"], "point")) ||
      !(details.curves === null || storedShape(details.curves, ["paths", "curvePaths"])) ||
      !(details.surfaces === null || storedShape(details.surfaces, ["rings", "curveRings"])))
  )
    throw invalid();
  return [value.aoi, details?.points ?? [], details?.curves ?? null, details?.surfaces ?? null];
}

export function geometryFromGroups([aoi, points, curves, surfaces]) {
  return {
    aoi,
    detailedGeometry: points.length || curves || surfaces ? { points, curves, surfaces } : null,
  };
}

export function normalizeGeometryEdit(value, id, { original = false } = {}) {
  const groups = readGroups(value);
  const c = value.geometryEditContext;
  if (
    !record(c) ||
    c.contractVersion !== 1 ||
    c.comparisonScope !== "geometry" ||
    c.packageId !== id ||
    (c.editRevision !== null &&
      (typeof c.editRevision !== "string" || !REVISION.test(c.editRevision))) ||
    typeof c.lastUpdatedUtc !== "string" ||
    !Number.isFinite(Date.parse(c.lastUpdatedUtc)) ||
    !reason(c.readOnlyReason) ||
    typeof c.originalAvailable !== "boolean" ||
    (c.readOnlyReason === null && (!c.originalAvailable || !c.editRevision)) ||
    !Array.isArray(c.fields) ||
    c.fields.length !== GEOMETRY_FIELDS.length ||
    Object.hasOwn(c, "originalGeometry") !== original
  )
    throw invalid();
  const complexity = c.currentComplexity;
  if (
    !isGeometryCount(complexity?.positionCount) ||
    !isGeometryCount(complexity?.partAndPointFeatureCount) ||
    !["withinLimit", "overLimit", "unknown"].includes(complexity.limitStatus)
  )
    throw invalid();
  for (const [index, field] of c.fields.entries()) {
    const modes = field?.allowedModes;
    const allowed = geometryModes(index);
    const count = index === 1 ? groups[index].length : Number(Boolean(groups[index]));
    if (
      field?.field !== GEOMETRY_FIELDS[index] ||
      !Array.isArray(modes) ||
      modes.some((mode, i) => allowed.indexOf(mode) <= (i ? allowed.indexOf(modes[i - 1]) : -1)) ||
      (c.readOnlyReason !== null && modes.length) ||
      !reason(field.replacementReadOnlyReason) ||
      (field.replacementReadOnlyReason !== null &&
        modes.some((mode) => ["replace", "calculate"].includes(mode))) ||
      !["unchanged", "modified", "unavailable"].includes(field.comparison) ||
      !isGeometrySummary(field.current, index, { allowMissingAoi: true }) ||
      field.current.featureCount !== count ||
      (c.originalAvailable
        ? !isGeometrySummary(field.original, index, { allowMissingAoi: true })
        : field.original !== null) ||
      (!c.originalAvailable && field.comparison !== "unavailable")
    )
      throw invalid();
  }
  const editable = c.fields
    .filter((field) => field.allowedModes.length)
    .map((field) => field.field);
  const modified = c.fields
    .filter((field) => field.comparison === "modified")
    .map((field) => field.field);
  if (
    !sameGeometryValue(c.editableFields, editable) ||
    !sameGeometryValue(
      c.modifiedFields,
      c.fields.some((field) => field.comparison === "unavailable") ? null : modified
    )
  )
    throw invalid();
  if (original && c.originalAvailable !== (c.originalGeometry !== null)) throw invalid();
  const originalGroups =
    original && c.originalGeometry !== null ? readGroups(c.originalGeometry) : null;
  if (
    originalGroups &&
    c.fields.some(
      ({ original: summary }, index) =>
        summary.featureCount !==
        (index === 1 ? originalGroups[index].length : Number(Boolean(originalGroups[index])))
    )
  )
    throw invalid();
  return {
    id,
    groups,
    context: c,
    ...(original && {
      originalGroups,
    }),
  };
}

function position(value) {
  return (
    Array.isArray(value) &&
    value.length === 2 &&
    value.every((n, i) => Number.isFinite(n) && Math.abs(n) <= (i ? 90 : 180))
  );
}

export function replacementShape(shape, index) {
  const sr = shape?.spatialReference;
  if (!record(shape) || (sr?.latestWkid ?? sr?.wkid) !== 4326 || shape.hasZ || shape.hasM) {
    throw new Error("Replacement requires editable XY geometry in WGS 84.");
  }
  const spatialReference = { wkid: 4326 };
  const key = ["rings", "points", "paths", "rings"][index];
  const content = shape[key];
  const permitted = [key, "spatialReference", "hasZ", "hasM", ...(index === 1 ? ["x", "y"] : [])];
  if (Object.keys(shape).some((name) => !permitted.includes(name))) {
    throw new Error("This shape cannot be replaced without losing its structure.");
  }
  if (index === 1 && !Object.hasOwn(shape, key) && position([shape.x, shape.y])) {
    return { geometry: { x: shape.x, y: shape.y, spatialReference }, positions: 1, units: 1 };
  }
  if (
    !Array.isArray(content) ||
    !content.length ||
    (index === 1 && (Object.hasOwn(shape, "x") || Object.hasOwn(shape, "y")))
  ) {
    throw new Error("The replacement requires a nonempty shape.");
  }
  let positions = 0;
  let minX = Infinity;
  let maxX = -Infinity;
  for (const part of index === 1 ? [content] : content) {
    if (!Array.isArray(part) || part.length < [4, 1, 2, 4][index] || !part.every(position)) {
      throw new Error("The replacement contains invalid or incomplete coordinates.");
    }
    positions += part.length;
    if (index === 1) continue;
    const first = part[0];
    let length = false;
    let area = 0;
    let previous = first;
    for (const point of part) {
      minX = Math.min(minX, point[0]);
      maxX = Math.max(maxX, point[0]);
      area +=
        (previous[0] - first[0]) * (point[1] - first[1]) -
        (point[0] - first[0]) * (previous[1] - first[1]);
      length ||= previous[0] !== point[0] || previous[1] !== point[1];
      previous = point;
    }
    if (
      !length ||
      maxX - minX >= 180 ||
      (index !== 2 && (!area || !sameGeometryValue(first, previous)))
    ) {
      throw new Error(
        "The replacement requires valid closed rings or nonzero paths within a single longitude span."
      );
    }
  }
  return {
    geometry: { [key]: content, spatialReference },
    positions,
    units: index === 1 ? 1 : content.length,
  };
}

export function serializeGeometryEdit(base, operations) {
  if (
    !base?.context.editRevision ||
    base.context.readOnlyReason !== null ||
    !record(operations) ||
    !Object.keys(operations).length
  )
    throw invalid();
  const body = { expectedRevision: base.context.editRevision };
  let positions = 0;
  let units = 0;
  for (const [field, operation] of Object.entries(operations)) {
    const index = GEOMETRY_FIELDS.indexOf(field);
    if (!base.context.fields[index]?.allowedModes.includes(operation?.mode)) {
      throw new Error("The operation is unavailable for this geometry group.");
    }
    const { mode } = operation;
    let wire = { mode };
    if (mode === "replace") {
      const shapes = index === 1 ? operation.geometries : [operation.geometry];
      if (!Array.isArray(shapes) || !shapes.length) throw new Error("Supply replacement geometry.");
      const replacements = shapes.map((shape) => {
        const replacement = replacementShape(shape, index);
        positions += replacement.positions;
        units += replacement.units;
        return replacement.geometry;
      });
      wire = index === 1 ? { mode, geometries: replacements } : { mode, geometry: replacements[0] };
    }
    if (index === 0) body.aoi = wire;
    else (body.detailedGeometry ??= {})[field.split(".")[1]] = wire;
  }
  if (
    operations.aoi?.mode === "calculate" &&
    !GEOMETRY_FIELDS.slice(1).some((field, i) => {
      const operation = operations[field];
      const evidence = base.context.fields[i + 1];
      if (operation?.mode === "replace") return true;
      if (operation?.mode === "clear") return false;
      return (operation?.mode === "restoreOriginal" ? evidence.original : evidence.current)
        ?.present;
    })
  ) {
    throw new Error("Calculate AOI requires at least one resulting detailed geometry group.");
  }
  if (
    positions > MAX_POSITIONS ||
    units > MAX_UNITS ||
    new TextEncoder().encode(JSON.stringify(body)).length > MAX_BYTES
  ) {
    throw new Error("The staged replacements exceed the geometry request limits.");
  }
  return body;
}

export function validateGeometryReceipt(base, receipt, operations) {
  const changed = GEOMETRY_FIELDS.filter(
    (_, index) => !sameGeometryValue(base.groups[index], receipt.groups[index])
  );
  const advanced = base.context.editRevision !== receipt.context.editRevision;
  if (
    !receipt.context.editRevision ||
    receipt.context.readOnlyReason !== null ||
    advanced !== Boolean(changed.length) ||
    changed.some((field) => !Object.hasOwn(operations, field))
  ) {
    throw new Error("API did not acknowledge the staged Package geometry edit.");
  }
  for (const [field, operation] of Object.entries(operations)) {
    const index = GEOMETRY_FIELDS.indexOf(field);
    const current = receipt.context.fields[index];
    if (
      (operation.mode === "clear" && current.current.present) ||
      (operation.mode === "restoreOriginal" && current.comparison !== "unchanged") ||
      (["replace", "calculate"].includes(operation.mode) && !current.current.present)
    ) {
      throw new Error("API geometry acknowledgement does not match the requested operation.");
    }
  }
  return { receipt, changed };
}
