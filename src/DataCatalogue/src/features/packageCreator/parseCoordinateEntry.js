export const COORDINATE_LIMITS = { characters: 128 * 1024, positions: 1000 };

function decimalPair(line, order) {
  const explicit = /[;\t]/.test(line);
  const separator = explicit ? /[;\t]/ : line.includes(",") ? "," : /\s+/;
  const tokens = line.split(separator).map((token) => token.trim());
  const numeric = explicit
    ? /^[+-]?(?:\d+(?:[.,]\d+)?|[.,]\d+)$/
    : /^[+-]?(?:\d+(?:\.\d+)?|\.\d+)$/;
  if (tokens.length !== 2 || !tokens.every((token) => numeric.test(token))) {
    throw new Error(
      "Enter exactly two decimal degrees. Use a semicolon or tab for decimal commas."
    );
  }
  const values = tokens.map((token) => Number(token.replace(",", ".")));
  return order === "lat-lon" ? [values[1], values[0]] : values;
}

const DDM_TOKEN = /^(\d+)\s*°\s*((?:\d+(?:[.,]\d+)?|[.,]\d+))\s*['′]\s*([NSEW])/i;

function ddmPair(line) {
  const first = DDM_TOKEN.exec(line);
  if (!first) throw new Error("Use degrees, decimal minutes and N/S/E/W (e.g. 55° 43.477'N).");
  const remainder = line.slice(first[0].length);
  const separator = /^(?:\s*[-;]\s*|\s+)/.exec(remainder);
  const second = separator && DDM_TOKEN.exec(remainder.slice(separator[0].length));
  if (!second || remainder.slice(separator[0].length + second[0].length).trim()) {
    throw new Error(
      "Enter two hemisphere-tagged coordinates separated by a hyphen, semicolon or space."
    );
  }
  const axes = {};
  for (const [, degreesText, minutesText, hemisphereText] of [first, second]) {
    const hemisphere = hemisphereText.toUpperCase();
    const axis = "NS".includes(hemisphere) ? "latitude" : "longitude";
    if (Object.hasOwn(axes, axis)) throw new Error("Enter one N/S and one E/W coordinate.");
    const degrees = Number(degreesText);
    const minutes = Number(minutesText.replace(",", "."));
    const limit = axis === "latitude" ? 90 : 180;
    if (!(minutes >= 0 && minutes < 60))
      throw new Error("Minutes must be at least 0 and less than 60.");
    if (degrees > limit || (degrees === limit && minutes !== 0)) {
      throw new Error(
        `${axis === "latitude" ? "Latitude" : "Longitude"} degrees exceed ${limit}°.`
      );
    }
    axes[axis] = (degrees + minutes / 60) * ("SW".includes(hemisphere) ? -1 : 1);
  }
  return [axes.longitude, axes.latitude];
}

function samePosition(a, b) {
  return a[0] === b[0] && a[1] === b[1];
}

function cross(a, b, c) {
  return (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
}

function onSegment(a, b, p) {
  return p.every((value, i) => value >= Math.min(a[i], b[i]) && value <= Math.max(a[i], b[i]));
}

function intersects(a, b, c, d) {
  const abC = cross(a, b, c);
  const abD = cross(a, b, d);
  const cdA = cross(c, d, a);
  const cdB = cross(c, d, b);
  return (
    (abC === 0 && onSegment(a, b, c)) ||
    (abD === 0 && onSegment(a, b, d)) ||
    (cdA === 0 && onSegment(c, d, a)) ||
    (cdB === 0 && onSegment(c, d, b)) ||
    (Math.sign(abC) * Math.sign(abD) < 0 && Math.sign(cdA) * Math.sign(cdB) < 0)
  );
}

function polygonRing(positions, rows) {
  const closed = samePosition(positions[0], positions.at(-1));
  const vertices = closed ? positions.slice(0, -1) : positions;
  if (vertices.length < 3) throw new Error("A polygon needs at least three distinct positions.");
  const n = vertices.length;
  const seen = new Set();
  let area = 0;
  for (let i = 0; i < n; i++) {
    const a = vertices[i];
    const b = vertices[(i + 1) % n];
    const c = vertices[(i + 2) % n];
    const key = JSON.stringify(a);
    if (seen.has(key)) throw new Error(`Line ${rows[i].line}: repeated polygon vertex.`);
    seen.add(key);
    area += cross(vertices[0], a, b);
    if (cross(a, b, c) === 0 && (onSegment(a, b, c) || onSegment(b, c, a))) {
      throw new Error(`Polygon edges overlap near line ${rows[(i + 1) % n].line}.`);
    }
  }
  // The paste limit bounds this pairwise test. Reject crossings and non-adjacent
  // touches rather than repairing the ring or discarding a source vertex.
  for (let i = 0; i < n; i++) {
    for (let j = i + 2; j < n; j++) {
      if (i === 0 && j === n - 1) continue;
      if (intersects(vertices[i], vertices[(i + 1) % n], vertices[j], vertices[(j + 1) % n])) {
        throw new Error(
          `Polygon edges starting at lines ${rows[i].line} and ${rows[j].line} intersect.`
        );
      }
    }
  }
  if (!Number.isFinite(area) || area === 0)
    throw new Error("A polygon needs noncollinear positions and nonzero area.");
  const reversed = area > 0;
  const ring = reversed
    ? [vertices[0], ...vertices.slice(1).reverse(), vertices[0]]
    : [...vertices, vertices[0]];
  const notes = [
    !closed && "Exterior ring closed.",
    reversed && "Exterior winding normalized to clockwise.",
  ].filter(Boolean);
  return { ring, notes };
}

export function parseCoordinateEntry({ text, type, format, order }) {
  const failure = (...errors) => ({ errors });
  if (typeof text !== "string" || text.length > COORDINATE_LIMITS.characters) {
    return failure(
      "Enter at most 131,072 characters per batch. Split the input into smaller batches."
    );
  }
  if (
    !["point", "polyline", "polygon"].includes(type) ||
    !["dd", "ddm"].includes(format) ||
    (format === "dd" && !["lat-lon", "lon-lat"].includes(order))
  ) {
    return failure("Select a geometry type, coordinate format and applicable coordinate order.");
  }
  const lines = text
    .split(/\r\n|\n|\r/)
    .map((value, index) => ({ value: value.trim(), line: index + 1 }))
    .filter(({ value }) => value);
  if (!lines.length) return failure("Enter one coordinate pair per nonblank line.");
  if (lines.length > COORDINATE_LIMITS.positions)
    return failure(
      "Enter at most 1,000 positions per batch. Split the input into smaller batches."
    );
  const rows = [];
  const errors = [];
  for (const { value, line } of lines) {
    try {
      const position = format === "dd" ? decimalPair(value, order) : ddmPair(value);
      const [x, y] = position;
      if (!Number.isFinite(y) || Math.abs(y) > 90)
        throw new Error("Latitude must be between -90 and 90 degrees.");
      if (!Number.isFinite(x) || Math.abs(x) > 180)
        throw new Error("Longitude must be between -180 and 180 degrees.");
      rows.push({ line, position });
    } catch (error) {
      errors.push(`Line ${line}: ${error.message}`);
    }
  }
  if (errors.length) return { errors };
  const positions = rows.map(({ position }) => position);
  if (type !== "point") {
    const longitudes = positions.map(([x]) => x);
    if (Math.max(...longitudes) - Math.min(...longitudes) >= 180)
      return failure(
        "Keep each line or polygon within one side of the date line and the visible world."
      );
    if (!positions.some((position) => !samePosition(position, positions[0])))
      return failure("Enter at least two distinct positions.");
  }
  try {
    const { ring, notes } = type === "polygon" ? polygonRing(positions, rows) : { notes: [] };
    return { errors: [], batch: { type, rows, ring, notes } };
  } catch (error) {
    return failure(error.message);
  }
}
