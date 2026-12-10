import {
  GEOMETRY_FIELDS,
  GEOMETRY_LABELS,
  geometrySummaryLabel,
} from "../../shared/api/packageGeometryEvidence.js";
import {
  sameGeometryValue,
  serializeGeometryEdit,
} from "../../shared/api/packageGeometryEditor.js";
import {
  COORDINATE_ENTRY_MARKUP,
  createCoordinateEntry,
} from "../packageCreator/createCoordinateEntry.js";

import {
  editorGroupHasGeometry,
  editorScopeGroups,
  editorWorkingGroups,
} from "../map/packageCreator/packageEditorGeometryDraft.js";

const editorCoordinateMarkup = COORDINATE_ENTRY_MARKUP.replace(
  /((?:id|aria-controls|aria-describedby)=")([^"]+)"/g,
  (_, attribute, references) =>
    `${attribute}${references.replaceAll("dc-creator-coordinate-", "dc-editor-coordinate-")}"`
);

const ACTIONS = GEOMETRY_LABELS.flatMap((label, index) => {
  const name = index ? label.toLowerCase() : label;
  return [
    ...(index ? [{ index, id: `clear${index}`, mode: "clear", label: `Clear all ${name}` }] : []),
    {
      index,
      id: `restore${index}`,
      mode: "restoreOriginal",
      label: index ? `Restore original ${name}` : "Restore original AOI",
    },
    { index, id: `reset${index}`, mode: null, label: `Remove staged changes to ${name}` },
    { index, id: `discard${index}`, review: true, label: `Discard staged changes to ${name}` },
  ];
});

