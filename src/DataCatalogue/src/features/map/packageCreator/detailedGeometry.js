import { normalizePackageGeometry } from "../../../shared/api/packageGeometry.js";

const WGS84 = 4326;
const WORLD_X = 20037508.342789244;
const WORLD_Y = 20037508.342789248;
const FALLBACK_PADDING = 0.000005;
const WORLD_ERROR =
  "Keep detailed geometry within one side of the date line and the visible world.";

function assertPosition(position, webMercator) {
  const [x, y] = position;
  if (position.length !== 2 || !Number.isFinite(x) || !Number.isFinite(y)) {
    throw new Error("Detailed geometry requires finite two-dimensional coordinates.");
  }
  const outsideWorld = webMercator
    ? Math.abs(x) >= WORLD_X || Math.abs(y) > WORLD_Y
    : Math.abs(x) > 180 || Math.abs(y) > 90;
  if (outsideWorld) {
    throw new Error(WORLD_ERROR);
  }
}

function validatePaths(paths, webMercator) {
  if (!paths?.length) throw new Error("Draw a line with at least two distinct positions.");
  for (const path of paths) {
    if (path.length < 2 || !path.some(([x, y]) => x !== path[0][0] || y !== path[0][1])) {
      throw new Error("Each line part needs at least two distinct positions.");
    }
    let west = Infinity;
    let east = -Infinity;
    for (const position of path) {
      assertPosition(position, webMercator);
      west = Math.min(west, position[0]);
      east = Math.max(east, position[0]);
    }
    if (east - west >= (webMercator ? WORLD_X : 180)) throw new Error(WORLD_ERROR);
  }
}

function fallbackAoi(points, paths, rings) {
  let west = Infinity;
  let south = Infinity;
  let east = -Infinity;
  let north = -Infinity;
  for (const part of [points, ...paths, ...rings]) {
    for (const [x, y] of part) {
      west = Math.min(west, x);
      south = Math.min(south, y);
      east = Math.max(east, x);
      north = Math.max(north, y);
    }
  }
  if (east - west > 180) throw new Error(WORLD_ERROR);
  // Match the backend archive input convention for a collapsed axis.
  if (west === east) {
    west = Math.max(-180, west - FALLBACK_PADDING);
    east = Math.min(180, east + FALLBACK_PADDING);
  }
  if (south === north) {
    south = Math.max(-90, south - FALLBACK_PADDING);
    north = Math.min(90, north + FALLBACK_PADDING);
  }
  if (!(west < east && south < north)) throw new Error("A valid fallback AOI could not be built.");
  return {
    rings: [
      [
        [west, south],
        [west, north],
        [east, north],
        [east, south],
        [west, south],
      ],
    ],
    spatialReference: { wkid: WGS84 },
  };
}

export function createDetailedGeometry({ polygon, linearize, projectPoint, projectLine }) {
  function prepare(geometry) {
    const { type, spatialReference: sr } = geometry;
    if (!sr?.isWebMercator && sr?.wkid !== WGS84) {
      throw new Error("Drawing requires a WGS 84 or Web Mercator map.");
    }
    if (geometry.hasZ || geometry.hasM) {
      throw new Error("Draw two-dimensional detailed geometry.");
    }
    if (type === "polygon") return { type, value: polygon.prepare(geometry) };
    if (type === "point") {
      assertPosition([geometry.x, geometry.y], sr.isWebMercator);
      const result = sr.isWebMercator ? projectPoint(geometry) : geometry;
      if (
        result?.type !== type ||
        result.spatialReference?.wkid !== WGS84 ||
        result.hasZ ||
        result.hasM
      ) {
        throw new Error("The point could not be converted to WGS 84.");
      }
      const value = [result.x, result.y];
      assertPosition(value, false);
      return { type, value };
    }
    if (type !== "polyline") throw new Error("Draw a point, line or polygon.");

    const { extent } = geometry;
    if (!extent) throw new Error("Draw a line with at least two distinct positions.");
    assertPosition([extent.xmin, extent.ymin], sr.isWebMercator);
    assertPosition([extent.xmax, extent.ymax], sr.isWebMercator);
    const line = linearize(geometry);
    if (line?.type !== type || !sr.equals(line.spatialReference) || line.hasZ || line.hasM) {
      throw new Error("The line could not be converted to two-dimensional paths.");
    }
    validatePaths(line.paths, sr.isWebMercator);
    const result = sr.isWebMercator ? projectLine(line) : line;
    if (
      result?.type !== type ||
      result.spatialReference?.wkid !== WGS84 ||
      result.hasZ ||
      result.hasM
    ) {
      throw new Error("The line could not be converted to WGS 84.");
    }
    validatePaths(result.paths, false);
    if (result.paths.length !== line.paths.length) {
      throw new Error("Line parts changed during projection.");
    }
    return { type, value: result.paths };
  }

  function combine(items) {
    if (!items.length) return null;
    const points = [];
    const paths = [];
    const polygons = [];
    for (const { type, value } of items) {
      if (type === "point") points.push(value);
      else if (type === "polyline") {
        for (const path of value) paths.push(path);
      } else polygons.push(value);
    }

    const surfaces = polygon.combine(polygons);
    return {
      aoi: fallbackAoi(points, paths, surfaces?.rings ?? []),
      ...(points.length && { points: { points, spatialReference: { wkid: WGS84 } } }),
      ...(paths.length && { curves: { paths, spatialReference: { wkid: WGS84 } } }),
      ...(surfaces && { surfaces }),
    };
  }

  function validateDisplay(result, manualAoi) {
    // The backend can store each point as a separate feature. Validate the
    // prospective read envelope against the existing display budget, not a
    // new server limit. Never replace the prepared draft with normalized data.
    const points = (result.points?.points ?? []).map(([x, y]) => ({
      x,
      y,
      spatialReference: { wkid: WGS84 },
    }));
    try {
      normalizePackageGeometry({
        aoi: manualAoi ?? result.aoi,
        detailedGeometry: {
          points,
          curves: result.curves ?? null,
          surfaces: result.surfaces ?? null,
        },
      });
    } catch (error) {
      throw new Error(
        `The combined draft cannot be displayed. Reduce or correct its geometry. ${error.message}`,
        { cause: error }
      );
    }
  }

  return { prepare, combine, validateDisplay };
}
