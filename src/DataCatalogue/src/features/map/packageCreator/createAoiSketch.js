const TOOLS = {
  aoi: ["rectangle", "polygon", "circle"],
  detailed: ["point", "polyline", "polygon", "rectangle", "circle"],
};

const DRAG_TOOLS = new Set(["rectangle", "circle"]);
const UNFINISHED_DRAWING = "Sketch could not finish this drawing.";
const DEFAULT_MODE = "aoi";
const HISTORY_LIMIT = 25;
const UPDATE_PROGRESS_EVENTS = new Set(["move", "reshape", "rotate", "scale"]);
const LABELS = { aoi: "Edit simplified AOI", detailed: "Edit detailed geometry" };

function newDraft() {
  return { accepted: new Map(), result: null, error: null, undo: [], redo: [] };
}

export function createAoiSketch({
  component,
  host,
  view,
  layer,
  symbol,
  pointSymbol,
  polylineSymbol,
  geometry,
  detailedGeometry,
  onState,
  onInactiveGeometry,
}) {
  Object.assign(component, {
    view,
    layer,
    autoDestroyDisabled: true,
    defaultGraphicsLayerDisabled: true,
    availableCreateTools: [...TOOLS[DEFAULT_MODE]],
    creationMode: "single",
    defaultUpdateOptions: { tool: "reshape", multipleSelectionEnabled: false },
    polygonSymbol: symbol,
    pointSymbol,
    polylineSymbol,
    hideSelectionToolsLassoSelection: true,
    hideSelectionToolsRectangleSelection: true,
    hideDuplicateButton: true,
    hideSettingsMenu: true,
    hideUndoRedoMenu: true,
    // The Creator already positions the toolbar. Dock it to the explicit host width.
    toolbarKind: "docked",
    relativePosition: "bottom-left",
    layout: "horizontal",
    visualScale: "s",
    label: LABELS[DEFAULT_MODE],
  });

  const events = new AbortController();
  let editing = false;
  let cancelling = false;
  let pointArmed = false;
  let creation;
  let drag;
  let settlement;
  let historyVersion = 0;
  let nativeAvailability;
  let nativeCommand;
  let coordinateOwner;
  let coordinateCommitted = false;
  const seenCreations = new WeakSet();
  let updateGraphic;
  let mode = DEFAULT_MODE;
  let showInactive = true;
  const drafts = { aoi: newDraft(), detailed: newDraft() };

  function busy() {
    return (
      Boolean(creation) ||
      Boolean(drag) ||
      pointArmed ||
      Boolean(updateGraphic) ||
      cancelling ||
      Boolean(component.activeTool) ||
      Boolean(component.geometrySimplificationInProgress)
    );
  }

  function inactiveDraft() {
    return drafts[mode === "aoi" ? "detailed" : "aoi"];
  }

  function areas(draft) {
    return [...draft.accepted.values()].map(({ original }) => original);
  }

  function renderInactive() {
    onInactiveGeometry(showInactive ? areas(inactiveDraft()) : []);
  }

  function nativeHistoryOwner() {
    const tool = component.activeTool;
    if (
      !editing ||
      coordinateOwner ||
      cancelling ||
      events.signal.aborted ||
      !tool ||
      component.state !== "active" ||
      component.geometrySimplificationInProgress
    ) {
      return null;
    }
    if (updateGraphic && !TOOLS[mode].includes(tool) && !tool.endsWith("-selection")) {
      return updateGraphic;
    }
    if (creation?.tool === tool) return creation;
    if (
      drag?.tool === tool &&
      !drag.dearmed &&
      !drag.completion &&
      !drag.rejected &&
      !drag.unverified
    ) {
      return drag.graphic || component.createGraphic ? drag : null;
    }
    return tool === "point" && pointArmed ? (component.createGraphic ?? null) : null;
  }

  function publish() {
    const version = ++historyVersion;
    const owner = nativeHistoryOwner();
    if (nativeCommand && nativeCommand.owner !== owner) nativeCommand = undefined;
    nativeAvailability = undefined;
    publishState();
    if (!owner || nativeCommand || version !== historyVersion) return;
    void readNativeHistory(owner, version);
  }

  async function readNativeHistory(owner, version) {
    // Let Sketch finish dispatching its event before reading the native stack.
    await Promise.resolve();
    if (version !== historyVersion || owner !== nativeHistoryOwner()) return;
    try {
      const [undo, redo] = await Promise.all([component.canUndo(), component.canRedo()]);
      if (version !== historyVersion || owner !== nativeHistoryOwner()) return;
      nativeAvailability = { owner, undo, redo };
      publishState();
    } catch {
      // Keep the actions disabled when Sketch cannot confirm availability.
    }
  }

  function publishState() {
    const { aoi, detailed } = drafts;
    const active = drafts[mode];
    const drawing = busy();
    const owner = nativeHistoryOwner();
    const draftHistory = editing && !coordinateOwner && !drawing && nativeIdle();
    const confirmedAvailability =
      owner && nativeAvailability?.owner === owner ? nativeAvailability : undefined;
    const counts = { point: 0, polyline: 0, polygon: 0 };
    for (const { prepared } of detailed.accepted.values()) counts[prepared.type]++;
    onState({
      mode,
      drawing,
      coordinateEntryOpen: Boolean(coordinateOwner),
      canEnterCoordinates: coordinateEntryAvailable(),
      nativeHistory: Boolean(owner),
      canUndo: draftHistory ? active.undo.length > 0 : confirmedAvailability?.undo === true,
      canRedo: draftHistory ? active.redo.length > 0 : confirmedAvailability?.redo === true,
      aoi: aoi.result,
      detailedGeometry: detailed.result,
      detailError: detailed.error,
      activeError: active.error,
      hasDraft: [aoi, detailed].some(
        ({ accepted, error, undo, redo }) => accepted.size || error || undo.length || redo.length
      ),
      aoiCount: aoi.accepted.size,
      counts,
      activeCount: active.accepted.size,
      visibleCount: active.accepted.size + (showInactive ? inactiveDraft().accepted.size : 0),
      showInactive,
      message:
        active.error &&
        [
          active.error,
          active.accepted.size ? "The previous geometry was kept." : "",
          "Draw again, edit the draft or clear it.",
        ]
          .filter(Boolean)
          .join(" "),
    });
  }

  function syncControls() {
    component.hidden = !editing;
    component.inert = !editing || cancelling || Boolean(coordinateOwner);
    component.updateOnGraphicClickDisabled = component.inert;
  }

  function restore({ freshGraphics = false } = {}) {
    const draft = drafts[mode];
    if (freshGraphics) {
      // Retire identities from the previous layer visit or history state.
      draft.accepted = new Map(
        [...draft.accepted].map(([graphic, snapshot]) => [graphic.clone(), snapshot])
      );
    }
    const { accepted } = draft;
    // Rollback within one operation keeps Sketch's editing identities.
    for (const graphic of layer.graphics.toArray()) {
      if (!accepted.has(graphic)) layer.remove(graphic);
    }
    for (const [graphic, snapshot] of accepted) {
      graphic.geometry = snapshot.original.clone();
      if (!layer.graphics.includes(graphic)) layer.add(graphic);
    }
  }

  function cancel() {
    if (cancelling || !busy()) return;
    cancelling = true;
    nativeAvailability = undefined;
    ++historyVersion;
    clearTimeout(settlement);
    if (component.createGraphic) seenCreations.add(component.createGraphic);
    forgetDrag();
    syncControls();
    void Promise.resolve()
      .then(() => {
        if (!events.signal.aborted) return component.cancel();
      })
      .catch(() => {})
      .finally(() => {
        if (events.signal.aborted) return;
        pointArmed = false;
        creation = undefined;
        updateGraphic = undefined;
        restore();
        cancelling = false;
        syncControls();
        publish();
      });
  }

  function snapshot({ accepted, result }) {
    // Committed maps and geometry snapshots are replaced on edit. Sketch
    // mutates only the separate live graphic geometries.
    return { accepted, result };
  }

  function recordChange(draft) {
    draft.undo.push(snapshot(draft));
    if (draft.undo.length > HISTORY_LIMIT) draft.undo.shift();
    draft.redo.length = 0;
  }

  function replay(from, to) {
    if (!editing || coordinateOwner || busy() || events.signal.aborted) return false;
    const draft = drafts[mode];
    const previous = draft[from].pop();
    if (!previous) return false;
    draft[to].push(snapshot(draft));
    draft.accepted = previous.accepted;
    draft.result = previous.result;
    draft.error = null;
    restore({ freshGraphics: true });
    publish();
    return true;
  }

  async function runHistory(action, opposite) {
    if (!editing || coordinateOwner || events.signal.aborted) return false;
    const owner = nativeHistoryOwner();
    if (!owner) {
      return nativeIdle() && replay(action, opposite);
    }
    if (nativeCommand || nativeAvailability?.owner !== owner || !nativeAvailability[action]) {
      return false;
    }
    const command = { owner };
    nativeCommand = command;
    publish();
    try {
      if (nativeCommand !== command || owner !== nativeHistoryOwner()) return false;
      await component[action]();
      return true;
    } catch {
      return false;
    } finally {
      if (nativeCommand === command) {
        nativeCommand = undefined;
        if (owner === nativeHistoryOwner()) publish();
      }
    }
  }

  function commit(change) {
    const draft = drafts[mode];
    const next = new Map(draft.accepted);
    try {
      change(next);
      const adapter = mode === "aoi" ? geometry : detailedGeometry;
      const result = adapter.combine([...next.values()].map(({ prepared }) => prepared));
      recordChange(draft);
      draft.result = result;
      draft.accepted = next;
      draft.error = null;
    } catch (error) {
      rejectDrawing(error.message);
      return;
    }
    publish();
  }

  function coordinateEntryAvailable() {
    return (
      editing &&
      mode === "detailed" &&
      !coordinateOwner &&
      !busy() &&
      !nativeCommand &&
      nativeIdle() &&
      !events.signal.aborted
    );
  }

  function assertCoordinateOwner(owner) {
    if (
      !owner ||
      owner !== coordinateOwner ||
      coordinateCommitted ||
      !editing ||
      mode !== "detailed" ||
      busy() ||
      nativeCommand ||
      !nativeIdle() ||
      events.signal.aborted
    ) {
      throw new Error("Coordinate entry is no longer available. Close the editor and try again.");
    }
  }

  function coordinateChange(owner, graphics, append) {
    const draft = drafts.detailed;
    try {
      assertCoordinateOwner(owner);
      if (!graphics.length) throw new Error("Enter at least one valid position.");
      const next = new Map(draft.accepted);
      for (const graphic of graphics) {
        if (next.has(graphic) || layer.graphics.includes(graphic)) {
          throw new Error("Coordinate entry requires fresh draft graphics.");
        }
        save(graphic, next);
      }
      const result = detailedGeometry.combine([...next.values()].map(({ prepared }) => prepared));
      detailedGeometry.validateDisplay(result, drafts.aoi.result);
      if (!append) return { ok: true };
      // Validation is complete before publishing any graphics or history. Keep
      // the previous accepted state and redo stack if layer insertion fails.
      assertCoordinateOwner(owner);
      try {
        for (const graphic of graphics) {
          seenCreations.add(graphic);
          layer.add(graphic);
        }
        if (graphics.some((graphic) => !layer.graphics.includes(graphic))) {
          throw new Error("The coordinate batch could not be added to the editable layer.");
        }
        assertCoordinateOwner(owner);
      } catch (error) {
        restore();
        throw error;
      }
      recordChange(draft);
      draft.accepted = next;
      draft.result = result;
      draft.error = null;
      coordinateCommitted = true;
    } catch (error) {
      return { ok: false, message: error.message };
    }
    publish();
    return { ok: true };
  }

  function rejectDrawing(message) {
    restore();
    drafts[mode].error = message;
    publish();
  }

  function save(graphic, next) {
    const original = graphic.geometry.clone();
    const adapter = mode === "aoi" ? geometry : detailedGeometry;
    // Updating an existing Map key leaves its insertion order intact.
    next.set(graphic, { original, prepared: adapter.prepare(original) });
  }

  function listen(name, callback) {
    component.addEventListener(
      name,
      ({ detail }) => {
        if (!editing || cancelling || coordinateOwner) {
          if (name === "arcgisCreate" && detail.graphic) seenCreations.add(detail.graphic);
          // Late SDK events must not change the accepted draft or its displayed areas.
          restore();
          return;
        }
        callback(detail);
      },
      { signal: events.signal }
    );
  }

  component.addEventListener(
    "arcgisPropertyChange",
    ({ detail }) => {
      if (!editing || cancelling || coordinateOwner) return;
      if (!["activeTool", "geometrySimplificationInProgress", "state"].includes(detail?.name))
        return;
      if (detail.name === "activeTool") {
        const tool = component.activeTool;
        if (tool) {
          pointArmed = mode === "detailed" && tool === "point";
          if (drag?.tool !== tool || drag.dearmed) forgetDrag();
          if (DRAG_TOOLS.has(tool) && TOOLS[mode].includes(tool)) drag ??= { tool, mode };
        } else if (drag) {
          drag.dearmed = true;
        }
      }
      if (nativeIdle() && (drag || creation || pointArmed)) scheduleSettlement();
      publish();
    },
    { signal: events.signal }
  );
  function discardUnaccepted(graphic) {
    if (graphic && !drafts[mode].accepted.has(graphic) && layer.graphics.includes(graphic)) {
      layer.remove(graphic);
    }
  }

  function nativeIdle() {
    return (
      !component.activeTool &&
      !component.geometrySimplificationInProgress &&
      component.state === "ready"
    );
  }

  function retireGraphic(graphic) {
    if (!graphic) return;
    seenCreations.add(graphic);
    discardUnaccepted(graphic);
  }

  function forgetDrag(keep) {
    if (!drag) return;
    const { graphic, completion } = drag;
    drag = undefined;
    if (graphic !== keep) retireGraphic(graphic);
    if (completion !== keep) retireGraphic(completion);
  }

  function completeDrawing(graphic) {
    if (graphic) seenCreations.add(graphic);
    if (!graphic?.geometry) {
      rejectDrawing(UNFINISHED_DRAWING);
      return;
    }
    commit((next) => {
      save(graphic, next);
      if (!layer.graphics.includes(graphic)) layer.add(graphic);
    });
  }

  function scheduleSettlement() {
    clearTimeout(settlement);
    const operation = drag;
    const started = creation;
    const point = pointArmed;
    // Sketch can report ready before its terminal event. Give both notifications
    // a turn, and only settle the operation that was current when this was queued.
    settlement = setTimeout(() => {
      if (!editing || cancelling || coordinateOwner || events.signal.aborted) return;
      if (operation && operation === drag) {
        const { completion, graphic, rejected } = operation;
        if (!nativeIdle()) {
          if (component.activeTool && !component.geometrySimplificationInProgress) {
            if (completion || rejected) operation.unverified = true;
            retireGraphic(completion);
            operation.completion = undefined;
            operation.rejected = false;
          }
          return;
        }
        const accepted = drafts[mode].accepted;
        const ownsLayerResult =
          completion &&
          layer.graphics.includes(completion) &&
          layer.graphics
            .toArray()
            .every((item) => item === completion || item === graphic || accepted.has(item));
        forgetDrag(ownsLayerResult ? completion : undefined);
        if (ownsLayerResult) completeDrawing(completion);
        else if (completion || graphic || rejected || operation.unverified)
          rejectDrawing(UNFINISHED_DRAWING);
        else publish();
      } else if (nativeIdle() && started && started === creation) {
        retireGraphic(creation.graphic);
        creation = undefined;
        rejectDrawing(UNFINISHED_DRAWING);
      } else if (nativeIdle() && point && pointArmed && !creation && !drag) {
        pointArmed = false;
        publish();
      }
    }, 0);
  }

  function handleDrag({ state, graphic, tool, toolEventInfo }) {
    const currentGraphic = component.createGraphic;
    const isCurrent = graphic && graphic === currentGraphic && component.activeTool === tool;
    if (
      !drag &&
      !creation &&
      !updateGraphic &&
      component.activeTool === tool &&
      TOOLS[mode].includes(tool) &&
      (state === "start" || isCurrent)
    ) {
      drag = { tool, mode };
    }
    if (!drag || drag.tool !== tool || drag.mode !== mode) {
      retireGraphic(graphic);
      return;
    }
    const tracked = graphic && graphic === drag.graphic;
    if (graphic && !tracked && seenCreations.has(graphic)) {
      discardUnaccepted(graphic);
      return;
    }
    if (state === "start" || state === "active") {
      if (
        !graphic ||
        component.activeTool !== tool ||
        ((state === "active" || drag.graphic) && !tracked && !isCurrent)
      ) {
        return;
      }
      if (tracked && !drag.completion && !drag.rejected) {
        if (toolEventInfo?.type !== "cursor-update") publish();
        return;
      }
      if (!tracked) {
        retireGraphic(drag.graphic);
        drag.graphic = graphic;
        seenCreations.add(graphic);
      }
      if (drag.completion !== graphic) retireGraphic(drag.completion);
      drag.completion = undefined;
      drag.rejected = false;
      publish();
      return;
    }
    if (state === "cancel") {
      if (tracked || isCurrent || nativeIdle()) {
        forgetDrag();
        retireGraphic(graphic);
        publish();
      } else retireGraphic(graphic);
      return;
    }
    if (state !== "complete") return;
    if (tracked || isCurrent) {
      forgetDrag(graphic);
      completeDrawing(graphic);
      return;
    }
    // A replacement or completion-only graphic must be new to the controller
    // and be Sketch's layer result when this same arm settles. An event carrying
    // only the tool name cannot finish an active draw.
    if (drag.rejected || (drag.completion && drag.completion !== graphic)) {
      retireGraphic(drag.completion);
      retireGraphic(graphic);
      drag.completion = undefined;
      drag.rejected = true;
    } else {
      drag.completion = graphic;
      drag.rejected = !graphic;
    }
    scheduleSettlement();
    publish();
  }

  listen("arcgisCreate", (event) => {
    const { state, graphic, tool } = event;
    if (DRAG_TOOLS.has(tool)) {
      handleDrag(event);
      return;
    }
    if (state === "start") {
      // The native tool can be reused. Only its new start graphic owns a multipart operation.
      if (
        graphic &&
        !creation &&
        !updateGraphic &&
        !seenCreations.has(graphic) &&
        tool !== "point" &&
        tool === component.activeTool &&
        TOOLS[mode].includes(tool)
      ) {
        seenCreations.add(graphic);
        creation = { tool, graphic };
        publish();
      }
      return;
    }
    if (state === "active") {
      if (
        creation?.graphic === graphic &&
        creation?.tool === tool &&
        event.toolEventInfo?.type !== "cursor-update"
      )
        publish();
      return;
    }

    const ownsCreation = creation?.tool === tool && creation.graphic === graphic;
    const cancelledWithoutGraphic =
      state === "cancel" && !graphic && creation?.tool === tool && nativeIdle();
    // Point has no start/active event. Accept its one completion from a fresh arm,
    // without admitting a replay of a graphic already seen by this controller.
    const ownsPoint =
      tool === "point" &&
      pointArmed &&
      !creation &&
      !updateGraphic &&
      ((state === "complete" &&
        graphic?.geometry?.type === "point" &&
        !seenCreations.has(graphic)) ||
        (state === "cancel" && !graphic && nativeIdle()));
    if (!ownsCreation && !cancelledWithoutGraphic && !ownsPoint) {
      if (graphic) seenCreations.add(graphic);
      discardUnaccepted(graphic);
      return;
    }
    if (ownsPoint) pointArmed = false;
    else creation = undefined;
    if (state === "cancel") {
      retireGraphic(graphic);
      publish();
    } else {
      completeDrawing(graphic);
    }
  });
  listen("arcgisUpdate", ({ state, graphics, aborted, toolEventInfo }) => {
    // Sketch editing is single-selection. Ignore updates originating in the other draft.
    const [graphic] = graphics;
    const { accepted } = drafts[mode];
    if (!accepted.has(graphic)) return;
    if (state !== "complete") {
      if (
        state === "active" &&
        updateGraphic === graphic &&
        !UPDATE_PROGRESS_EVENTS.has(toolEventInfo?.type)
      )
        publish();
      if (state !== "start" || updateGraphic) return;
      updateGraphic = graphic;
      publish();
      return;
    }
    const current = updateGraphic === graphic;
    if (current) updateGraphic = undefined;
    if (!current || aborted) {
      graphic.geometry = accepted.get(graphic).original.clone();
      if (current) publish();
      return;
    }
    // A native select and deselect can complete without changing geometry.
    const original = accepted.get(graphic).original;
    if (JSON.stringify(graphic.geometry?.toJSON()) === JSON.stringify(original.toJSON())) {
      publish();
      return;
    }
    commit((next) => save(graphic, next));
  });
  listen("arcgisDelete", ({ graphics }) => {
    if (!graphics.some((graphic) => drafts[mode].accepted.has(graphic))) return;
    if (
      creation ||
      drag ||
      pointArmed ||
      TOOLS[mode].includes(component.activeTool) ||
      (updateGraphic && !graphics.includes(updateGraphic))
    ) {
      for (const graphic of graphics) {
        if (drafts[mode].accepted.has(graphic) && !layer.graphics.includes(graphic)) {
          layer.add(graphic);
        }
      }
      return;
    }
    updateGraphic = undefined;
    commit((next) => {
      for (const graphic of graphics) {
        next.delete(graphic);
        if (layer.graphics.includes(graphic)) layer.remove(graphic);
      }
    });
  });

  for (const name of ["arcgisUndo", "arcgisRedo"]) {
    component.addEventListener(
      name,
      () => {
        if (nativeHistoryOwner()) publish();
      },
      { signal: events.signal }
    );
  }

  syncControls();
  host.append(component);
  return {
    ready: component.componentOnReady(),
    setEditing(value) {
      if (editing === value) return;
      editing = value;
      if (!editing) {
        coordinateOwner = undefined;
        cancel();
        pointArmed = false;
        creation = undefined;
      }
      syncControls();
      publish();
    },
    setMode(value) {
      if (coordinateOwner || busy() || !editing || mode === value) return false;
      pointArmed = false;
      mode = value;
      component.availableCreateTools = [...TOOLS[mode]];
      component.label = LABELS[mode];
      restore({ freshGraphics: true });
      renderInactive();
      publish();
      return true;
    },
    setInactiveVisible(value) {
      if (coordinateOwner || value === showInactive) return;
      showInactive = value;
      renderInactive();
      publish();
    },
    getAreas() {
      const active = areas(drafts[mode]);
      return showInactive ? active.concat(areas(inactiveDraft())) : active;
    },
    beginCoordinateEntry(owner) {
      if (!owner || !coordinateEntryAvailable()) return false;
      coordinateOwner = owner;
      coordinateCommitted = false;
      syncControls();
      publish();
      return true;
    },
    endCoordinateEntry(owner) {
      if (!owner || coordinateOwner !== owner) return;
      coordinateOwner = undefined;
      syncControls();
      publish();
    },
    validateCoordinateBatch: (owner, graphics) => coordinateChange(owner, graphics, false),
    addCoordinateBatch: (owner, graphics) => coordinateChange(owner, graphics, true),
    undo: () => runHistory("undo", "redo"),
    redo: () => runHistory("redo", "undo"),
    clear({ all = false } = {}) {
      if (all) {
        coordinateOwner = undefined;
        cancel();
        pointArmed = false;
        creation = undefined;
        updateGraphic = undefined;
        drafts.aoi = newDraft();
        drafts.detailed = newDraft();
        mode = DEFAULT_MODE;
        component.availableCreateTools = [...TOOLS[DEFAULT_MODE]];
        component.label = LABELS[DEFAULT_MODE];
        showInactive = true;
      } else {
        if (!editing || coordinateOwner || busy() || events.signal.aborted) return;
        const draft = drafts[mode];
        if (draft.accepted.size) {
          recordChange(draft);
          draft.accepted = new Map();
          draft.result = null;
        }
        draft.error = null;
      }
      layer.removeAll();
      syncControls();
      renderInactive();
      publish();
    },
    async destroy() {
      events.abort();
      coordinateOwner = undefined;
      clearTimeout(settlement);
      component.remove();
      await component.destroy();
    },
  };
}
