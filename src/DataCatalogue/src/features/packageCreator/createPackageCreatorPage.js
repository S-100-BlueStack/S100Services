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

function geometryCount(count, name) {
  return `${count} ${name}${count === 1 ? "" : "s"}`;
}

export function createPackageCreatorPage({
  service,
  readCategories,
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
      <h1>Package Creator</h1>
      <form data-creator="form" novalidate>
        <fieldset data-creator="fields" aria-label="Package draft">
          <p class="dc-creator-help">Fields marked * are required.</p>
          <fieldset class="dc-creator-group">
            <legend>Package details</legend>
            <div class="dc-creator-pair">
              <p aria-describedby="dc-creator-category-error dc-creator-category-status">Category<br /><strong>General submission</strong></p>
              <label>Priority
                <select name="priority" aria-describedby="dc-creator-severity-error">
                  <option value="">Not prioritized</option>
                  <option value="highest">Highest priority</option>
                  <option value="custom">Custom severity</option>
                </select>
              </label>
            </div>
            <p class="dc-creator-help">Category can automatically bind the Package to Workstreams.</p>
            <p id="dc-creator-category-error" data-creator="categoryError" class="dc-creator-error" tabindex="-1"></p>
            <div id="dc-creator-category-status" data-creator="categoryStatus" role="status"></div>
            <button type="button" data-creator="reloadCategories" hidden>Retry category read</button>
            <label data-creator="severityField" hidden><span>Severity <span aria-hidden="true">*</span></span>
              <input name="severity" inputmode="numeric" spellcheck="false" aria-describedby="dc-creator-severity-help dc-creator-severity-error" disabled />
              <span class="dc-creator-help" id="dc-creator-severity-help">Whole number from 0 to 18446744073709551615.</span>
            </label>
            <p id="dc-creator-severity-error" data-creator="severityError" class="dc-creator-error"></p>
            <label>Title <input name="title" aria-describedby="dc-creator-title-error" /></label>
            <p id="dc-creator-title-error" data-creator="titleError" class="dc-creator-error"></p>
          </fieldset>
          <fieldset class="dc-creator-group">
            <legend>Source</legend>
            <label><span>Source URI <span aria-hidden="true">*</span></span>
              <input name="absoluteUri" required spellcheck="false" aria-describedby="dc-creator-source-help dc-creator-uri-error" />
            </label>
            <p class="dc-creator-help" id="dc-creator-source-help">Use an absolute URI. Enter the case number separately.</p>
            <p id="dc-creator-uri-error" data-creator="absoluteUriError" class="dc-creator-error"></p>
            <div class="dc-creator-pair">
              <div>
                <label>Source name <input name="source" aria-describedby="dc-creator-provenance dc-creator-source-error" /></label>
                <p id="dc-creator-source-error" data-creator="sourceError" class="dc-creator-error"></p>
              </div>
              <div>
                <label>Source type <input name="type" aria-describedby="dc-creator-provenance dc-creator-type-error" /></label>
                <p id="dc-creator-type-error" data-creator="typeError" class="dc-creator-error"></p>
              </div>
            </div>
            <p class="dc-creator-help" id="dc-creator-provenance">Describe the originating dataset or document and its type.</p>
            <label>Case / reference number <input name="refId" aria-describedby="dc-creator-refId-error" /></label>
            <p id="dc-creator-refId-error" data-creator="refIdError" class="dc-creator-error"></p>
          </fieldset>
          <fieldset class="dc-creator-group">
            <legend>Description</legend>
            <label><span>Description text <span data-creator="descriptionRequired" aria-hidden="true" hidden>*</span></span>
              <textarea name="description" rows="2" aria-describedby="dc-creator-description-error"></textarea></label>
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
        <fieldset class="dc-creator-group">
          <legend data-creator="geometryLegend">Geometry (required)</legend>
          <label data-creator="modeField">Creation mode
            <select data-creator="mode" aria-describedby="dc-creator-geometry-help dc-creator-submission dc-creator-map-status dc-creator-geometry-error">
              <option value="detailed">Detailed geometry</option>
              <option value="aoi">AOI only</option>
            </select>
          </label>
          <p id="dc-creator-geometry-help" class="dc-creator-help" data-creator="aoiHelp"></p>
          <p id="dc-creator-submission" data-creator="submissionGeometry"></p>
          <p id="dc-creator-geometry-error" data-creator="geometryError" class="dc-creator-error" tabindex="-1"></p>
          <p id="dc-creator-map-status" data-creator="mapStatus" role="status" tabindex="-1"></p>
          <button type="button" data-creator="retryPreview" hidden>Retry stored geometry</button>
        </fieldset>
        <div class="dc-creator-actions" data-creator="draftActions">
          <button type="submit" data-creator="submit">Create Package</button>
          <button type="button" data-creator="reset">Reset draft</button>
        </div>
      </form>
      <p data-creator="status" role="status" tabindex="-1"></p>
      <div class="dc-creator-actions">
        <button type="button" data-creator="reconcile" hidden>Check Package by ID</button>
        <button type="button" data-creator="abandon" hidden>Abandon reconciliation</button>
      </div>
      <section data-creator="result" aria-label="Created Package" hidden>
        <dl data-creator="resultFields"></dl>
        <div data-creator="description"></div>
        <button type="button" data-creator="another">Start another Package</button>
      </section>
    </div>
    <section class="dc-creator-map" aria-label="Package geometry map">
      <div class="dc-creator-map-view" data-creator="map"></div>
      <div data-creator="basemap"></div>
      <div class="dc-creator-map-tools" role="group" aria-label="Geometry tools">
        <div data-creator="sketch"></div>
        <div class="dc-creator-map-actions">
          <button type="button" data-creator="clear">Clear</button>
          <button type="button" data-creator="fit">Fit</button>
        </div>
      </div>
    </section>
  `;
  const get = (name) => element.querySelector(`[data-creator="${name}"]`);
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
  const emptySketch = { mode: "detailed", drawing: false, count: 0, hasDraft: false };
  let sketch = emptySketch;
  let hasFields = false;
  const invalidFields = new Map();
  let ready = false;
  let previewReady = false;
  let unloadGuard = false;

  const session = createPackageCreationSession({
    service,
    onCatalogueChange,
    onState: renderSubmission,
  });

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
    return hasFields || sketch.hasDraft || sketch.drawing;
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
      geometry: get("mode"),
      severity: severity.disabled ? priority : severity,
    };
    const field = fields[name] ?? form.elements.namedItem(name) ?? error;
    field.setAttribute("aria-invalid", "true");
    error.textContent = message;
    invalidFields.set(name, field);
    return name === "geometry" ? error : field;
  }

  function syncControls() {
    const { status: phase, checking } = session.snapshot();
    const editable = phase === "draft" || phase === "rejected";
    const protect = (active && draftChanged()) || phase === "pending" || phase === "unknown";
    if (protect !== unloadGuard) {
      if (protect) window.addEventListener("beforeunload", blockUnload);
      else window.removeEventListener("beforeunload", blockUnload);
      unloadGuard = protect;
    }
    get("fields").disabled = !editable;
    get("submit").disabled =
      !editable || !generalSubmissionCategory(categories) || !ready || sketch.drawing;
    get("mode").disabled = !editable || !ready || sketch.drawing;
    get("reset").disabled = !editable || !draftChanged();
    map?.setEditing(active && ready && editable);
    const detailed = sketch.mode === "detailed";
    get("mode").value = sketch.mode;
    const draftLabel = detailed ? "detailed geometry draft" : "AOI draft";
    const clearLabel = `Clear ${draftLabel}`;
    const fitLabel = phase === "confirmed" ? "Fit stored Package geometry" : `Fit ${draftLabel}`;
    get("clear").setAttribute("aria-label", clearLabel);
    get("clear").title = clearLabel;
    get("fit").setAttribute("aria-label", fitLabel);
    get("fit").title = fitLabel;
    get("clear").disabled = !editable || !sketch.count || sketch.drawing;
    get("fit").disabled = sketch.drawing || !ready || (!sketch.count && !previewReady);
    get("aoiHelp").textContent = detailed
      ? "Draw points, lines or surfaces, including rectangles and circles. The saved AOI can cover gaps between details. Press Escape to cancel."
      : "Draw simplified coverage using rectangles, polygons or circles. Select an area to edit or delete it. Press Escape to cancel.";
    const summary = formatGeometrySummary(sketch, phase);
    const inactiveLabel = detailed ? "AOI-only" : "Detailed geometry";
    get("submissionGeometry").textContent =
      summary && sketch.inactiveCount
        ? `${summary} ${inactiveLabel} draft is kept and excluded from this submission.`
        : summary;
    get("submit").textContent = detailed ? "Create with detailed geometry" : "Create with AOI only";
    get("reloadCategories").disabled = !editable || Boolean(categoryRead);
    get("reconcile").disabled = Boolean(checking);
    get("abandon").disabled = Boolean(checking);
  }

  function formatGeometrySummary(state, phase) {
    if (phase === "confirmed") return "";
    const prefix =
      phase === "pending" || phase === "unknown" ? "Submitted geometry" : "Will submit";
    if (state.mode === "aoi") {
      return `${prefix}: AOI only (${geometryCount(state.count, "area")}).`;
    }
    const { point = 0, polyline = 0, polygon = 0 } = state.counts ?? {};
    return `${prefix}: Detailed geometry (${geometryCount(point, "point")}, ${geometryCount(polyline, "line")}, ${geometryCount(polygon, "surface")}).`;
  }

  async function loadCategories() {
    if (categoryRead) return;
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
      categories = loaded;
      get("categoryStatus").textContent = generalSubmissionCategory(categories)
        ? ""
        : "General submission is missing from the category catalogue.";
    } catch (error) {
      if (!controller.signal.aborted) {
        get("categoryStatus").textContent = `Categories unavailable: ${error.message}`;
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
      ["Package ID", item.id],
      ["Category", category],
      ["Submitted Source URI", submittedUri],
      ["Source readback", item.sourceReadback],
      ["Title", item.title],
      ["Source type", item.type],
      ["Source name", item.publication],
      ["Case / reference number", item.references],
      ["Severity", severityLabel(item.severity)],
      ["Workstreams", item.pipelineIds.join(", ") || "None"],
    ];
    const rows = get("resultFields");
    rows.replaceChildren();
    for (const [label, value] of fields) {
      if (value == null || value === "") continue;
      const term = document.createElement("dt");
      term.textContent = label;
      const definition = document.createElement("dd");
      definition.textContent = value;
      rows.append(term, definition);
    }
    renderPackageDescriptions(get("description"), item.descriptionEntries, "");
    get("description").hidden = !item.descriptionEntries.length;
  }

  function renderSubmission(state) {
    const { status: phase, item, knownId, message, checking } = state;
    const confirmed = phase === "confirmed";
    const unknown = phase === "unknown";
    get("fields").hidden = confirmed;
    get("draftActions").hidden = confirmed;
    get("aoiHelp").hidden = confirmed || unknown || phase === "pending";
    get("modeField").hidden = confirmed;
    get("geometryLegend").textContent = confirmed ? "Stored geometry" : "Geometry (required)";
    if (confirmed) map?.setEditing(false);
    get("result").hidden = !confirmed;
    get("reconcile").hidden = !unknown || !knownId;
    get("abandon").hidden = !unknown;
    if (phase === "pending") status.textContent = "Creating Package…";
    else if (phase === "rejected") status.textContent = `Package creation rejected. ${message}`;
    else if (unknown) {
      status.textContent = [
        "Creation outcome unknown.",
        knownId ? `Package ID: ${knownId}.` : "No trusted Package ID is available.",
        checking ? "Checking the Package by ID…" : message,
        "Keep the submitted details for operator review before attempting another creation.",
      ]
        .filter(Boolean)
        .join(" ");
    } else if (confirmed) {
      status.textContent = `Package ${item.shortId} created.`;
      renderResult(item, state.submittedUri);
      map?.clear({ all: true });
      hasFields = false;
      void map?.showPackage(item.id);
    } else status.textContent = "";
    syncControls();
    if (phase === "rejected") {
      let first;
      for (const [name, messages] of Object.entries(state.fieldErrors ?? {})) {
        const target = name === "language" && language.disabled ? "descriptionLanguage" : name;
        const control = showValidation(target, messages.join(" "));
        first ??= control;
      }
      if (active) (first ?? status).focus();
    } else if (active && (confirmed || unknown)) status.focus();
  }

  function makeMap() {
    get("mapStatus").textContent = "Loading map…";
    try {
      map = createMap({
        container: get("map"),
        sketchHost: get("sketch"),
        onReady(value, message) {
          ready = value;
          if (!value || session.snapshot().status !== "confirmed") {
            get("mapStatus").textContent = message ?? "";
          }
          syncControls();
        },
        onSketchState(state) {
          if (
            state.mode !== sketch.mode ||
            state.aoi !== sketch.aoi ||
            state.detailedGeometry !== sketch.detailedGeometry
          ) {
            clearValidation("geometry");
          }
          sketch = state;
          if (session.snapshot().status !== "confirmed") {
            const label = sketch.mode === "detailed" ? "Detailed geometry" : "AOI";
            get("mapStatus").textContent =
              state.message ?? (state.drawing ? `${label} edit in progress.` : "");
          }
          syncControls();
        },
        onPreviewState(state) {
          previewReady = state.hasAoi && state.status === "ready";
          get("retryPreview").hidden =
            state.status === "loading" || previewReady || !session.snapshot().item;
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
      get("mapStatus").textContent = `Map unavailable: ${error.message}`;
    }
  }

  function reset({ abandon = false, focus = true } = {}) {
    if (!session.reset({ abandon })) return;
    form.reset();
    syncRequiredFields();
    hasFields = false;
    clearValidation();
    sketch = emptySketch;
    get("mapStatus").textContent = "";
    map?.clear({ all: true });
    void map?.showPackage(null);
    syncControls();
    if (focus) sourceUri.focus();
  }

  listen(form, "input", (event) => {
    if (event.target === get("mode")) return;
    const name = event.target.name;
    clearValidation(name);
    if (name === "descriptionLanguage") clearValidation("description", "language");
    if (name === "language") clearValidation("descriptionLanguage");
    if (name === "priority") clearValidation("severity");
    syncRequiredFields();
    hasFields = [...new FormData(form).values()].some(Boolean);
    syncControls();
  });
  listen(get("mode"), "change", () => {
    if (!get("mode").disabled) map.setMode(get("mode").value);
    get("mode").value = sketch.mode;
  });
  listen(form, "submit", (event) => {
    event.preventDefault();
    if (get("submit").disabled) return;
    try {
      clearValidation();
      const fields = Object.fromEntries(new FormData(form));
      fields.geometryMode = sketch.mode;
      const request = createPackageRequest(fields, categories, sketch.aoi, sketch.detailedGeometry);
      void session.submit(request);
    } catch (error) {
      if (error instanceof PackageDraftError) {
        showValidation(error.field, error.message).focus();
      } else {
        status.textContent = error.message;
        status.focus();
      }
    }
  });
  listen(get("reloadCategories"), "click", () => void loadCategories());
  listen(get("clear"), "click", () => {
    if (get("clear").disabled) return;
    map.clear();
    get("mapStatus").textContent =
      sketch.mode === "detailed" ? "Detailed geometry draft cleared." : "AOI draft cleared.";
    get("mapStatus").focus();
  });
  listen(get("fit"), "click", () => void map.focus());
  listen(get("retryPreview"), "click", () => {
    void map.showPackage(session.snapshot().item.id, { reload: true });
  });
  listen(get("reset"), "click", () => {
    if (draftChanged() && confirm("Discard this Package draft, including both geometry modes?")) {
      reset();
    }
  });
  listen(get("another"), "click", () => reset());
  listen(get("reconcile"), "click", () => void session.reconcile());
  listen(get("abandon"), "click", () => {
    if (
      confirm(
        "The Package may have been created. Abandon this reconciliation and discard the submitted draft?"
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
      if (!generalSubmissionCategory(categories)) void loadCategories();
    },
    deactivate() {
      active = false;
      categoryRead?.abort();
      categoryRead = null;
      if (draftChanged()) reset({ focus: false });
      syncControls();
    },
    allowLeave() {
      const { status: phase } = session.snapshot();
      if (phase === "pending" || phase === "unknown") {
        status.focus();
        return false;
      }
      return !draftChanged() || confirm("Discard this Package draft and leave Package Creator?");
    },
    destroy() {
      lifetime.abort();
      window.removeEventListener("beforeunload", blockUnload);
      categoryRead?.abort();
      session.destroy();
      basemap?.destroy();
      map?.destroy();
      element.remove();
    },
  };
}
