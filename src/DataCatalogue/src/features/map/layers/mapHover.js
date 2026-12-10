import { AOI_FIELD } from "../../aoi/config/aoiFieldConfig.js";
import { JOB_LAYER_FIELD } from "./jobLayerFeatureData.js";
import { workspaceSelectionKey } from "../workspaces/pipelineVisibility.js";

// Match the accepted ProductCatalogue hover appearance and keep native selection separate.
export const WORKSPACE_HOVER_HIGHLIGHT = Object.freeze({
  name: "hover-highlight",
  color: "yellow",
  haloOpacity: 0.9,
  fillOpacity: 0.1,
  shadowColor: "black",
  shadowOpacity: 0.4,
  shadowDifference: 0.2,
});

const HOVER_TARGET_TYPE = Object.freeze({
  AOI: "aoi",
  JOB: "job",
});

export function createMapHoverController({ view, aoiLayer, jobLayers, workspace, watch } = {}) {
  const hoverLayerConfigs = createHoverLayerConfigs({ aoiLayer, jobLayers });
  const hoverLayers = workspace
    ? [workspace.layer]
    : hoverLayerConfigs.map((layerConfig) => layerConfig.layer);
  const hoverLayerConfigById = new Map(
    hoverLayerConfigs.map((layerConfig) => [layerConfig.layer.id, layerConfig])
  );
  const layerViews = new Map();
  const layerViewPromises = new Map();

  let pointerMoveHandle = null;
  let dragHandle = null;
  let immediateClickHandle = null;
  let mouseWheelHandle = null;
  let abortController = null;
  let hoverHandle = null;
  let activeHoverKey = "";
  let pointerEvent = null;
  let frameRequested = false;
  let hitTestInFlight = false;
  let hasQueuedPointerMove = false;
  let hoverRequestId = 0;
  let isDestroyed = false;
  let workspaceEnabled = workspace?.active !== false;
  let workspaceGraphic = null;
  let selectedWorkspaceKey = "";
  let watchLayerView;
  const workspaceHandles = [];

  function start() {
    if (!view || hoverLayers.length === 0) {
      return;
    }

    abortController = new AbortController();

    warmLayerViews();

    pointerMoveHandle = view.on("pointer-move", handlePointerMove);
    dragHandle = view.on("drag", clearHover);
    immediateClickHandle = view.on("immediate-click", handleImmediateClick);
    mouseWheelHandle = view.on("mouse-wheel", clearHover);

    if (workspace) {
      workspaceHandles.push(view.on("pointer-leave", clearHover));
      view.container?.addEventListener("pointerover", handleSurfaceTransition, {
        capture: true,
        signal: abortController.signal,
      });
      // Observe native selection without owning or replacing its highlight.
      workspaceHandles.push(
        watch(
          () => [
            view.popup,
            view.popup?.visible,
            view.popup?.selectedFeature ?? view.popup?.viewModel?.selectedFeature,
          ],
          ([, visible, feature]) => {
            selectedWorkspaceKey =
              visible && feature?.layer === workspace.layer ? getWorkspaceKey(feature) : "";
            clearHover();
          },
          { initial: true, sync: true }
        ),
        watch(() => [view.stationary, view.extent, workspace.layer.visible], clearHover, {
          sync: true,
        })
      );
    }

    view.container?.addEventListener("pointerleave", handlePointerExit, {
      signal: abortController.signal,
    });
    view.container?.addEventListener("pointerout", handlePointerExit, {
      signal: abortController.signal,
    });
    view.container?.addEventListener("mouseleave", handlePointerExit, {
      signal: abortController.signal,
    });

    window.addEventListener("blur", clearHover, {
      signal: abortController.signal,
    });
    document.addEventListener("visibilitychange", handleVisibilityChange, {
      signal: abortController.signal,
    });
  }

  function destroy() {
    isDestroyed = true;
    hoverRequestId += 1;
    pointerEvent = null;
    frameRequested = false;
    hitTestInFlight = false;
    hasQueuedPointerMove = false;

    pointerMoveHandle?.remove();
    dragHandle?.remove();
    immediateClickHandle?.remove();
    mouseWheelHandle?.remove();
    abortController?.abort();
    watchLayerView?.remove();
    for (const handle of workspaceHandles) handle.remove();

    pointerMoveHandle = null;
    dragHandle = null;
    immediateClickHandle = null;
    mouseWheelHandle = null;
    abortController = null;

    clearHoverHandle();
    layerViews.clear();
    layerViewPromises.clear();
  }

  function handlePointerMove(event) {
    if (workspace) {
      if (!canHoverWorkspace() || !isMapSurface(event.native)) {
        clearHover();
        return;
      }
      // Identical screen positions are one pointer intent.
      if (pointerEvent?.x === event.x && pointerEvent?.y === event.y) return;
    }
    pointerEvent = event;

    if (hitTestInFlight) {
      hasQueuedPointerMove = true;
      return;
    }

    requestHitTestFrame();
  }

  function requestHitTestFrame() {
    if (frameRequested) {
      return;
    }

    frameRequested = true;
    requestAnimationFrame(runHitTest);
  }

  async function runHitTest() {
    frameRequested = false;

    if (hitTestInFlight) {
      hasQueuedPointerMove = true;
      return;
    }

    if (isDestroyed || !pointerEvent || hoverLayers.length === 0) {
      return;
    }

    hitTestInFlight = true;

    let requestId = hoverRequestId;
    let hitTestEvent = pointerEvent;
    try {
      if (workspace) {
        const layerView = layerViews.get(workspace.layer) ?? (await warmLayerView(workspace.layer));
        if (isDestroyed || !pointerEvent || !layerView || !canHoverWorkspace(layerView)) return;

        // Sample again after layer readiness. Waiting for the SDK must not
        // discard all pointer movement that occurred during startup.
        requestId = hoverRequestId;
        hitTestEvent = pointerEvent;
        hasQueuedPointerMove = false;
      }
      const hitTestResult = await view.hitTest(hitTestEvent, {
        include: hoverLayers,
      });

      // Movement queues the next sample. Only lifecycle invalidation retires this result,
      // so hover can keep painting even when movement outpaces hit testing.
      if (isDestroyed || requestId !== hoverRequestId || !pointerEvent) return;

      if (workspace) applyWorkspaceHit(hitTestResult);
      else applyHitTestResult(hitTestResult);
    } catch {
      if (!isDestroyed && requestId === hoverRequestId) clearHoverHandle();
    } finally {
      hitTestInFlight = false;

      if (!isDestroyed && pointerEvent && hasQueuedPointerMove) {
        hasQueuedPointerMove = false;
        requestHitTestFrame();
      }
    }
  }

  function canHoverWorkspace(layerView = layerViews.get(workspace.layer)) {
    return (
      workspaceEnabled &&
      view.stationary !== false &&
      document.visibilityState === "visible" &&
      workspace.layer.visible !== false &&
      layerView?.visible !== false &&
      layerView?.visibleAtCurrentScale !== false &&
      layerView?.suspended !== true
    );
  }

  function applyWorkspaceHit(hit) {
    const layerView = layerViews.get(workspace.layer);
    if (!layerView || !canHoverWorkspace(layerView)) {
      clearHoverHandle();
      return;
    }
    for (const { graphic, layer } of hit?.results ?? []) {
      if (
        graphic?.layer !== workspace.layer ||
        (layer && layer !== workspace.layer) ||
        graphic.visible === false
      ) {
        continue;
      }

      const key = getWorkspaceKey(graphic);
      if (!key || !workspace.hasGraphic(key, graphic)) continue;

      if (key === selectedWorkspaceKey) {
        clearHoverHandle();
      } else if (key !== activeHoverKey || graphic !== workspaceGraphic) {
        clearHoverHandle();
        hoverHandle = layerView.highlight(graphic, { name: WORKSPACE_HOVER_HIGHLIGHT.name });
        activeHoverKey = key;
        workspaceGraphic = graphic;
      }
      return;
    }
    clearHoverHandle();
  }

  function applyHitTestResult(hitTestResult) {
    const hoverTarget = getHoverTarget(hitTestResult);

    if (!hoverTarget) {
      clearHoverHandle();
      return;
    }

    if (hoverTarget.key === activeHoverKey) {
      return;
    }

    const layerView = layerViews.get(hoverTarget.layer);

    if (!layerView) {
      warmLayerView(hoverTarget.layer);
      return;
    }

    clearHoverHandle();

    activeHoverKey = hoverTarget.key;
    hoverHandle = layerView.highlight(hoverTarget.graphic);
  }

  function getHoverTarget(hitTestResult) {
    const jobTarget = getFirstHoverTargetByType(hitTestResult, HOVER_TARGET_TYPE.JOB);

    if (jobTarget) {
      return jobTarget;
    }

    return getFirstHoverTargetByType(hitTestResult, HOVER_TARGET_TYPE.AOI);
  }

  function getFirstHoverTargetByType(hitTestResult, targetType) {
    const results = hitTestResult?.results ?? [];

    for (const result of results) {
      const graphic = result.graphic;

      if (!graphic) {
        continue;
      }

      const layer = result.layer ?? graphic.layer;
      const layerConfig = hoverLayerConfigById.get(layer?.id);

      if (!layerConfig || layerConfig.targetType !== targetType) {
        continue;
      }

      const key = createHoverKey({
        graphic,
        layer: layerConfig.layer,
        targetType: layerConfig.targetType,
      });

      if (!key) {
        continue;
      }

      return {
        key,
        graphic,
        layer: layerConfig.layer,
        targetType: layerConfig.targetType,
      };
    }

    return null;
  }

  function warmLayerViews() {
    for (const layer of hoverLayers) {
      warmLayerView(layer);
    }
  }

  function warmLayerView(layer) {
    if (!layer?.id || isDestroyed) return null;
    if (layerViews.has(layer)) return layerViews.get(layer);
    if (layerViewPromises.has(layer)) return layerViewPromises.get(layer);

    const layerViewPromise = Promise.resolve()
      .then(() => (isDestroyed ? null : view.whenLayerView(layer)))
      .then((layerView) => {
        if (!isDestroyed && layerView) {
          layerViews.set(layer, layerView);
          if (workspace) {
            watchLayerView = watch(
              () => [layerView.visible, layerView.visibleAtCurrentScale, layerView.suspended],
              clearHover,
              { sync: true }
            );
          }
        }

        return layerView;
      })
      .catch(() => null)
      .finally(() => layerViewPromises.delete(layer));

    layerViewPromises.set(layer, layerViewPromise);
    return layerViewPromise;
  }

  function handleImmediateClick() {
    if (workspace) {
      clearHover();
      return;
    }
    hoverRequestId += 1;
    pointerEvent = null;
    frameRequested = false;
    hasQueuedPointerMove = false;
  }

  function handlePointerExit(event) {
    const nextTarget = event.relatedTarget;

    if (nextTarget && view.container?.contains(nextTarget)) {
      return;
    }

    clearHover();
  }

  function handleSurfaceTransition(event) {
    if (!isMapSurface(event)) clearHover();
  }

  function handleVisibilityChange() {
    if (document.visibilityState !== "visible") {
      clearHover();
    }
  }

  function clearHover() {
    hoverRequestId += 1;
    pointerEvent = null;
    // A scheduled Workspace frame can pick up a fresh intent. Keep the
    // reservation so invalidation cannot accidentally queue a second frame.
    if (!workspace) frameRequested = false;
    hasQueuedPointerMove = false;
    clearHoverHandle();
  }

  function clearHoverHandle() {
    hoverHandle?.remove();
    hoverHandle = null;
    activeHoverKey = "";
    workspaceGraphic = null;
  }

  start();

  return {
    destroy,
    clearHover,
    setWorkspaceActive(active) {
      if (workspaceEnabled === active) return;
      workspaceEnabled = active;
      clearHover();
    },
  };
}

