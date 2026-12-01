import Graphic from "@arcgis/core/Graphic.js";
import Polygon from "@arcgis/core/geometry/Polygon.js";
import { geographicToWebMercator } from "@arcgis/core/geometry/support/webMercatorUtils.js";
import GraphicsLayer from "@arcgis/core/layers/GraphicsLayer.js";
import { createBaseMapView } from "../core/createBaseMapView.js";
import { createPackageGeometrySource } from "../packages/createPackageGeometrySource.js";
import { createPackageGraphics } from "../packages/createPackageGraphics.js";
import { createPackageGeometryOverlay } from "../packages/createPackageGeometryOverlay.js";
import { createAoiSketch } from "./createAoiSketch.js";
import { loadCreatorGeometry } from "./loadAoiGeometry.js";

const DRAFT_SYMBOL = {
  type: "simple-fill",
  color: [0, 122, 194, 0.15],
  outline: { color: [0, 122, 194, 1], width: 2 },
};

const POINT_SYMBOL = {
  type: "simple-marker",
  style: "diamond",
  size: 10,
  color: "#eb7742",
  outline: { color: "#44210b", width: 1.5 },
};

const LINE_SYMBOL = {
  type: "simple-line",
  color: "#ad5ec4",
  width: 3,
};

const CALCULATED_SYMBOL = {
  type: "simple-fill",
  color: [170, 114, 23, 0.06],
  outline: { color: "#ad741b", width: 2, style: "dash" },
};

const INACTIVE_SYMBOLS = {
  polygon: {
    type: "simple-fill",
    color: [103, 133, 154, 0.1],
    outline: { color: "#67859a", width: 2, style: "short-dash" },
  },
  point: {
    type: "simple-marker",
    style: "diamond",
    size: 8,
    color: "#8da3b2",
    outline: { color: "#344752", width: 1.5 },
  },
  polyline: { type: "simple-line", color: "#8b729e", width: 2.5, style: "short-dash" },
};

export function createPackageCreatorMap({
  container,
  sketchHost,
  runtimeConfig,
  catalogue,
  basemapSettings,
  onReady,
  onSketchState,
  onPreviewState,
}) {
  const calculatedLayer = new GraphicsLayer({
    title: "Calculated AOI envelope preview",
    popupEnabled: false,
  });
  const inactiveLayer = new GraphicsLayer({
    title: "Inactive Package draft geometry",
    popupEnabled: false,
  });
  const sketchLayer = new GraphicsLayer({ title: "Package draft geometry", popupEnabled: false });
  const { map, view, detachBasemap } = createBaseMapView({
    container,
    runtimeConfig,
    basemapSettings,
    layers: [calculatedLayer, inactiveLayer, sketchLayer],
    positionSlot: "packageCreator",
    viewOptions: { popup: null, popupEnabled: false },
  });
  view.ui.move("zoom", "top-right");
  let alive = true;
  let editing = false;
  let sketch;
  let sketchReady = false;
  let calculatedAoi;
  let calculatedPolygon;

  async function mountSketch() {
    await Promise.all([import("@arcgis/map-components/components/arcgis-sketch"), view.when()]);
    if (!alive) return;
    const [geometry] = await Promise.all([
      loadCreatorGeometry({ isWebMercator: view.spatialReference?.isWebMercator }),
      customElements.whenDefined("arcgis-sketch"),
    ]);
    if (!alive) return;
    const component = document.createElement("arcgis-sketch");
    sketch = createAoiSketch({
      component,
      host: sketchHost,
      view,
      layer: sketchLayer,
      symbol: DRAFT_SYMBOL,
      pointSymbol: POINT_SYMBOL,
      polylineSymbol: LINE_SYMBOL,
      geometry: geometry.aoi,
      detailedGeometry: geometry.detailed,
      onState: onSketchState,
      onInactiveGeometry(areas) {
        // Sketch can select only its editable layer. Display graphics have
        // their own geometry and are drawn underneath it.
        inactiveLayer.removeAll();
        inactiveLayer.addMany(
          areas.map(
            (area) => new Graphic({ geometry: area.clone(), symbol: INACTIVE_SYMBOLS[area.type] })
          )
        );
      },
    });
    await sketch.ready;
    if (!alive) return;
    sketchReady = true;
    sketch.setEditing(editing);
    onReady(true);
  }
  const overlay = createPackageGeometryOverlay({
    source: createPackageGeometrySource({ catalogue }),
    renderer: createPackageGraphics({ map, view, id: "data-catalogue-created-package" }),
    onStatus: onPreviewState,
  });
  void mountSketch().catch(() => {
    if (alive) onReady(false, "Map drawing tools are unavailable. Check ArcGIS assets and WebGL.");
  });

  return {
    view,
    setEditing(value) {
      editing = value;
      if (sketchReady) sketch.setEditing(value);
    },
    setMode: (mode) => sketchReady && sketch.setMode(mode),
    setInactiveVisible: (visible) => sketch?.setInactiveVisible(visible),
    setCalculatedPreview(aoi) {
      if (!sketchReady || aoi === calculatedAoi) return;
      calculatedAoi = aoi;
      calculatedLayer.removeAll();
      calculatedPolygon = null;
      if (!aoi) return;
      const polygon = Polygon.fromJSON(aoi);
      calculatedPolygon = view.spatialReference.isWebMercator
        ? geographicToWebMercator(polygon)
        : polygon;
      calculatedLayer.add(new Graphic({ geometry: calculatedPolygon, symbol: CALCULATED_SYMBOL }));
    },
    undo: () => sketch?.undo(),
    redo: () => sketch?.redo(),
    clear: (options) => sketch?.clear(options),
    showPackage: (id, { reload = false } = {}) =>
      overlay.setPackage(id, { reload, autoFocus: Boolean(id) }),
    async focus() {
      const areas = sketch?.getAreas() ?? [];
      if (calculatedPolygon) areas.push(calculatedPolygon);
      if (!areas.length) return overlay.focus();
      try {
        const first = areas[0];
        const coincident =
          first.type === "point" &&
          areas.every((area) => area.type === "point" && area.x === first.x && area.y === first.y);
        const target = coincident ? { target: first, scale: Math.min(view.scale, 50_000) } : areas;
        await view.goTo(target, { animate: false });
        return true;
      } catch {
        return false;
      }
    },
    destroy() {
      alive = false;
      overlay.destroy();
      detachBasemap();
      // The component releases its own view handles before the feature destroys the view.
      void Promise.resolve(sketch?.destroy())
        .catch(() => {})
        .finally(() => view.destroy());
    },
  };
}