export function createPackageGeometryPanel({ createMap, getEditor, onInteraction }) {
  const panel = document.createElement("section");
  panel.className = "dc-editor-geometry";
  panel.setAttribute("aria-label", "Geometry");
  panel.innerHTML = `
    <div class="dc-editor-geometry__toolbar dc-assignment-toolbar">
      <label>Edit <select data-geometry="scope" aria-label="Geometry editing scope">
        <option value="aoi">Simplified AOI</option><option value="detailed">Detailed geometry</option>
      </select></label>
      <label><input type="checkbox" data-geometry="visible" checked> Show inactive geometry</label>
      <button type="button" data-geometry="fit">Fit</button>
      <button type="button" data-geometry="original">View original</button>
      <label data-geometry="reviewLabel" hidden>Compare <select data-geometry="review">
        <option value="latest">Current review</option>
        <option value="baseline">Originally edited</option>
        <option value="draft">Staged geometry</option>
      </select></label>
    </div>
    <div class="dc-editor-geometry__tools dc-assignment-toolbar">
      <div data-geometry="sketch" class="dc-editor-geometry__sketch"></div>
      <button type="button" data-geometry="undo" aria-label="Undo geometry edit" title="Undo geometry edit"><calcite-icon icon="undo" scale="s" aria-hidden="true"></calcite-icon></button>
      <button type="button" data-geometry="redo" aria-label="Redo geometry edit" title="Redo geometry edit"><calcite-icon icon="redo" scale="s" aria-hidden="true"></calcite-icon></button>
      <button type="button" data-geometry="calculate">Calculate AOI</button>
      <details data-geometry="actions" hidden>
        <summary data-geometry="actionsSummary">AOI actions</summary>
        <div class="dc-editor-geometry__actions-menu dc-assignment-toolbar">
          ${ACTIONS.map(({ id, label }) => `<button type="button" data-geometry="${id}" hidden>${label}</button>`).join("")}
        </div>
      </details>
      ${editorCoordinateMarkup}
    </div>
    <div data-geometry="map" class="dc-editor-geometry__map" aria-label="Package geometry map"></div>
    <div class="dc-editor-geometry__footer">
      <ul class="dc-editor-geometry__legend" aria-label="Map legend">
        <li data-geometry="legend0"><span class="dc-editor-geometry__legend-aoi"></span>Simplified AOI</li>
        <li data-geometry="legend1"><span class="dc-editor-geometry__legend-point"></span>Points</li>
        <li data-geometry="legend2"><span class="dc-editor-geometry__legend-line"></span>Curves</li>
        <li data-geometry="legend3"><span class="dc-editor-geometry__legend-line"></span>Surfaces</li>
      </ul>
      <p data-geometry="status" role="status"></p>
      <div class="dc-assignment-toolbar">
        <button type="button" data-geometry="retry">Retry Original</button>
        <button type="button" data-geometry="save">Save geometry</button>
      </div>
    </div>`;
  const get = (name) => panel.querySelector(`[data-geometry="${name}"]`);
  let map;
  let sketch = {};
  let error = "";
  let state;
  let updates = false;
  let lastValidation;
  const commandHistory = new Map();
  const abort = new AbortController();
  const listen = (element, event, handler) =>
    element.addEventListener(event, handler, { signal: abort.signal });
  const scope = () => (get("scope").value === "detailed" ? "detailed" : "aoi");
  const coordinateEntry = createCoordinateEntry({
    element: panel,
    get: (name) => panel.querySelector(`[data-creator="${name}"]`),
    getMap: () => map,
    allowedTypes: () =>
      (sketch.coordinateGroups ?? []).flatMap((index) =>
        index ? [[null, "point", "polyline", "polygon"][index]] : []
      ),
    listen,
    onChange: () => refresh(),
    onAdded() {},
  });

  function commands() {
    const key = scope();
    if (!commandHistory.has(key)) commandHistory.set(key, { undo: [], redo: [] });
    return commandHistory.get(key);
  }

  function apply(changes) {
    const entries = Object.entries(changes).filter(
      ([field, operation]) => !sameGeometryValue(state.operations[field] ?? null, operation)
    );
    if (!entries.length) return;
    const history = commands();
    history.undo.push({
      before: Object.fromEntries(
        entries.map(([field]) => [field, state.operations[field] ?? null])
      ),
      after: Object.fromEntries(entries),
    });
    if (history.undo.length > 25) history.undo.shift();
    history.redo.length = 0;
    if (!getEditor().setGeometryOperations(Object.fromEntries(entries))) history.undo.pop();
  }

  function closeActions() {
    get("actions").open = false;
    (get("actions").hidden ? get("scope") : get("actionsSummary")).focus();
  }

  function refreshActions(currentScope, available, interacting) {
    const indices = editorScopeGroups(currentScope);
    const base = state.geometry;
    const working = base && editorWorkingGroups(base, state.operations);
    let hasActions = false;
    for (const { id, index, mode, review } of ACTIONS) {
      const field = base?.context.fields[index];
      const operation = state.operations[GEOMETRY_FIELDS[index]];
      const present =
        operation?.mode === "restoreOriginal"
          ? field?.original?.present
          : editorGroupHasGeometry(working?.[index], index);
      const relevant = review
        ? Boolean(state.review && operation)
        : !state.review &&
          (mode === null
            ? Boolean(operation)
            : field?.allowedModes.includes(mode) &&
              (mode === "clear"
                ? present
                : operation?.mode !== mode && field.comparison !== "unchanged"));
      const button = get(id);
      button.hidden = !indices.includes(index) || !relevant || Boolean(state.originalOpen);
      button.disabled =
        interacting || (review ? Boolean(state.pending || state.loading) : !available);
      hasActions ||= !button.hidden;
    }
    const actions = get("actions");
    get("actionsSummary").textContent = currentScope === "aoi" ? "AOI actions" : "More actions";
    if (!hasActions) actions.open = false;
    actions.hidden = !hasActions;
  }

  function replay(action, opposite) {
    if (sketch.drawing) {
      void map?.[action]();
      return;
    }
    const history = commands();
    const step = history[action].pop();
    if (!step) return;
    history[opposite].push(step);
    if (!getEditor().setGeometryOperations(action === "undo" ? step.before : step.after)) {
      history[opposite].pop();
      history[action].push(step);
    }
  }

  function refresh(sync = true) {
    if (!state || updates) return;
    updates = true;
    try {
      const currentScope = scope();
      const currentIndices = editorScopeGroups(currentScope);
      const reviewView = get("review").value;
      const base =
        (state.review && reviewView === "latest" && state.freshGeometry) || state.geometry;
      const displayOperations = !state.review || reviewView === "draft" ? state.operations : {};
      const locked =
        state.pending ||
        state.loading ||
        state.originalLoading ||
        Boolean(state.review) ||
        !state.coherent;
      const original = state.originalOpen;
      const interacting = Boolean(sketch.drawing || coordinateEntry.isOpen());
      const available = !locked && !original;
      if (sync)
        map?.sync({
          base,
          operations: displayOperations,
          scope: currentScope,
          enabled: available,
          originalOpen: original,
          original: state.original?.originalGroups,
          showInactive: get("visible").checked,
        });
      const hasDraft = Object.keys(state.operations).length > 0;
      if (
        available &&
        hasDraft &&
        (lastValidation?.base !== state.geometry || lastValidation?.operations !== state.operations)
      ) {
        lastValidation = { base: state.geometry, operations: state.operations, message: "" };
        try {
          serializeGeometryEdit(state.geometry, state.operations);
        } catch (failure) {
          lastValidation.message = failure.message;
        }
      }
      const validation = available && hasDraft ? lastValidation.message : "";
      get("reviewLabel").hidden = !state.review;
      get("review").disabled = state.loading || state.pending;
      for (const name of ["scope", "visible"])
        get(name).disabled = interacting || state.pending || original;
      get("calculate").hidden = currentScope !== "aoi";
      get("calculate").disabled =
        !available || interacting || !base?.context.fields[0].allowedModes.includes("calculate");
      refreshActions(currentScope, available, interacting);
      get("fit").disabled = !sketch.ready || !base || (original && !state.original?.originalGroups);
      const history = commands();
      for (const [action, supported] of [
        ["undo", sketch.canUndo],
        ["redo", sketch.canRedo],
      ]) {
        get(action).disabled =
          !available ||
          coordinateEntry.isOpen() ||
          !(sketch.drawing ? supported : history[action].length);
      }
      get("original").disabled =
        state.pending ||
        interacting ||
        (!original && (Boolean(state.review) || !base?.context.originalAvailable));
      get("original").textContent = original ? "Show current" : "View original";
      get("retry").hidden = !original || !state.originalError;
      get("retry").disabled = state.originalLoading;
      const coordinateTypesAvailable = (sketch.coordinateGroups ?? []).some((index) => index > 0);
      coordinateEntry.sync({
        visible: currentScope === "detailed",
        enabled: available && coordinateTypesAvailable && Boolean(sketch.canEnterCoordinates),
        valid: available && coordinateTypesAvailable && currentScope === "detailed",
        locked: true,
      });
      get("save").disabled =
        !available || interacting || !hasDraft || Boolean(validation || sketch.message);
      const modified =
        base?.context.fields.flatMap((entry, i) =>
          entry.comparison === "modified" ? [GEOMETRY_LABELS[i]] : []
        ) ?? [];
      const stagedIndices = currentIndices.filter(
        (index) => state.operations[GEOMETRY_FIELDS[index]]
      );
      const visibleGroups =
        (original && state.original?.originalGroups) ||
        (base && editorWorkingGroups(base, displayOperations));
      for (const i of [0, 1, 2, 3]) {
        get(`legend${i}`).hidden =
          !visibleGroups ||
          !editorGroupHasGeometry(visibleGroups[i], i) ||
          (!original && !get("visible").checked && !editorScopeGroups(currentScope).includes(i));
      }
      const status = [
        state.pendingKind === "geometry" && state.pending
          ? "Saving geometry…"
          : state.geometryMessage,
        state.geometryReadError,
        state.originalError,
        error,
        sketch.message,
        sketch.toolError,
        validation,
        state.review &&
          state.geometry &&
          state.freshGeometry &&
          stagedIndices.length &&
          `Previously edited: ${stagedIndices
            .map(
              (index) =>
                `${GEOMETRY_LABELS[index]}: ${geometrySummaryLabel(state.geometry.context.fields[index].current)}`
            )
            .join("; ")}.`,
        original &&
          (state.originalLoading
            ? "Loading Original…"
            : state.original?.originalGroups
              ? "Original · Read only"
              : "Original coordinates unavailable."),
        base?.context.readOnlyReason && `Geometry is read-only (${base.context.readOnlyReason}).`,
        modified.length && `Modified: ${modified.join(", ")}.`,
        base?.context.modifiedFields === null && "Some comparisons are unavailable.",
        ...stagedIndices.map((index) => {
          const { mode } = state.operations[GEOMETRY_FIELDS[index]];
          const operation = {
            replace: "replace",
            clear: "clear",
            restoreOriginal: "restore original",
            calculate: "calculate AOI",
          }[mode];
          return `Staged for ${GEOMETRY_LABELS[index]}: ${operation}.`;
        }),
        hasDraft && "Unsaved geometry changes.",
        state.geometryReapplyBlocked &&
          "The stored geometry or its permissions changed. Discard the affected draft and rebuild it.",
      ]
        .filter(Boolean)
        .join(" ");
      if (get("status").textContent !== status) get("status").textContent = status;
      onInteraction(interacting);
    } finally {
      updates = false;
    }
  }

  listen(get("scope"), "change", () => {
    get("actions").open = false;
    refresh();
  });
  for (const control of ["visible", "review"]) listen(get(control), "change", () => refresh());
  listen(get("calculate"), "click", () => apply({ aoi: { mode: "calculate" } }));
  for (const { id, index, mode, review } of ACTIONS) {
    const button = get(id);
    listen(button, "click", () => {
      if (button.hidden || button.disabled) return;
      const field = GEOMETRY_FIELDS[index];
      if (review) getEditor().discardGeometryDraft(field);
      else apply({ [field]: mode && { mode } });
      closeActions();
    });
  }
  listen(get("fit"), "click", () => void map?.fit());
  listen(get("undo"), "click", () => replay("undo", "redo"));
  listen(get("redo"), "click", () => replay("redo", "undo"));
  listen(get("save"), "click", () => void getEditor().saveGeometry());
  listen(get("original"), "click", () =>
    state.originalOpen ? getEditor().closeOriginal() : void getEditor().openOriginal()
  );
  listen(get("retry"), "click", () => void getEditor().openOriginal({ retry: true }));

  return {
    element: panel,
    open() {
      get("scope").value = "aoi";
      get("actions").open = false;
      get("visible").checked = true;
      if (!createMap) return;
      try {
        map = createMap({
          container: get("map"),
          sketchHost: get("sketch"),
          onState(value) {
            sketch = value;
            refresh(false);
          },
          onDraft: apply,
          onError(value) {
            error = value;
            refresh(false);
          },
        });
      } catch {
        error = "The Editor map could not start.";
      }
    },
    render(value) {
      if (value.review && !state?.review) get("review").value = "latest";
      const baseChanged =
        state?.geometry &&
        value.geometry &&
        state.geometry !== value.geometry &&
        !sameGeometryValue(state.geometry.groups, value.geometry.groups);
      const saveFinished =
        state?.pendingKind === "geometry" &&
        state.pending &&
        state.geometry !== value.geometry &&
        !Object.keys(value.operations).length;
      if (baseChanged || saveFinished) commandHistory.clear();
      state = value;
      refresh();
    },
    busy: () => Boolean(sketch.drawing || coordinateEntry.isOpen()),
    unresolved: () => Boolean(sketch.drawing || coordinateEntry.isOpen() || sketch.message),
    escape() {
      if (coordinateEntry.isOpen()) {
        coordinateEntry.close();
        return true;
      }
      if (map?.cancelActive()) return true;
      if (get("actions").open) {
        closeActions();
        return true;
      }
      return false;
    },
    close() {
      state = null;
      coordinateEntry.close({ focus: false });
      map?.destroy();
      map = null;
      sketch = {};
      error = "";
      lastValidation = null;
      commandHistory.clear();
    },
    destroy() {
      this.close();
      abort.abort();
    },
  };
}
