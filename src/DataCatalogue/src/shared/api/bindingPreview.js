import { normalizePackageGeometry } from "./packageGeometry.js";

const MAX_VERTICES = 150_000;
const MAX_PARTS = 10_000;
const MAX_RESPONSE_CHARACTERS = 8_000_000;
const POLYGON_FIELDS = new Set(["rings", "curveRings", "spatialReference", "hasZ", "hasM"]);
const REFERENCE_IDS = ["wkid", "latestWkid", "vcsWkid", "latestVcsWkid"];
const PRECISION_SCALES = ["xyTolerance", "zTolerance", "mTolerance", "xyUnits", "zUnits", "mUnits"];
const PRECISION_ORIGINS = ["falseX", "falseY", "falseZ", "falseM"];
const REFERENCE_FIELDS = new Set([
  ...REFERENCE_IDS,
  "wkt",
  ...PRECISION_SCALES,
  ...PRECISION_ORIGINS,
]);

const isObject = (value) => value !== null && typeof value === "object" && !Array.isArray(value);
const webMercator = (wkid) => ([102100, 102113].includes(wkid) ? 3857 : wkid);

export function validateBindingPreviewIds(...ids) {
  if (
    ids.some(
      (id) =>
        typeof id !== "string" ||
        !id.trim() ||
        id !== id.trim() ||
        id.length > 200 ||
        id.includes("::") ||
        /\p{Cc}/u.test(id)
    )
  ) {
    throw new Error("Invalid Package or Workstream preview identifier.");
  }
}

function horizontalReference(value) {
  if (!isObject(value) || Object.keys(value).some((key) => !REFERENCE_FIELDS.has(key))) {
    throw new Error("Preview polygon has an unsupported spatial reference.");
  }
  for (const key of REFERENCE_IDS) {
    if (Object.hasOwn(value, key) && (!Number.isSafeInteger(value[key]) || value[key] <= 0)) {
      throw new Error("Preview polygon has an invalid spatial reference.");
    }
  }
  if (
    PRECISION_SCALES.some(
      (key) => Object.hasOwn(value, key) && (!Number.isFinite(value[key]) || value[key] <= 0)
    ) ||
    PRECISION_ORIGINS.some((key) => Object.hasOwn(value, key) && !Number.isFinite(value[key]))
  ) {
    throw new Error("Preview polygon has invalid spatial reference precision metadata.");
  }
  // These fields describe native storage precision. Compare the CRS and the received XY values.
  const { wkid, latestWkid, wkt } = value;
  if (typeof wkt === "string" && wkt.trim() && wkid === undefined && latestWkid === undefined) {
    // Keep an exact custom reference, including any embedded vertical definition.
    return { wkt };
  }
  if (
    wkt !== undefined ||
    (wkid !== undefined &&
      latestWkid !== undefined &&
      webMercator(wkid) !== webMercator(latestWkid)) ||
    (wkid === undefined && latestWkid === undefined)
  ) {
    throw new Error("Preview polygon has an unverified spatial reference.");
  }
  return { wkid: webMercator(latestWkid ?? wkid) };
}

function curveSegment(value, xy) {
  if (!isObject(value) || Object.keys(value).length !== 1) {
    throw new Error("Preview polygon has an invalid curve segment.");
  }
  const [[type, args]] = Object.entries(value);
  if (Array.isArray(args)) {
    if ((type === "c" && args.length === 2) || (type === "b" && args.length === 3)) {
      return { [type]: args.map((point, index) => xy(point, index > 0)) };
    }
    // Preserve all elliptic arc parameters in order. Only coordinate tuples have Z/M.
    if (type === "a" && (args.length === 4 || args.length === 7)) {
      const [end, center, minor, clockwise, rotation, axis, ratio] = args;
      if (
        [0, 1].includes(minor) &&
        [0, 1].includes(clockwise) &&
        (args.length === 4 ||
          ([rotation, axis, ratio].every(Number.isFinite) && axis > 0 && ratio > 0 && ratio <= 1))
      ) {
        return { a: [xy(end, false), xy(center, true), ...args.slice(2)] };
      }
    }
  }
  throw new Error("Preview polygon has an unsupported curve segment.");
}

