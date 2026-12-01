const TOOLS = {
  aoi: ["rectangle", "polygon", "circle"],
  detailed: ["point", "polyline", "polygon", "rectangle", "circle"],
};

const DEFAULT_MODE = "detailed";

function newDraft() {
  return { accepted: new Map(), result: null };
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
    toolbarKind: "floating",
    relativePosition: "bottom-left",
    layout: "horizontal",
    visualScale: "s",
    label: "Edit detailed geometry",
  });

  const events = new AbortController();
  let editing = false;
  let cancelling = false;
  let pointArmed = false;
  let creation;
  const seenCreations = new WeakSet();
  let updateGraphic;
  let mode = DEFAULT_MODE;
  const drafts = { aoi: newDraft(), detailed: newDraft() };

  function busy() {
    return (
      Boolean(creation) ||
      pointArmed ||
      Boolean(updateGraphic) ||
      cancelling ||
      Boolean(component.activeTool) ||
      Boolean(component.geometrySimplificationInProgress)
    );
  }

  function publish(message) {
    const { accepted, result } = drafts[mode];
    const counts = { point: 0, polyline: 0, polygon: 0 };
    if (mode === "detailed") {
      for (const { prepared } of accepted.values()) counts[prepared.type]++;
    }
    onState({
      mode,
      drawing: busy(),
      aoi: mode === "aoi" ? result : (result?.aoi ?? null),
      detailedGeometry: mode === "detailed" ? result : null,
      hasDraft: Object.values(drafts).some(({ accepted }) => accepted.size > 0),
      count: accepted.size,
      inactiveCount: drafts[mode === "detailed" ? "aoi" : "detailed"].accepted.size,
      counts,
      message,
    });
  }

  function syncControls() {
    component.hidden = !editing;
    component.inert = !editing || cancelling;
    component.updateOnGraphicClickDisabled = !editing || cancelling;
  }

  function restore() {
    const { accepted } = drafts[mode];
    // Keep the native graphic identities so selection and hit testing remain SDK-owned.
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

  function commit(change) {
    const draft = drafts[mode];
    const next = new Map(draft.accepted);
    let message;
    try {
      change(next);
      const adapter = mode === "aoi" ? geometry : detailedGeometry;
      draft.result = adapter.combine([...next.values()].map(({ prepared }) => prepared));
      draft.accepted = next;
    } catch (error) {
      restore();
      const previous = mode === "aoi" ? "AOI" : "detailed geometry";
      message = `${error.message} The previous ${previous} was kept.`;
    }
    publish(message);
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
        if (!editing || cancelling) {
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
      if (
        editing &&
        (detail?.name === "activeTool" || detail?.name === "geometrySimplificationInProgress")
      ) {
        if (detail.name === "activeTool" && !cancelling && component.activeTool) {
          pointArmed = mode === "detailed" && component.activeTool === "point";
        }
        publish();
      }
    },
    { signal: events.signal }
  );
  function discardUnaccepted(graphic) {
    if (graphic && !drafts[mode].accepted.has(graphic) && layer.graphics.includes(graphic)) {
      layer.remove(graphic);
    }
  }

  listen("arcgisCreate", ({ state, graphic, tool }) => {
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
    if (state === "active") return;

    const ownsCreation = creation?.tool === tool && creation.graphic === graphic;
    const nativeIdle =
      !component.activeTool &&
      !component.geometrySimplificationInProgress &&
      component.state === "ready";
    const cancelledWithoutGraphic =
      state === "cancel" && !graphic && creation?.tool === tool && nativeIdle;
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
        (state === "cancel" && !graphic && nativeIdle));
    if (!ownsCreation && !cancelledWithoutGraphic && !ownsPoint) {
      if (graphic) seenCreations.add(graphic);
      discardUnaccepted(graphic);
      return;
    }
    if (ownsPoint) pointArmed = false;
    else creation = undefined;
    if (graphic) seenCreations.add(graphic);
    if (state === "cancel" || !graphic?.geometry) {
      discardUnaccepted(graphic);
      publish();
      return;
    }
    commit((next) => {
      save(graphic, next);
      if (!layer.graphics.includes(graphic)) layer.add(graphic);
    });
  });
  listen("arcgisUpdate", ({ state, graphics, aborted }) => {
    // Sketch editing is single-selection. Ignore updates originating in the other draft.
    const [graphic] = graphics;
    const { accepted } = drafts[mode];
    if (!accepted.has(graphic)) return;
    if (state !== "complete") {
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
    commit((next) => save(graphic, next));
  });
  listen("arcgisDelete", ({ graphics }) => {
    if (!graphics.some((graphic) => drafts[mode].accepted.has(graphic))) return;
    if (
      creation ||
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

  syncControls();
  host.append(component);
  return {
    ready: component.componentOnReady(),
    setEditing(value) {
      if (editing === value) return;
      editing = value;
      if (!editing) {
        cancel();
        pointArmed = false;
        creation = undefined;
      }
      syncControls();
    },
    setMode(value) {
      if (busy() || !editing || mode === value) return false;
      pointArmed = false;
      mode = value;
      component.availableCreateTools = [...TOOLS[mode]];
      component.label = mode === "aoi" ? "Edit AOI areas" : "Edit detailed geometry";
      restore();
      publish();
      return true;
    },
    getAreas: () => [...drafts[mode].accepted.values()].map(({ original }) => original),
    clear({ all = false } = {}) {
      cancel();
      pointArmed = false;
      creation = undefined;
      updateGraphic = undefined;
      if (all) {
        drafts.aoi = newDraft();
        drafts.detailed = newDraft();
        mode = DEFAULT_MODE;
        component.availableCreateTools = [...TOOLS[DEFAULT_MODE]];
        component.label = "Edit detailed geometry";
      } else drafts[mode] = newDraft();
      layer.removeAll();
      publish();
    },
    async destroy() {
      events.abort();
      component.remove();
      await component.destroy();
    },
  };
}
