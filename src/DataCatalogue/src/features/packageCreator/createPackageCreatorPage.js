import { createPackageReferencePicker } from "./createPackageReferencePicker.js";
import {
  WORK_ZONE,
  archiveAvailable,
  archiveError,
  archiveMessage,
  canImport,
} from "./archiveDraft.js";
import { severityLabel } from "../../shared/domain/severity.js";
import { renderPackageDescriptions } from "../assignmentPage/ui/renderPackageDescriptions.js";
import { createBasemapSelector } from "../map/basemaps/createBasemapSelector.js";
import { packageGeometryMessage } from "../map/packages/createPackageGeometryOverlay.js";
import {
  createPackageRequest,
  generalSubmissionCategory,
  PackageDraftError,
} from "./createPackageRequest.js";
import { createPackageCreationSession } from "./createPackageCreationSession.js";
import { COORDINATE_ENTRY_MARKUP, createCoordinateEntry } from "./createCoordinateEntry.js";

// Only translate local drawing diagnostics. Server field errors are shown verbatim.
function creatorGeometryMessage(message) {
  return message.replace(/detailed geometry/gi, "AOI (Detailed)");
}

function geometryCount(count, name) {
  return `${count} ${name}${count === 1 ? "" : "s"}`;
}

export function createPackageCreatorPage({
  service,
  archiveService,
  readCategories,
  searchReferences,
  createMap,
  basemapSettings,
  onCatalogueChange,
  confirm = (message) => window.confirm(message),
}) {
  const element = document.createElement("section");
  element.className = "dc-package-creator";
  element.setAttribute("aria-label", "Package Creator");
  element.innerHTML = `
    <div class="dc-creator-details">
      <h1>Create a Package</h1>
      <div class="dc-creator-layer-switch" role="group" aria-label="Creation method">
        <button type="button" data-creator="manualMode" aria-pressed="true" aria-describedby="dc-manual-help">Create manually</button>
        <button type="button" data-creator="archiveMode" aria-pressed="false" aria-describedby="dc-import-help">Import archive</button>
      </div>
      <div class="dc-creator-pair dc-creator-help">
        <p id="dc-manual-help">Draw on the map or enter coordinates.</p>
        <p id="dc-import-help">Use a supported ZIP format.</p>
      </div>
      <div data-creator="packageReferences"></div>
      <fieldset class="dc-creator-group" data-creator="archiveFields" hidden>
        <legend>Import ZIP archive</legend>
        <p class="dc-creator-help" id="dc-archive-help">${WORK_ZONE.guidance}</p>
        <details>
          <summary>ZIP requirements</summary>
          <p>Use the DataCatalogue example as a template. Keep schemaVersion and category unchanged.</p>
          <p>At the root, include workzone.json with title, summary and caseNumber (reference), and aoi.geojson with a WGS 84 Polygon or MultiPolygon.</p>
          <p>Place optional files under documents/ and list each file in workzone.json.</p>
        </details>
        <a data-creator="example" download>Download example ZIP</a>
        <p id="dc-archive-category" data-creator="archiveCategory" role="status"></p>
        <button type="button" data-creator="retryArchiveCategory" hidden>Reload available categories</button>
        <label>ZIP archive
          <input type="file" data-creator="archiveFile" accept="${WORK_ZONE.extension}"
            aria-describedby="dc-archive-help dc-archive-category dc-archive-selection dc-creation-status" />
        </label>
        <p id="dc-archive-selection" data-creator="selection" role="status"></p>
        <div class="dc-creator-actions">
          <button type="button" data-creator="import" aria-describedby="dc-archive-selection dc-creation-status">Import Package</button>
          <button type="button" data-creator="clearArchive">Clear selection</button>
        </div>
      </fieldset>
      <form data-creator="form" novalidate>
        <fieldset data-creator="fields" aria-label="Package draft">
          <fieldset class="dc-creator-group">
            <legend>Package details</legend>
            <div class="dc-creator-pair">
              <label>Category
                <input type="text" readonly value="General submission"
                  aria-describedby="dc-creator-category-error dc-creator-category-status" />
              </label>
              <label>Priority
                <select name="priority" aria-describedby="dc-creator-severity-error">
                  <option value="">Not prioritized</option>
                  <option value="highest">Highest priority (0)</option>
                  <option value="custom">Set a number</option>
                </select>
              </label>
            </div>
            <p id="dc-creator-category-error" data-creator="categoryError" class="dc-creator-error" tabindex="-1"></p>
            <div id="dc-creator-category-status" data-creator="categoryStatus" role="status"></div>
            <button type="button" data-creator="reloadCategories" hidden>Reload available categories</button>
            <label data-creator="severityField" hidden><span>Severity <span aria-hidden="true">*</span></span>
              <input name="severity" inputmode="numeric" spellcheck="false" aria-describedby="dc-creator-severity-help dc-creator-severity-error" disabled />
              <span class="dc-creator-help" id="dc-creator-severity-help">Lower numbers mean higher priority. Range 0–18446744073709551615 (Not prioritized).</span>
            </label>
            <p id="dc-creator-severity-error" data-creator="severityError" class="dc-creator-error"></p>
            <label>Title <input name="title" aria-describedby="dc-creator-title-error" /></label>
            <p id="dc-creator-title-error" data-creator="titleError" class="dc-creator-error"></p>
          </fieldset>
          <fieldset class="dc-creator-group">
            <legend>Source</legend>
            <label><span>Source link <span aria-hidden="true">*</span></span>
              <input name="absoluteUri" required spellcheck="false" aria-describedby="dc-link-help dc-creator-uri-error" />
            </label>
            <p class="dc-creator-help" id="dc-link-help">Enter a full link or absolute file path to the original material.</p>
            <details>
              <summary>Source link examples</summary>
              <p>https://nautiskinformation.soefartsstyrelsen.dk/<br />
                https://api.raastofindvinding.dk/v1/extraction-sites<br />
                K:\\Data\\Eksempel<br />
                K:\\Data\\HarbourSurveySubmission.zip</p>
            </details>
            <p id="dc-creator-uri-error" data-creator="absoluteUriError" class="dc-creator-error"></p>
            <div class="dc-creator-pair">
              <div>
                <label>Source name <input name="source" placeholder="e.g. Hydrographic Survey Team" aria-describedby="dc-creator-source-error" /></label>
                <p id="dc-creator-source-error" data-creator="sourceError" class="dc-creator-error"></p>
              </div>
              <div>
                <label>Source type <input name="type" placeholder="e.g. Harbour survey" aria-describedby="dc-creator-type-error" /></label>
                <p id="dc-creator-type-error" data-creator="typeError" class="dc-creator-error"></p>
              </div>
            </div>
            <label>Case / reference number <input name="refId" placeholder="e.g. SAMPLE-2026-001" aria-describedby="dc-creator-refId-error" /></label>
            <p id="dc-creator-refId-error" data-creator="refIdError" class="dc-creator-error"></p>
          </fieldset>
          <fieldset class="dc-creator-group">
            <legend><label for="dc-description">Description <span data-creator="descriptionRequired" aria-hidden="true" hidden>*</span></label></legend>
            <textarea id="dc-description" name="description" rows="2" aria-describedby="dc-creator-description-error"></textarea>
            <p id="dc-creator-description-error" data-creator="descriptionError" class="dc-creator-error"></p>
            <div class="dc-creator-pair">
              <label>Language
                <select name="descriptionLanguage" aria-describedby="dc-creator-description-language-error">
                  <option value="">Not specified</option>
                  <option value="da">Danish (da)</option>
                  <option value="en">English (en)</option>
                  <option value="other">Other</option>
                </select>
              </label>
              <label data-creator="languageField" hidden><span>Language code <span aria-hidden="true">*</span></span>
                <input name="language" spellcheck="false" aria-describedby="dc-creator-language-help dc-creator-language-error" disabled />
                <span class="dc-creator-help" id="dc-creator-language-help">For example, de.</span>
              </label>
            </div>
            <p id="dc-creator-description-language-error" data-creator="descriptionLanguageError" class="dc-creator-error"></p>
            <p id="dc-creator-language-error" data-creator="languageError" class="dc-creator-error"></p>
          </fieldset>
        </fieldset>
        <fieldset class="dc-creator-group" data-creator="geometryPanel">
          <legend data-creator="geometryLegend">Area of interest</legend>
          <div data-creator="editLayers">
            <p class="dc-creator-help" id="dc-aois">Leave AOI (Simple) empty to generate it automatically from AOI (Detailed).</p>
            <div class="dc-creator-layer-switch" data-creator="layerSwitch" role="group" aria-label="Choose which AOI to edit" aria-describedby="dc-aois dc-creator-geometry-status dc-creator-geometry-error">
              <button type="button" data-creator="editAoi" aria-pressed="true" aria-describedby="dc-simple-status dc-edit-help">AOI (Simple)</button>
              <button type="button" data-creator="editDetails" aria-pressed="false" aria-describedby="dc-detail-status dc-edit-help">AOI (Detailed)</button>
            </div>
            <div id="dc-creator-geometry-status" class="dc-creator-layer-status" role="status">
              <p id="dc-simple-status" data-creator="aoiStatus"></p>
              <p id="dc-detail-status" data-creator="detailStatus"></p>
            </div>
            <p id="dc-edit-help" data-creator="editHelp" role="status" class="dc-creator-help"></p>
            <details>
              <summary>How coverage and editing work</summary>
              <p>AOI (Simple) sets overall coverage for matching Workspaces in assigned Processes. AOI (Detailed) locates individual points, lines and areas.</p>
              <p>A drawn AOI (Simple) takes precedence. Only when it is absent can the server calculate coverage from valid AOI (Detailed) shapes. The dashed outline is a preview only. Check stored coverage after creation.</p>
              <p>Clear and Undo/Redo affect the selected draft. Fit shows visible shapes or the coordinate preview. Hiding a draft keeps it in the submission.</p>
            </details>
            ${COORDINATE_ENTRY_MARKUP}
            <p class="dc-creator-help" id="dc-coordinate-guide" data-creator="coordinateGuide" hidden>Preview checks positions without adding them. Add geometry appends the whole batch to AOI (Detailed). Cancel or Escape discards the input and preview.</p>
          </div>
          <p id="dc-creator-geometry-error" data-creator="geometryError" class="dc-creator-error" tabindex="-1"></p>
          <p id="dc-creator-map-status" data-creator="mapStatus" role="status" tabindex="-1"></p>
          <button type="button" data-creator="retryPreview" aria-describedby="dc-retry-help" hidden>Retry stored geometry</button>
          <p class="dc-creator-help" id="dc-retry-help" data-creator="retryHelp" hidden>Package created. Retry reads the stored geometry without creating another Package.</p>
        </fieldset>
        <div class="dc-creator-actions" data-creator="draftActions">
          <button type="submit" aria-describedby="dc-creator-category-status dc-creator-map-status dc-creator-geometry-error dc-creation-status" data-creator="submit">Create Package</button>
          <button type="button" data-creator="reset">Reset draft</button>
        </div>
      </form>
      <p id="dc-creation-status" data-creator="status" role="status" tabindex="-1"></p>
      <div class="dc-creator-actions">
        <button type="button" data-creator="reconcile" hidden>Check Package by ID</button>
        <button type="button" data-creator="abandon" hidden>Abandon reconciliation</button>
      </div>
      <section data-creator="result" aria-label="Created Package" hidden>
        <dl data-creator="resultFields"></dl>
        <div data-creator="description"></div>
        <details data-creator="references">
          <summary>Package ID and source links</summary>
          <dl data-creator="referenceFields"></dl>
        </details>
        <button type="button" data-creator="another">Start another Package</button>
      </section>
    </div>
    <section class="dc-creator-map" aria-label="Package geometry map">
      <div class="dc-creator-map-view" data-creator="map"></div>
      <div data-creator="basemap"></div>
      <div class="dc-creator-map-tools" data-creator="mapTools" role="group" aria-label="Geometry tools">
        <div data-creator="sketch"></div>
        <div class="dc-creator-map-actions">
          <div class="dc-creator-map-buttons">
            <button type="button" data-creator="inactiveVisible" aria-label="Show inactive geometry" aria-pressed="true" title="Hide inactive geometry">
              <calcite-icon data-creator="inactiveIcon" icon="view-visible" scale="m" aria-hidden="true"></calcite-icon>
            </button>
            <button type="button" data-creator="clear">Clear</button>
            <button type="button" data-creator="fit">Fit</button>
          </div>
          <div class="dc-creator-history-actions" data-creator="draftHistory" role="group" aria-label="Geometry history">
            <calcite-action icon="undo" text="Undo" scale="l" data-creator="undoDraft" disabled></calcite-action>
            <calcite-action icon="redo" text="Redo" scale="l" data-creator="redoDraft" disabled></calcite-action>
          </div>
        </div>
      </div>
      <calcite-tooltip data-creator="undoDraftTooltip" placement="block-start" scale="s" close-on-click hidden></calcite-tooltip>
      <calcite-tooltip data-creator="redoDraftTooltip" placement="block-start" scale="s" close-on-click hidden></calcite-tooltip>
    </section>
  `;
  const get = (name) => element.querySelector(`[data-creator="${name}"]`);
  const publicBase = import.meta.env ? import.meta.env.BASE_URL : "/";
  get("example").href = `${publicBase}${WORK_ZONE.examplePath}`;
  const history = get("draftHistory");
  const historyActions = [
    { key: "canUndo", action: get("undoDraft"), tooltip: get("undoDraftTooltip"), verb: "Undo" },
    { key: "canRedo", action: get("redoDraft"), tooltip: get("redoDraftTooltip"), verb: "Redo" },
  ];
  for (const { action, tooltip } of historyActions) tooltip.referenceElement = action;
  const form = get("form");
  const sourceUri = form.elements.namedItem("absoluteUri");
  const priority = form.elements.namedItem("priority");
  const severity = form.elements.namedItem("severity");
  const languageChoice = form.elements.namedItem("descriptionLanguage");
  const language = form.elements.namedItem("language");
  const description = form.elements.namedItem("description");
  const status = get("status");
  const lifetime = new AbortController();
  const listen = (node, name, callback) =>
    node.addEventListener(name, callback, { signal: lifetime.signal });
  const basemap = createBasemapSelector({ container: get("basemap"), settings: basemapSettings });

  let map;
  let active = false;
  let categories = null;
  let categoryRead = null;
  let categoryError = "";
  let mapError = "";
  const emptySketch = {
    mode: "aoi",
    drawing: false,
    aoiCount: 0,
    activeCount: 0,
    visibleCount: 0,
    hasDraft: false,
    showInactive: true,
  };
  let sketch = emptySketch;
  let hasFields = false;
  const invalidFields = new Map();
  let ready = false;
  let previewReady = false;
  let unloadGuard = false;

  const session = createPackageCreationSession({
    service,
    archiveService,
    onCatalogueChange,
    onState: renderSubmission,
  });

  const coordinates = createCoordinateEntry({
    element,
    get,
    getMap: () => map,
    listen,
    onChange: syncControls,
    formatError: creatorGeometryMessage,
    coordinateHelp({ ddm, example, type }) {
      const shape =
        type === "polygon"
          ? "Use at least three distinct points that are not in a straight line."
          : type === "polyline"
            ? "Use at least two distinct points."
            : "Each line adds one point.";
      const format = ddm
        ? "55° 43.477'N - 012° 38.003'E • Use N/S and E/W in either order. Minutes accept decimal commas."
        : `${example} • Separate with a comma, space, tab or semicolon. For decimal commas, use a tab or semicolon.`;
      return `${format} ${shape}`;
    },
    onAdded(batch) {
      get("mapStatus").textContent = [
        `Added ${geometryCount(batch.rows.length, "position")} to AOI (Detailed).`,
        ...batch.notes,
      ].join(" ");
    },
  });

  for (const name of ["coordinatePreview", "coordinateAdd", "coordinateCancel"]) {
    get(name).setAttribute("aria-describedby", "dc-coordinate-guide");
  }

  const references = searchReferences
    ? createPackageReferencePicker({
        read: searchReferences,
        onChange: syncControls,
        onOpenChange: syncControls,
      })
    : null;
  if (references) {
    get("packageReferences").append(references.element);
    element.append(references.dialog);
  }

  function blockUnload(event) {
    event.preventDefault();
    event.returnValue = "";
  }

  function syncRequiredFields() {
    const customSeverity = priority.value === "custom";
    const customLanguage = languageChoice.value === "other";
    get("severityField").hidden = !customSeverity;
    severity.disabled = !customSeverity;
    severity.required = customSeverity;
    get("languageField").hidden = !customLanguage;
    language.disabled = !customLanguage;
    language.required = customLanguage;
    description.required = Boolean(languageChoice.value);
    get("descriptionRequired").hidden = !description.required;
  }

  function draftChanged() {
    const state = session.snapshot();
    if (state.status !== "confirmed" && references?.ids().length) return true;
    if (state.archive) return Boolean(state.file) && state.status !== "confirmed";
    return hasFields || sketch.hasDraft || sketch.drawing || coordinates.hasInput();
  }

  function clearValidation(...fields) {
    for (const name of fields.length ? fields : invalidFields.keys()) {
      const field = invalidFields.get(name);
      if (!field) continue;
      field.removeAttribute("aria-invalid");
      get(`${name}Error`).textContent = "";
      invalidFields.delete(name);
    }
  }

  function showValidation(name, message) {
    const error = get(`${name}Error`);
    const fields = {
      geometry: get("layerSwitch"),
      severity: severity.disabled ? priority : severity,
    };
    const field = fields[name] ?? form.elements.namedItem(name) ?? error;
    field.setAttribute("aria-invalid", "true");
    error.textContent = message;
    invalidFields.set(name, field);
    return name === "geometry" ? error : field;
  }

  function editingHelp(editable, coordinateOpen) {
    if (!editable) return "Editing is paused while creation is unresolved.";
    if (!ready) return "Map editing must be ready before you can create a Package.";
    if (coordinateOpen) return "Add coordinates or cancel to resume map editing and creation.";
    if (sketch.drawing) {
      return "Finish the edit or press Escape before switching drafts or creating the Package.";
    }
    return "";
  }

  function syncControls() {
    const state = session.snapshot();
    const { status: phase, checking, archive = false, file, receipt } = state;
    const unlocked = phase === "draft" || phase === "rejected";
    const editable = !archive && unlocked;
    const locked = !active || phase === "unknown" || phase === "pending";
    get("manualMode").disabled = get("archiveMode").disabled = locked;
    get("manualMode").setAttribute("aria-pressed", String(!archive));
    get("archiveMode").setAttribute("aria-pressed", String(archive));
    get("archiveFields").hidden = !archive || phase === "confirmed";
    get("geometryPanel").hidden = archive && phase !== "confirmed";
    const available = archiveAvailable(categories);
    const categoryMessage = categoryRead
      ? "Loading categories…"
      : available
        ? ""
        : categoryError ||
          "Archive import is unavailable because the required category is missing. Reload available categories.";
    if (get("archiveCategory").textContent !== categoryMessage) {
      get("archiveCategory").textContent = categoryMessage;
    }
    get("retryArchiveCategory").hidden = available || Boolean(categoryRead);
    get("retryArchiveCategory").disabled = locked;
    if (file && phase === "draft" && archiveError(file)) {
      get("archiveFile").setAttribute("aria-invalid", "true");
    } else get("archiveFile").removeAttribute("aria-invalid");
    get("archiveFile").disabled = locked || !archive || !available || Boolean(file);
    get("clearArchive").disabled = locked || !file || !unlocked;
    get("import").disabled =
      !active ||
      Boolean(references?.isOpen()) ||
      Boolean(categoryRead) ||
      !canImport(state, categories);
    get("import").textContent =
      receipt && phase === "rejected" && !state.unavailable
        ? "Retry creation only"
        : "Import Package";
    const selection = file ? `${file.name} · ${file.size.toLocaleString()} bytes` : "";
    if (get("selection").textContent !== selection) get("selection").textContent = selection;
    get("mapTools").hidden = archive && phase !== "confirmed";
    get("sketch").hidden = get("clear").hidden = archive;
    const detailed = sketch.mode === "detailed";
    coordinates.sync({
      visible: !archive && detailed && phase !== "confirmed",
      enabled: active && ready && editable && sketch.canEnterCoordinates === true,
      valid: active && ready && editable && detailed,
      locked: sketch.coordinateEntryOpen,
    });
    const coordinateOpen = coordinates.isOpen() || sketch.coordinateEntryOpen;
    get("coordinateGuide").hidden = !coordinates.isOpen();
    references?.sync({
      visible: phase !== "confirmed",
      editable: active && unlocked && !coordinateOpen && !sketch.drawing,
    });
    const protect = (active && draftChanged()) || phase === "pending" || phase === "unknown";
    if (protect !== unloadGuard) {
      if (protect) window.addEventListener("beforeunload", blockUnload);
      else window.removeEventListener("beforeunload", blockUnload);
      unloadGuard = protect;
    }
    get("fields").disabled = !editable;
    get("submit").disabled =
      !editable ||
      !generalSubmissionCategory(categories) ||
      !ready ||
      sketch.drawing ||
      coordinateOpen ||
      Boolean(references?.isOpen());
    const switchDisabled = !editable || !ready || sketch.drawing || coordinateOpen;
    get("editAoi").disabled = switchDisabled;
    get("editDetails").disabled = switchDisabled;
    get("reset").disabled = !editable || !draftChanged();
    map?.setEditing(active && ready && editable);
    get("editAoi").setAttribute("aria-pressed", String(!detailed));
    get("editDetails").setAttribute("aria-pressed", String(detailed));
    const draftLabel = detailed ? "AOI (Detailed)" : "AOI (Simple)";
    const inactiveLabel = detailed ? "AOI (Simple)" : "AOI (Detailed)";
    const help = editingHelp(editable, coordinateOpen);
    if (get("editHelp").textContent !== help) get("editHelp").textContent = help;
    history.hidden = !editable;
    get("mapTools").setAttribute("data-geometry-mode", sketch.mode);
    for (const { key, action, tooltip, verb } of historyActions) {
      const description = sketch.nativeHistory
        ? `${verb} within the active Sketch operation for ${draftLabel}`
        : `${verb} completed change to ${draftLabel}`;
      action.setAttribute("label", description);
      action.disabled = !ready || !editable || coordinateOpen || !sketch[key];
      tooltip.textContent = description;
      tooltip.hidden = action.disabled;
    }
    const clearLabel = `Clear ${draftLabel} draft`;
    const confirmed = phase === "confirmed";
    const fitLabel = confirmed
      ? "Fit stored Package geometry"
      : coordinates.hasPreview()
        ? "Fit coordinate preview"
        : "Fit visible AOI drafts and coverage preview";
    get("clear").setAttribute("aria-label", clearLabel);
    get("clear").title = clearLabel;
    get("fit").setAttribute("aria-label", fitLabel);
    get("fit").title = fitLabel;
    get("clear").disabled =
      !editable || coordinateOpen || sketch.drawing || !(sketch.activeCount || sketch.activeError);
    const calculateMissing = !sketch.aoi;
    const calculatedPreview =
      !archive && !confirmed && calculateMissing && !sketch.detailError
        ? sketch.detailedGeometry?.aoi
        : null;
    map?.setCalculatedPreview(calculatedPreview ?? null);
    get("fit").disabled =
      sketch.drawing ||
      (!ready && !archive) ||
      !(confirmed
        ? previewReady
        : sketch.visibleCount || calculatedPreview || coordinates.hasPreview());
    const visibility = get("inactiveVisible");
    visibility.disabled = archive || !ready || coordinateOpen;
    visibility.hidden = confirmed || archive;
    visibility.setAttribute("aria-pressed", String(sketch.showInactive));
    visibility.setAttribute("aria-label", `Show ${inactiveLabel}`);
    visibility.title = `${sketch.showInactive ? "Hide" : "Show"} ${inactiveLabel}`;
    get("inactiveIcon").setAttribute("icon", sketch.showInactive ? "view-visible" : "view-hide");
    const { point = 0, polyline = 0, polygon = 0 } = sketch.counts ?? {};
    const automaticStatus = calculatedPreview
      ? "Dashed preview only"
      : "Needs valid AOI (Detailed)";
    get("aoiStatus").textContent = calculateMissing
      ? `AOI (Simple) · Automatic · ${automaticStatus}`
      : `AOI (Simple) · Manual · ${geometryCount(sketch.aoiCount, "area")}`;
    const detailRequirement = calculateMissing ? "Required" : "Optional";
    get("detailStatus").textContent = sketch.detailError
      ? `${detailRequirement} · Invalid draft`
      : `${detailRequirement} · ${geometryCount(point, "point")}, ${geometryCount(polyline, "line")}, ${geometryCount(polygon, "surface")}`;
    get("reloadCategories").disabled = !editable || Boolean(categoryRead);
    get("reconcile").disabled = Boolean(checking);
    get("abandon").disabled = Boolean(checking);
  }

  async function loadCategories() {
    if (!active || categoryRead) return;
    const controller = new AbortController();
    categoryRead = controller;
    get("categoryStatus").textContent = "Loading categories…";
    get("reloadCategories").hidden = true;
    syncControls();
    try {
      const loaded = await readCategories({
        signal: AbortSignal.any([controller.signal, AbortSignal.timeout(20_000)]),
      });
      if (controller.signal.aborted) return;
      categoryError = "";
      categories = loaded;
      get("categoryStatus").textContent = generalSubmissionCategory(categories)
        ? ""
        : "General submission is missing. Reload available categories to enable creation.";
    } catch (error) {
      if (!controller.signal.aborted) {
        categoryError = `Categories unavailable: ${error.message}`;
        get("categoryStatus").textContent = categoryError;
      }
    } finally {
      if (!controller.signal.aborted) {
        categoryRead = null;
        get("reloadCategories").hidden = Boolean(generalSubmissionCategory(categories));
        syncControls();
      }
    }
  }

  function renderResult(item, submittedUri) {
    const category = categories?.find(({ id }) => id === item.category)?.name ?? item.category;
    const fields = [
      ["Short ID", item.shortId],
      ["Category", category],
      ["Archive", item.fileName],
      ["Title", item.title],
      ["Source type", item.type],
      ["Source name", item.publication],
      ["Case / reference number", item.references],
      ["Priority", severityLabel(item.severity)],
      ["Processes", item.pipelineIds.join(", ") || "None"],
      ["Package references", item.referencedPackageIds?.length || null],
    ];
    renderFields(get("resultFields"), fields);
    get("references").open = false;
    renderFields(get("referenceFields"), [
      ["Package ID", item.id],
      ["Submitted source link", submittedUri],
      ["Stored source link", item.sourceReadback],
    ]);
    renderPackageDescriptions(get("description"), item.descriptionEntries, "");
    get("description").hidden = !item.descriptionEntries.length;
  }

  function renderFields(rows, fields) {
    rows.replaceChildren();
    for (const [label, value] of fields) {
      if (value == null || value === "") continue;
      const term = document.createElement("dt");
      term.textContent = label;
      const definition = document.createElement("dd");
      definition.textContent = value;
      rows.append(term, definition);
    }
  }

  function renderSubmission(state) {
    const { status: phase, item, knownId, message, checking } = state;
    const confirmed = phase === "confirmed";
    const unknown = phase === "unknown";
    const hideDraft = confirmed || Boolean(state.archive);
    get("fields").hidden = hideDraft;
    get("draftActions").hidden = hideDraft;
    get("editLayers").hidden = hideDraft;
    get("geometryLegend").textContent =
      confirmed || state.archive ? "Stored geometry" : "Area of interest";
    if (confirmed) map?.setEditing(false);
    get("result").hidden = !confirmed;
    get("reconcile").hidden = !unknown || !knownId;
    get("abandon").hidden = !unknown;
    get("abandon").textContent =
      state.stage === "upload" ? "Abandon upload" : "Abandon reconciliation";
    if (state.archive && !confirmed) status.textContent = archiveMessage(state);
    else if (phase === "pending") status.textContent = "Creating Package…";
    else if (phase === "rejected") status.textContent = `Package creation rejected. ${message}`;
    else if (unknown) {
      status.textContent = [
        "Creation outcome unknown.",
        knownId ? `Package ID: ${knownId}.` : "No trusted Package ID is available.",
        checking ? "Checking the Package by ID…" : message,
        knownId ? "Check Package by ID only reads the result. It does not submit again." : "",
        "Keep the submitted details for operator review before attempting another creation.",
      ]
        .filter(Boolean)
        .join(" ");
    } else if (confirmed) {
      status.textContent = `Package ${item.shortId} created.`;
      renderResult(item, state.submittedUri);
      map?.clear({ all: true });
      hasFields = false;
      showStoredGeometry();
    } else status.textContent = "";
    syncControls();
    if (!state.archive && phase === "rejected") {
      let first;
      for (const [name, messages] of Object.entries(state.fieldErrors ?? {})) {
        const target = name === "language" && language.disabled ? "descriptionLanguage" : name;
        const control = showValidation(target, messages.join(" "));
        first ??= control;
      }
      if (active) (first ?? status).focus();
    } else if (active && (confirmed || unknown || phase === "rejected")) status.focus();
  }

  function showStoredGeometry(reload = false) {
    const { item } = session.snapshot();
    if (!active || !item) return;
    if (!map) {
      get("mapStatus").textContent = mapError || "Map unavailable.";
      get("retryHelp").hidden = false;
      get("retryPreview").hidden = false;
      return;
    }
    get("retryPreview").hidden = true;
    get("retryHelp").hidden = true;
    void map.showPackage(item.id, { reload });
  }

  function makeMap() {
    mapError = "";
    get("mapStatus").textContent = "Loading map…";
    try {
      map = createMap({
        container: get("map"),
        sketchHost: get("sketch"),
        onReady(value, message) {
          if (lifetime.signal.aborted) return;
          ready = value;
          mapError = value ? "" : message || "Map unavailable.";
          if (session.snapshot().status !== "confirmed" && !session.snapshot().archive) {
            get("mapStatus").textContent = message ?? "";
          }
          syncControls();
        },
        onSketchState(state) {
          if (lifetime.signal.aborted) return;
          if (
            state.aoi !== sketch.aoi ||
            state.detailedGeometry !== sketch.detailedGeometry ||
            state.detailError !== sketch.detailError
          ) {
            clearValidation("geometry");
          }
          sketch = state;
          if (!session.snapshot().archive && session.snapshot().status !== "confirmed") {
            const label = sketch.mode === "detailed" ? "AOI (Detailed)" : "AOI (Simple)";
            get("mapStatus").textContent = state.message
              ? `${label} · ${creatorGeometryMessage(state.message)}`
              : state.drawing
                ? `${label} edit in progress.`
                : "";
          }
          syncControls();
        },
        onPreviewState(state) {
          if (lifetime.signal.aborted || (!active && session.snapshot().archive)) return;
          previewReady = state.hasAoi && state.status === "ready";
          get("retryPreview").hidden =
            state.status === "loading" || previewReady || !session.snapshot().item;
          get("retryHelp").hidden = get("retryPreview").hidden;
          if (session.snapshot().status === "confirmed") {
            get("mapStatus").textContent =
              state.status === "ready" && !state.hasAoi
                ? "The stored response did not include a displayable AOI."
                : packageGeometryMessage(state);
          }
          syncControls();
        },
      });
      basemap?.setView(map.view);
    } catch (error) {
      mapError = `Map unavailable: ${error.message}`;
      get("mapStatus").textContent = mapError;
    }
  }

  function reset({ abandon = false, focus = true, archive = session.snapshot().archive } = {}) {
    if (!session.reset({ abandon, archive })) return;
    references?.reset();
    get("archiveFile").value = "";
    get("retryPreview").hidden = true;
    get("retryHelp").hidden = true;
    previewReady = false;
    get("resultFields").replaceChildren();
    get("referenceFields").replaceChildren();
    get("description").replaceChildren();
    coordinates.close({ focus: false });
    form.reset();
    syncRequiredFields();
    hasFields = false;
    clearValidation();
    sketch = emptySketch;
    get("mapStatus").textContent = mapError;
    map?.clear({ all: true });
    void map?.showPackage(null);
    syncControls();
    if (focus) {
      if (!archive) sourceUri.focus();
      else if (!get("archiveFile").disabled) get("archiveFile").focus();
      else get("archiveMode").focus();
    }
  }

  function discardMessage() {
    if (session.snapshot().unavailable)
      return "Clear the selection and discard the reference to this unavailable upload?";
    if (session.snapshot().receipt) {
      return "Forget this upload and discard Package references? This does not delete the stored attachment.";
    }
    return "Discard the selected archive and Package references?";
  }

  function switchMode(archive) {
    const state = session.snapshot();
    if (!active || Boolean(state.archive) === archive) return;
    if (["pending", "unknown"].includes(state.status)) return;
    const warning = state.archive
      ? discardMessage()
      : "Discard the manual draft, geometry, coordinate input and Package references?";
    if (!draftChanged() || confirm(warning)) reset({ archive });
  }

  listen(get("manualMode"), "click", () => switchMode(false));
  listen(get("archiveMode"), "click", () => switchMode(true));
  listen(get("retryArchiveCategory"), "click", () => void loadCategories());
  listen(get("archiveFile"), "change", (event) => {
    const file = event.target.files?.[0];
    if (active && file && !event.target.disabled) {
      session.selectArchive(file);
      (get("import").disabled ? get("clearArchive") : get("import")).focus();
    }
  });
  listen(get("clearArchive"), "click", () => {
    if (!get("clearArchive").disabled && confirm(discardMessage())) reset();
  });
  listen(get("import"), "click", () => {
    if (!get("import").disabled) void session.importArchive(categories, references?.ids());
  });

  listen(form, "input", (event) => {
    const name = event.target.name;
    clearValidation(name);
    if (name === "descriptionLanguage") clearValidation("description", "language");
    if (name === "language") clearValidation("descriptionLanguage");
    if (name === "priority") clearValidation("severity");
    syncRequiredFields();
    hasFields = [...new FormData(form).values()].some(Boolean);
    syncControls();
  });
  listen(get("editAoi"), "click", () => {
    if (!get("editAoi").disabled) map.setMode("aoi");
  });
  listen(get("editDetails"), "click", () => {
    if (!get("editDetails").disabled) map.setMode("detailed");
  });
  listen(get("inactiveVisible"), "click", () => {
    if (!get("inactiveVisible").disabled) map.setInactiveVisible(!sketch.showInactive);
  });
  listen(form, "submit", (event) => {
    event.preventDefault();
    if (get("submit").disabled || coordinates.isOpen() || sketch.coordinateEntryOpen) return;
    try {
      clearValidation();
      const fields = Object.fromEntries(new FormData(form));
      fields.calculateSimplifiedAoiIfMissing = !sketch.aoi;
      fields.referencedPackageIds = references?.ids();
      const request = createPackageRequest(
        fields,
        categories,
        sketch.aoi,
        sketch.detailedGeometry,
        sketch.detailError
      );
      void session.submit(request);
    } catch (error) {
      if (error instanceof PackageDraftError) {
        const message =
          error.field === "geometry" ? creatorGeometryMessage(error.message) : error.message;
        showValidation(error.field, message).focus();
      } else {
        status.textContent = error.message;
        status.focus();
      }
    }
  });
  listen(get("reloadCategories"), "click", () => void loadCategories());
  listen(get("undoDraft"), "click", () => {
    if (!get("undoDraft").disabled) void map.undo();
  });
  listen(get("redoDraft"), "click", () => {
    if (!get("redoDraft").disabled) void map.redo();
  });
  listen(get("clear"), "click", () => {
    if (get("clear").disabled) return;
    map.clear();
    get("mapStatus").textContent =
      sketch.mode === "detailed" ? "AOI (Detailed) draft cleared." : "AOI (Simple) draft cleared.";
    get("mapStatus").focus();
  });
  listen(get("fit"), "click", () => void map.focus());
  listen(get("retryPreview"), "click", () => {
    if (get("retryPreview").hidden || !session.snapshot().item) return;
    if (!map) makeMap();
    showStoredGeometry(true);
  });
  listen(get("reset"), "click", () => {
    if (
      !session.snapshot().archive &&
      draftChanged() &&
      confirm(
        "Discard this Package draft, including both geometry layers, coordinate input and Package references?"
      )
    ) {
      reset();
    }
  });
  listen(get("another"), "click", () => {
    if (session.snapshot().status === "confirmed") reset();
  });
  listen(get("reconcile"), "click", () => void session.reconcile());
  listen(get("abandon"), "click", () => {
    if (
      confirm(
        session.snapshot().stage === "upload"
          ? "An attachment may already exist. Abandon this upload and risk a duplicate attachment?"
          : "The Package may have been created. Abandon reconciliation and risk a duplicate Package?"
      )
    ) {
      reset({ abandon: true });
    }
  });

  syncRequiredFields();
  syncControls();
  return {
    element,
    activate() {
      active = true;
      if (!map) makeMap();
      syncControls();
      if (session.snapshot().archive) renderSubmission(session.snapshot());
      if (!categories || (!session.snapshot().archive && !generalSubmissionCategory(categories))) {
        void loadCategories();
      }
    },
    deactivate() {
      active = false;
      categoryRead?.abort();
      categoryRead = null;
      session.suspendArchive();
      if (session.snapshot().archive) {
        if (session.snapshot().status !== "unknown") reset({ archive: false, focus: false });
      } else if (draftChanged()) reset({ focus: false });
      else coordinates.close({ focus: false });
      syncControls();
    },
    allowLeave() {
      const { status: phase } = session.snapshot();
      if (phase === "pending" || phase === "unknown") {
        status.focus();
        return false;
      }
      return (
        !draftChanged() ||
        confirm(
          session.snapshot().archive
            ? discardMessage()
            : "Discard this Package draft and leave Package Creator?"
        )
      );
    },
    destroy() {
      active = false;
      coordinates.close({ focus: false });
      lifetime.abort();
      window.removeEventListener("beforeunload", blockUnload);
      categoryRead?.abort();
      references?.destroy();
      session.destroy();
      basemap?.destroy();
      map?.destroy();
      element.remove();
    },
  };
}