export function normalizePreviewPolygon(value, budget = { vertices: 0 }) {
  if (
    !isObject(value) ||
    Object.keys(value).some((key) => !POLYGON_FIELDS.has(key)) ||
    Object.hasOwn(value, "rings") === Object.hasOwn(value, "curveRings") ||
    ["hasZ", "hasM"].some((key) => Object.hasOwn(value, key) && typeof value[key] !== "boolean")
  ) {
    throw new Error("Preview geometry must be an unambiguous Esri polygon.");
  }
  const spatialReference = horizontalReference(value.spatialReference);
  const curved = Object.hasOwn(value, "curveRings");
  const groups = curved ? value.curveRings : value.rings;
  const dimensions = 2 + Number(Boolean(value.hasZ)) + Number(Boolean(value.hasM));
  function xy(position, curveControl = true) {
    if (++budget.vertices > MAX_VERTICES) {
      throw new Error("Preview exceeds its coordinate display limit.");
    }
    if (
      !Array.isArray(position) ||
      (position.length !== dimensions && !(curved && curveControl && position.length === 2)) ||
      !position.slice(0, 2).every(Number.isFinite) ||
      !position.slice(2).every((number) => number === null || Number.isFinite(number))
    ) {
      throw new Error("Preview polygon has invalid coordinates.");
    }
    const [x, y] = position;
    if (spatialReference.wkid === 4326 && (Math.abs(x) > 180 || Math.abs(y) > 90)) {
      throw new Error("Preview polygon has out-of-range WGS84 coordinates.");
    }
    return [x, y];
  }
  if (!Array.isArray(groups) || !groups.length || groups.length > MAX_PARTS) {
    throw new Error("Preview polygon has invalid or unsupported ring count.");
  }
  if (!curved) {
    const rings = groups.map((ring) => {
      if (!Array.isArray(ring)) throw new Error("Preview polygon has an invalid ring.");
      return ring.map((point) => xy(point, false));
    });
    // Reuse the Package display checks for closure and finite, nondegenerate area.
    normalizePackageGeometry({ aoi: { rings, spatialReference }, detailedGeometry: null });
    return { rings, spatialReference };
  }

  const curveRings = groups.map((ring) => {
    if (!Array.isArray(ring) || ring.length < 2) {
      throw new Error("Preview polygon has an incomplete curve ring.");
    }
    const start = xy(ring[0], false);
    const members = ring
      .slice(1)
      .map((member) => (Array.isArray(member) ? xy(member, false) : curveSegment(member, xy)));
    const last = members.at(-1);
    const end = Array.isArray(last) ? last : Object.values(last)[0][0];
    if (start[0] !== end[0] || start[1] !== end[1]) {
      throw new Error("Preview polygon has an unclosed curve ring.");
    }
    const normalized = [start, ...members];
    if (!members.some(isObject)) {
      // Multipart curve polygons can include straight rings.
      normalizePackageGeometry({
        aoi: { rings: [normalized], spatialReference },
        detailedGeometry: null,
      });
    }
    return normalized;
  });
  return { curveRings, spatialReference };
}

export function previewAoiKey(rawAoi) {
  return JSON.stringify(normalizePreviewPolygon(rawAoi));
}

export function normalizeBindingPreview(value, packageId, pipelineId) {
  if (
    !isObject(value) ||
    value.packageId !== packageId ||
    value.pipelineId !== pipelineId ||
    !Array.isArray(value.workspaces)
  ) {
    throw new Error("API returned an invalid Workspace preview snapshot.");
  }
  // Budget geometry work, without turning a large result into a truncated success.
  if (JSON.stringify(value).length > MAX_RESPONSE_CHARACTERS) {
    throw new Error("Preview exceeds its response display limit.");
  }
  const budget = { vertices: 0 };
  const aoiKey = JSON.stringify(normalizePreviewPolygon(value.aoi, budget));
  const seen = new Set();
  const workspaces = value.workspaces.map((item) => {
    const { id, displayName, geometry } = isObject(item) ? item : {};
    if (typeof id !== "string" || !id.trim() || seen.has(id) || typeof displayName !== "string") {
      throw new Error("API returned invalid or repeated Workspace preview details.");
    }
    seen.add(id);
    return { id, displayName, geometry: normalizePreviewPolygon(geometry, budget) };
  });
  return { aoiKey, workspaces };
}
