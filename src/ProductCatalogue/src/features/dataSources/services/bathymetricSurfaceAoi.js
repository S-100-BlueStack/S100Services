import { readBathymetricSurfaceStatus } from "../domain/bathymetricSurfaceStatus.js";

export function readBathymetricSurfaceAoiFeatures(payload) {
  if (!Array.isArray(payload)) throw new Error("S-102 returned an invalid AOI response.");

  return payload.map((row) => {
    const attributes = row?.Attributes;
    const datasetName = readDatasetName(attributes?.DatasetName);
    if (!datasetName || attributes.ProductSpecification !== "S-102") {
      throw new Error("S-102 returned an invalid AOI dataset identity or specification.");
    }

    const productKey = datasetName.toUpperCase();
    const externalExport = attributes.BathymetricSurface;
    if (
      externalExport != null &&
      readDatasetName(externalExport.DatasetName)?.toUpperCase() !== productKey
    ) {
      throw new Error("S-102 returned a contradictory external export owner.");
    }

    const { status, label } = readBathymetricSurfaceStatus(externalExport?.Status);
    const edition = externalExport?.Edition;
    return {
      type: "Feature",
      geometry: readBathymetricSurfaceFootprint(row.Geometry),
      properties: {
        datasetName,
        productKey,
        productSpecification: attributes.ProductSpecification,
        bathymetricSurfaceStatus: status,
        bathymetricSurfaceStatusLabel: label,
        candidateEdition: Number.isSafeInteger(edition) && edition > 0 ? edition : undefined,
      },
    };
  });
}

function readDatasetName(value) {
  return typeof value === "string" ? value.trim() : "";
}

export function readBathymetricSurfaceFootprint(value) {
  const errorMessage = "S-102 returned an invalid WGS84 AOI rectangle.";
  let geometry;
  if (typeof value !== "string") throw new Error(errorMessage);
  try {
    geometry = JSON.parse(value);
  } catch {
    throw new Error(errorMessage);
  }

  const { wkid, latestWkid } = geometry?.spatialReference ?? {};
  const rings = geometry?.rings;
  if (
    (wkid ?? latestWkid) !== 4326 ||
    (latestWkid != null && latestWkid !== 4326) ||
    geometry.hasZ === true ||
    geometry.hasM === true ||
    geometry.paths != null ||
    geometry.curveRings != null ||
    !Array.isArray(rings) ||
    rings.length !== 1 ||
    !isClosedRectangle(rings[0])
  ) {
    throw new Error(errorMessage);
  }

  return geometry;
}

function isClosedRectangle(ring) {
  if (!Array.isArray(ring) || ring.length !== 5 || !ring.every(isWgs84Coordinate)) {
    return false;
  }

  const corners = ring.slice(0, 4);
  const [firstX, firstY] = ring[0];
  const [lastX, lastY] = ring[4];
  return (
    firstX === lastX &&
    firstY === lastY &&
    new Set(corners.map(([x]) => x)).size === 2 &&
    new Set(corners.map(([, y]) => y)).size === 2 &&
    new Set(corners.map(([x, y]) => `${x},${y}`)).size === 4 &&
    corners.every(([x, y], index) => {
      const [nextX, nextY] = ring[index + 1];
      return x === nextX || y === nextY;
    })
  );
}

function isWgs84Coordinate(point) {
  if (!Array.isArray(point) || point.length !== 2) return false;
  const [x, y] = point;
  return Number.isFinite(x) && Number.isFinite(y) && Math.abs(x) <= 180 && Math.abs(y) <= 90;
}
