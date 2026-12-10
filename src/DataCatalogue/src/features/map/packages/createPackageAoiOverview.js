import { getJobStatusLabel } from "../../jobs/domain/jobStatus.js";
import { normalizePackageGeometry } from "../../../shared/api/packageGeometry.js";
import { sameGeometryValue } from "../../../shared/api/packageGeometryEditor.js";
import { loadPackageAois } from "./loadPackageAois.js";
import { createMapLabelLayers } from "../labels/createMapLabelLayers.js";

const LAYER_TITLE = "Assigned Package AOIs";

async function loadArcGisModules() {
  const [
    { default: GraphicsLayer },
    { default: Graphic },
    { default: Polygon },
    { default: FeatureLayer },
    { default: CustomContent },
  ] = await Promise.all([
    import("@arcgis/core/layers/GraphicsLayer.js"),
    import("@arcgis/core/Graphic.js"),
    import("@arcgis/core/geometry/Polygon.js"),
    import("@arcgis/core/layers/FeatureLayer.js"),
    import("@arcgis/core/popup/content/CustomContent.js"),
  ]);
  return { GraphicsLayer, Graphic, Polygon, FeatureLayer, CustomContent };
}

// The Pipeline union comes from Work Scope. A Workspace filter only narrows
// the already loaded graphics; it cannot turn an unassigned Package into an AOI.
export function createPackageAoiOverview({
  catalogue,
  loadSdk = loadArcGisModules,
  onError = () => {},
} = {}) {
  let alive = true;
  let active = true;
  let view = null;
  let layer = null;
  let labels = null;
  let allGraphics = [];
  let displayedGraphics = [];
  let receiptDerivedIds = new Set();
  let geometryKey = null;
  let lastError = null;
  let pipelineIds = [];
  let pipelineKey = "";
  let loadedPipelineKey = null;
  let visiblePackageIds = null;
  let qcContexts = null;
  let qcPopupContent = null;
  let generation = 0;
  let request = null;
  let pending = null;
  let needsRefresh = true;
  const confirmed = new Map();

  function abortPending() {
    generation++;
    request?.abort();
    request = null;
    pending = null;
  }

  function removeLayer() {
    closeUnavailableQcPopup({ removing: true });
    qcPopupContent = null;
    labels?.destroy();
    labels = null;
    if (view && layer) view.map?.remove?.(layer);
    layer?.destroy?.();
    layer = null;
    allGraphics = [];
    displayedGraphics = [];
    receiptDerivedIds.clear();
    geometryKey = null;
    loadedPipelineKey = null;
  }

  function closeUnavailableQcPopup({ removing = false } = {}) {
    const popup = view?.popup;
    const selected = popup?.selectedFeature ?? popup?.viewModel?.selectedFeature;
    if (!layer || selected?.layer !== layer) return;
    if (!removing && qcContexts?.has(selected.attributes?.overviewPackageId)) return;
    qcPopupContent = null;
    if (typeof view.closePopup === "function") view.closePopup();
    else popup.close?.();
  }

  function updateQcPopup() {
    if (!qcPopupContent) return;
    const { element, packageId } = qcPopupContent;
    const contexts = qcContexts?.get(packageId) ?? [];
    const key = JSON.stringify(
      contexts.map((job) => [
        job.pipelineName,
        job.workspaceName,
        job.status,
        job.jobStatus.qc.status,
      ])
    );
    if (key === qcPopupContent.key) return;
    qcPopupContent.key = key;
    element.replaceChildren(
      ...contexts.map((job) => {
        const row = document.createElement("li");
        const status = job.jobStatus.qc.status === "approved" ? "Approved" : "Pending QC";
        row.textContent = [
          job.pipelineName,
          job.workspaceName,
          getJobStatusLabel(job.status),
          status,
        ]
          .filter(Boolean)
          .join(" · ");
        return row;
      })
    );
  }

  function createQcPopupTemplate(CustomContent) {
    return {
      title: "Package QC",
      actions: [],
      overwriteActions: true,
      content: [
        new CustomContent({
          outFields: ["overviewPackageId", "shortId"],
          creator({ graphic }) {
            if (!alive) return null;
            const content = document.createElement("div");
            const name = document.createElement("strong");
            name.textContent = graphic.attributes.shortId;
            const list = document.createElement("ul");
            list.setAttribute("aria-label", "Quality control by Workstream and Workspace");
            qcPopupContent = { element: list, packageId: graphic.attributes.overviewPackageId };
            updateQcPopup();
            content.append(name, list);
            return content;
          },
        }),
      ],
    };
  }

  function publishGraphics(graphics) {
    const visibleGraphics =
      visiblePackageIds === null
        ? graphics
        : graphics.filter((graphic) => visiblePackageIds.has(graphic.attributes.overviewPackageId));
    layer.visible = true;
    if (
      displayedGraphics?.length === visibleGraphics.length &&
      displayedGraphics.every((graphic, index) => graphic === visibleGraphics[index])
    )
      return;

    // Layer mutations can fail partway through publication. Invalidate reuse
    // before touching the collection so another read can repair the display.
    displayedGraphics = null;
    layer.removeAll();
    layer.addMany(visibleGraphics);
    labels?.replace(
      visibleGraphics.map(({ attributes, geometry }) => ({
        id: attributes.overviewPackageId,
        text: attributes.shortId,
        geometry,
      }))
    );
    displayedGraphics = visibleGraphics;
  }

  function reportRefreshError(error) {
    needsRefresh = true;
    if (lastError !== error.message) onError(error);
    lastError = error.message;
  }

  function displayCurrentGraphics() {
    if (!layer || loadedPipelineKey !== pipelineKey) return;
    try {
      publishGraphics(allGraphics);
    } catch (error) {
      reportRefreshError(error);
    }
  }

  function refresh() {
    if (!alive || !active || !view || !pipelineIds.length) return;
    pending ??= loadCurrentScope();
    return pending;
  }

  async function loadCurrentScope() {
    const current = ++generation;
    const targetView = view;
    const targetKey = pipelineKey;
    const targetPipelines = [...pipelineIds];
    const controller = new AbortController();
    request = controller;
    const isCurrent = () =>
      alive &&
      view === targetView &&
      pipelineKey === targetKey &&
      generation === current &&
      !controller.signal.aborted;

    try {
      const { GraphicsLayer, Graphic, Polygon, FeatureLayer, CustomContent } =
        await Promise.resolve().then(loadSdk);
      if (!isCurrent()) return;
      const incoming = await loadPackageAois(catalogue, {
        pipelineIds: targetPipelines,
        signal: controller.signal,
      });
      if (!isCurrent()) return;
      const matched = [];
      const fallbackIds = new Set();
      const items = incoming.map((item) => {
        const aoi = confirmed.get(item.packageId);
        if (!aoi) return item;
        if (sameGeometryValue(aoi, item.aoi)) {
          matched.push(item.packageId);
          return item;
        }
        fallbackIds.add(item.packageId);
        return { ...item, aoi };
      });
      const nextGeometryKey = JSON.stringify(
        [...items].sort((a, b) => a.packageId.localeCompare(b.packageId))
      );
      if (
        layer &&
        displayedGraphics !== null &&
        loadedPipelineKey === targetKey &&
        geometryKey === nextGeometryKey
      ) {
        receiptDerivedIds = fallbackIds;
        for (const id of matched) confirmed.delete(id);
        needsRefresh = false;
        lastError = null;
        return;
      }
      const popupTemplate = CustomContent ? createQcPopupTemplate(CustomContent) : null;
      const graphics = items.map(
        (item) =>
          new Graphic({
            geometry: Polygon.fromJSON(item.aoi),
            attributes: { overviewPackageId: item.packageId, shortId: item.shortId },
            ...(popupTemplate && { popupTemplate }),
            symbol: {
              type: "simple-fill",
              color: [28, 155, 218, 0.075],
              outline: { color: [10, 156, 218, 0.95], width: 1.1 },
            },
          })
      );
      if (!isCurrent()) return;
      if (!layer) {
        layer = new GraphicsLayer({
          title: LAYER_TITLE,
          listMode: "hide",
          popupEnabled: qcContexts !== null,
        });
        // Keep background AOIs below selected Package and Workspace overlays.
        targetView.map.add(layer, 0);
        labels = createMapLabelLayers({
          map: targetView.map,
          FeatureLayer,
          Graphic,
          kind: "package",
        });
      }
      publishGraphics(graphics);
      allGraphics = graphics;
      receiptDerivedIds = fallbackIds;
      geometryKey = nextGeometryKey;
      loadedPipelineKey = targetKey;
      for (const id of matched) confirmed.delete(id);
      needsRefresh = false;
      lastError = null;
    } catch (error) {
      if (!isCurrent()) return;
      reportRefreshError(error);
    } finally {
      if (request === controller) {
        request = null;
        pending = null;
      }
    }
  }

  function setPipelineIds(nextPipelineIds, { reload = false, supersede = false } = {}) {
    if (!alive) return;
    const selected = Array.isArray(nextPipelineIds)
      ? [...new Set(nextPipelineIds.filter((id) => typeof id === "string" && id.trim()))].sort()
      : [];
    const nextKey = JSON.stringify(selected);
    if (nextKey === pipelineKey) {
      if (supersede) abortPending();
      if (reload) void refresh();
      return;
    }
    abortPending();
    labels?.clear();
    displayedGraphics = [];
    // The old graphics still reside in the layer until the new scope publishes.
    layer?.removeAll();
    lastError = null;
    needsRefresh = loadedPipelineKey !== nextKey;
    pipelineIds = selected;
    pipelineKey = nextKey;
    if (layer) layer.visible = loadedPipelineKey === nextKey && selected.length > 0;
    if (!view || !selected.length) return;
    if (loadedPipelineKey === nextKey) displayCurrentGraphics();
    if (reload || loadedPipelineKey !== nextKey) void refresh();
  }

  function retainGeometryReceipt(id, aoi, { supersede = true } = {}) {
    if (!alive) return;
    try {
      const current = normalizePackageGeometry({ aoi, detailedGeometry: null }).aoi;
      if (sameGeometryValue(confirmed.get(id), current)) return;
      confirmed.set(id, current);
      needsRefresh = true;
      if (supersede) abortPending();
    } catch (error) {
      reportRefreshError(error);
    }
  }

  return {
    refresh,
    retainGeometryReceipt,
    revokeGeometryReceipt(id) {
      confirmed.delete(id);
      // Coverage from its own endpoint remains independent. Remove only
      // graphics whose coordinates came from the selected geometry receipt.
      if (!receiptDerivedIds.delete(id)) return;
      allGraphics = allGraphics.filter((graphic) => graphic.attributes.overviewPackageId !== id);
      geometryKey = null;
      displayCurrentGraphics();
    },
    reconcileGeometryReceipt(id, aoi) {
      // The selected Package's event-stream read supersedes any older
      // protected AOI. A coverage page still has to catch up independently.
      if (aoi && confirmed.has(id)) {
        retainGeometryReceipt(id, aoi, { supersede: false });
      }
    },
    isLoading: () => pending !== null,
    setActive(next, { resume = true } = {}) {
      if (!alive || active === next) return;
      active = next;
      if (!active && pending) {
        needsRefresh = true;
        abortPending();
      }
      if (active && resume && needsRefresh) void refresh();
    },
    setPipelineIds,
    // Preserve the previous single-Pipeline API for unchanged consumers/tests.
    setPipelineId(id) {
      setPipelineIds(id ? [id] : []);
    },
    setQcContexts(jobs) {
      if (!alive) return;
      if (jobs === null) {
        if (qcContexts === null) return;
        qcContexts = null;
      } else {
        const next = new Map();
        for (const job of jobs) {
          if (!next.has(job.packageId)) next.set(job.packageId, []);
          next.get(job.packageId).push(job);
        }
        qcContexts = next;
      }
      closeUnavailableQcPopup();
      if (layer && layer.popupEnabled !== (qcContexts !== null))
        layer.popupEnabled = qcContexts !== null;
      updateQcPopup();
    },
    setVisiblePackageIds(nextIds) {
      if (!alive) return;
      const next = nextIds === null ? null : new Set(Array.isArray(nextIds) ? nextIds : []);
      if (next === null && visiblePackageIds === null) return;
      if (
        next &&
        visiblePackageIds &&
        next.size === visiblePackageIds.size &&
        [...next].every((id) => visiblePackageIds.has(id))
      )
        return;
      visiblePackageIds = next;
      displayCurrentGraphics();
    },
    setView(nextView) {
      if (!alive || view === nextView) return;
      abortPending();
      removeLayer();
      view = nextView ?? null;
      needsRefresh = true;
      if (view && pipelineIds.length) void refresh();
    },
    destroy() {
      if (!alive) return;
      alive = false;
      abortPending();
      removeLayer();
      view = null;
    },
  };
}
