import SpatialReference from "@arcgis/core/geometry/SpatialReference.js";
import { densifyExecute } from "@arcgis/core/geometry/operators/densifyOperator.js";
import {
  shapePreservingProjectExecute,
  shapePreservingProjectIsLoaded,
  shapePreservingProjectLoad,
} from "@arcgis/core/geometry/operators/shapePreservingProjectOperator.js";
import { simplifyIsSimple } from "@arcgis/core/geometry/operators/simplifyOperator.js";
import { executeMany as union } from "@arcgis/core/geometry/operators/unionOperator.js";
import { webMercatorToGeographic } from "@arcgis/core/geometry/support/webMercatorUtils.js";
import { createAoiGeometry } from "./aoiGeometry.js";
import { createDetailedGeometry } from "./detailedGeometry.js";

export function linearizeCreatorGeometry(geometry) {
  const json = geometry.toJSON();
  if (!json.curveRings?.length && !json.curvePaths?.length) return geometry;
  return densifyExecute(geometry, 0, {
    maxAngleInDegrees: 2,
    maxDeviation: geometry.spatialReference.isWebMercator ? 1 : 0.00001,
  });
}

function project(geometry) {
  return shapePreservingProjectExecute(geometry, SpatialReference.WGS84, {
    maxDeviationInSrTo: 0.0000001,
  });
}

export async function loadCreatorGeometry({ isWebMercator }) {
  if (isWebMercator && !shapePreservingProjectIsLoaded()) await shapePreservingProjectLoad();
  const aoi = createAoiGeometry({
    linearize: linearizeCreatorGeometry,
    project,
    union,
    isSimple: simplifyIsSimple,
  });
  return {
    aoi,
    detailed: createDetailedGeometry({
      polygon: aoi,
      linearize: linearizeCreatorGeometry,
      projectPoint: (point) => webMercatorToGeographic(point, true),
      projectLine: project,
    }),
  };
}
