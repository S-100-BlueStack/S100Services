const MAX_MERCATOR_LATITUDE = 85.0511287798066;
const WORLD_EDGE = 20037508.342789244;
const WORLD_EDGE_Y = 20037508.342789248;

// Construct shapes in the actual editable layer's reference, not a second wire
// format. The existing detailed adapter prepares and combines these shapes.
export function prepareCoordinateShapes(batch, spatialReference, projectPosition) {
  const webMercator = spatialReference?.isWebMercator;
  if (!webMercator && spatialReference?.wkid !== 4326) {
    throw new Error("Coordinate entry requires a WGS 84 or Web Mercator map.");
  }
  const projected = new Map();
  const labels = new Map();
  const positions = batch.rows.map(({ line, position }, index) => {
    const [longitude, latitude] = position;
    if (webMercator && (Math.abs(longitude) >= 180 || Math.abs(latitude) > MAX_MERCATOR_LATITUDE)) {
      throw new Error(`Line ${line}: this position is outside the visible Web Mercator world.`);
    }
    const key = JSON.stringify(position);
    if (!projected.has(key)) {
      const xy = webMercator ? projectPosition(position) : position;
      if (
        !Array.isArray(xy) ||
        xy.length !== 2 ||
        !xy.every(Number.isFinite) ||
        (webMercator && (Math.abs(xy[0]) >= WORLD_EDGE || Math.abs(xy[1]) > WORLD_EDGE_Y))
      ) {
        throw new Error(
          `Line ${line}: the position could not be represented in the map spatial reference.`
        );
      }
      projected.set(key, xy);
    }
    const xy = projected.get(key);
    const displayKey = JSON.stringify(xy);
    if (!labels.has(displayKey)) labels.set(displayKey, { position: xy, numbers: [] });
    labels.get(displayKey).numbers.push(index + 1);
    return xy;
  });
  const point = ([x, y]) => ({ type: "point", x, y, spatialReference });
  let shapes;
  if (batch.type === "point") {
    shapes = positions.map(point);
  } else if (batch.type === "polyline") {
    shapes = [{ type: "polyline", paths: [positions], spatialReference }];
  } else {
    shapes = [
      {
        type: "polygon",
        rings: [batch.ring.map((position) => projected.get(JSON.stringify(position)))],
        spatialReference,
      },
    ];
  }
  return {
    shapes,
    labels: [...labels.values()].map(({ position, numbers }) => ({
      geometry: point(position),
      text: numbers.join(", "),
    })),
  };
}