// Inspect the View's light-DOM surface, including its canvas descendants.
// The SDK can still deliver pointer-move events over widgets inside its container.
function isMapSurface(event) {
  const path = event?.composedPath?.();
  if (!path) return true;
  return (
    path.some((node) => node.matches?.(".esri-view-surface")) &&
    !path.some((node) =>
      node.matches?.(".esri-ui, .esri-popup, .dc-workspace-popup, calcite-popover")
    )
  );
}

function getWorkspaceKey(graphic) {
  const { pipelineId, workspaceId } = graphic?.attributes ?? {};
  if (
    typeof pipelineId !== "string" ||
    !pipelineId.trim() ||
    typeof workspaceId !== "string" ||
    !workspaceId.trim()
  ) {
    return "";
  }
  return workspaceSelectionKey({ pipelineId, workspaceId });
}

function createHoverLayerConfigs({ aoiLayer, jobLayers } = {}) {
  return [
    ...getJobHoverLayers(jobLayers).map((layer) => ({
      layer,
      targetType: HOVER_TARGET_TYPE.JOB,
    })),
    ...(aoiLayer
      ? [
          {
            layer: aoiLayer,
            targetType: HOVER_TARGET_TYPE.AOI,
          },
        ]
      : []),
  ];
}

function getJobHoverLayers(jobLayers) {
  return [
    jobLayers?.pointLayer,
    jobLayers?.polygonLayer,
    ...Object.values(jobLayers?.priorityPointLayers ?? {}),
  ].filter(Boolean);
}

function createHoverKey({ graphic, layer, targetType }) {
  const attributes = graphic?.attributes ?? {};

  if (targetType === HOVER_TARGET_TYPE.JOB) {
    return createTypedHoverKey({
      targetType,
      layer,
      id: attributes[JOB_LAYER_FIELD.JOB_ID],
    });
  }

  if (targetType === HOVER_TARGET_TYPE.AOI) {
    return createTypedHoverKey({
      targetType,
      layer,
      id:
        attributes[AOI_FIELD.GLOBAL_ID] ??
        attributes[AOI_FIELD.PRODUCT_ID] ??
        attributes[AOI_FIELD.OBJECT_ID],
    });
  }

  return "";
}

function createTypedHoverKey({ targetType, layer, id }) {
  const normalizedId = normalizeOptionalString(id);

  if (!normalizedId) {
    return "";
  }

  return `${targetType}:${layer.id}:${normalizedId}`;
}

function normalizeOptionalString(value) {
  if (value === null || value === undefined) {
    return "";
  }

  return String(value).trim();
}
