import { parseCoordinateEntry } from "./parseCoordinateEntry.js";

export const COORDINATE_ENTRY_MARKUP = `
  <button type="button" data-creator="coordinateOpen" aria-expanded="false" aria-controls="dc-creator-coordinate-entry" hidden>Enter coordinates</button>
  <section id="dc-creator-coordinate-entry" class="dc-creator-coordinate-entry" data-creator="coordinatePanel" aria-label="Enter WGS 84 coordinates" hidden>
    <p class="dc-creator-help">WGS 84 (EPSG:4326) · One pair per line</p>
    <label>Geometry type
      <select data-creator="coordinateType">
        <option value="point">Points</option>
        <option value="polyline">Polyline</option>
        <option value="polygon">Polygon</option>
      </select>
    </label>
    <label>Coordinate format
      <select data-creator="coordinateFormat">
        <option value="dd">Decimal degrees</option>
        <option value="ddm">Degrees and decimal minutes</option>
      </select>
    </label>
    <label data-creator="coordinateOrderField">Coordinate order
      <select data-creator="coordinateOrder">
        <option value="lat-lon">Latitude, longitude</option>
        <option value="lon-lat">Longitude, latitude</option>
      </select>
    </label>
    <label>Coordinates
      <textarea data-creator="coordinateText" rows="5" spellcheck="false" aria-describedby="dc-creator-coordinate-help dc-creator-coordinate-error"></textarea>
    </label>
    <p id="dc-creator-coordinate-help" data-creator="coordinateHelp" class="dc-creator-help"></p>
    <p id="dc-creator-coordinate-error" data-creator="coordinateError" class="dc-creator-error" role="alert"></p>
    <p data-creator="coordinateStatus" role="status"></p>
    <div class="dc-creator-actions">
      <button type="button" data-creator="coordinatePreview">Preview</button>
      <button type="button" data-creator="coordinateAdd">Add geometry</button>
      <button type="button" data-creator="coordinateCancel">Cancel</button>
    </div>
  </section>
`;

export function createCoordinateEntry({
  element,
  get,
  getMap,
  listen,
  onChange,
  onAdded,
  geometryType,
  allowedTypes,
  formatError,
  coordinateHelp,
}) {
  const opener = get("coordinateOpen");
  const panel = get("coordinatePanel");
  const type = get("coordinateType");
  const format = get("coordinateFormat");
  const order = get("coordinateOrder");
  const text = get("coordinateText");
  const error = get("coordinateError");
  const status = get("coordinateStatus");
  let owner;
  let preview = false;
  let available = false;

  function updateHelp() {
    const ddm = format.value === "ddm";
    get("coordinateOrderField").hidden = ddm;
    order.disabled = ddm;
    const example = order.value === "lat-lon" ? "55.7246167, 12.6333833" : "12.6333833, 55.7246167";
    if (coordinateHelp) {
      get("coordinateHelp").textContent = coordinateHelp({ ddm, example, type: type.value });
      return;
    }
    get("coordinateHelp").textContent = ddm
      ? "Example: 55° 43.477'N - 012° 38.003'E. N/S and E/W determine the axes. Decimal commas are accepted."
      : `Example: ${example}. Use comma, semicolon, tab or space; use semicolon or tab for decimal commas.`;
  }

  function invalidate() {
    if (owner) getMap()?.clearCoordinatePreview(owner);
    preview = false;
    status.textContent = "";
    error.textContent = "";
    text.removeAttribute("aria-invalid");
    updateHelp();
  }

  function close({ focus = true } = {}) {
    if (!owner) return;
    const previous = owner;
    invalidate();
    owner = undefined;
    panel.hidden = true;
    opener.setAttribute("aria-expanded", "false");
    text.value = "";
    getMap()?.endCoordinateEntry(previous);
    onChange();
    if (focus && !opener.hidden && !opener.disabled) opener.focus();
  }

  function run(append) {
    if (!owner) return;
    // All geometry operators are loaded before the map becomes ready. Parsing,
    // preview and commit are synchronous; one ownership token spans the editor
    // and controller, so no deferred publication can outlive this invocation.
    invalidate();
    const { batch, errors } = parseCoordinateEntry({
      text: text.value,
      type: type.value,
      format: format.value,
      order: order.value,
    });
    if (errors.length) {
      error.textContent = errors.join("\n");
      text.setAttribute("aria-invalid", "true");
      text.focus();
      onChange();
      return;
    }
    const current = owner;
    const result = append
      ? getMap().addCoordinates(current, batch)
      : getMap().previewCoordinates(current, batch);
    if (current !== owner) return;
    if (!result.ok) {
      error.textContent = formatError ? formatError(result.message) : result.message;
      text.setAttribute("aria-invalid", "true");
      onChange();
      return;
    }
    if (append) {
      close();
      onAdded(batch);
      return;
    }
    preview = true;
    status.textContent = [
      `${batch.rows.length} valid position${batch.rows.length === 1 ? "" : "s"}. Preview only. Use Fit to locate it.`,
      ...batch.notes,
    ].join(" ");
    onChange();
  }

  listen(opener, "click", () => {
    if (!available || owner) return;
    owner = {};
    if (!getMap()?.beginCoordinateEntry(owner)) {
      owner = undefined;
      onChange();
      return;
    }
    const permittedTypes = allowedTypes?.();
    if (permittedTypes) {
      for (const option of type.options) option.disabled = !permittedTypes.includes(option.value);
    }
    type.value = geometryType?.() ?? permittedTypes?.[0] ?? "point";
    type.disabled = Boolean(geometryType);
    format.value = "dd";
    order.value = "lat-lon";
    text.value = "";
    invalidate();
    panel.hidden = false;
    opener.setAttribute("aria-expanded", "true");
    onChange();
    text.focus();
  });
  for (const control of [type, format, order]) {
    listen(control, "change", () => {
      invalidate();
      onChange();
    });
  }
  listen(text, "input", () => {
    invalidate();
    onChange();
  });
  listen(get("coordinatePreview"), "click", () => run(false));
  listen(get("coordinateAdd"), "click", () => run(true));
  listen(get("coordinateCancel"), "click", () => close());
  listen(element, "keydown", (event) => {
    if (!owner || event.key !== "Escape" || event.defaultPrevented) return;
    event.preventDefault();
    event.stopPropagation();
    close();
  });
  panel.hidden = true;

  return {
    isOpen: () => Boolean(owner),
    hasInput: () => Boolean(owner && text.value.length),
    hasPreview: () => preview,
    sync({ visible, enabled, valid, locked }) {
      available = enabled;
      opener.hidden = !visible;
      opener.disabled = !available || Boolean(owner);
      if (owner && (!valid || locked === false)) close({ focus: false });
    },
    close,
  };
}
