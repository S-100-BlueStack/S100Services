import Graphic from "@arcgis/core/Graphic.js";
import Point from "@arcgis/core/geometry/Point.js";
import Polyline from "@arcgis/core/geometry/Polyline.js";
import Polygon from "@arcgis/core/geometry/Polygon.js";
import { geographicToWebMercator } from "@arcgis/core/geometry/support/webMercatorUtils.js";
import GraphicsLayer from "@arcgis/core/layers/GraphicsLayer.js";
import { createBaseMapView } from "../core/createBaseMapView.js";
import { createPackageGeometrySource } from "../packages/createPackageGeometrySource.js";
import { createPackageGraphics } from "../packages/createPackageGraphics.js";
import { createPackageGeometryOverlay } from "../packages/createPackageGeometryOverlay.js";
import { createAoiSketch } from "./createAoiSketch.js";
import { loadCreatorGeometry } from "./loadAoiGeometry.js";
import { prepareCoordinateShapes } from "./prepareCoordinateShapes.js";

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

const EDITABLE_SYMBOLS = { point: POINT_SYMBOL, polyline: LINE_SYMBOL, polygon: DRAFT_SYMBOL };
const GEOMETRY_CLASSES = { point: Point, polyline: Polyline, polygon: Polygon };
const COORDINATE_PREVIEW_SYMBOLS = {
  point: {
    type: "simple-marker",
    style: "circle",
    size: 9,
    color: "#00bfa5",
    outline: { color: "#003a34", width: 1.5 },
  },
  polyline: { type: "simple-line", color: "#007f75", width: 3, style: "dash" },
  polygon: {
    type: "simple-fill",
    color: [0, 191, 165, 0.12],
    outline: { color: "#007f75", width: 2, style: "dash" },
  },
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
  const coordinateLayer = new GraphicsLayer({
    title: "Coordinate entry preview",
    popupEnabled: false,
  });
  const { map, view, detachBasemap } = createBaseMapView({
    container,
    runtimeConfig,
    basemapSettings,
    layers: [calculatedLayer, inactiveLayer, sketchLayer, coordinateLayer],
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
  let coordinateOwner;
  let coordinateAreas = [];
  let coordinateFit;

  function clearCoordinatePreview(owner) {
    if (owner !== coordinateOwner) return;
    coordinateFit?.abort();
    coordinateFit = undefined;
    coordinateAreas = [];
    coordinateLayer.removeAll();
  }

  function endCoordinateEntry(owner) {
    if (!owner || owner !== coordinateOwner) return;
    clearCoordinatePreview(owner);
    coordinateOwner = undefined;
    sketch?.endCoordinateEntry(owner);
  }

  function coordinateBatch(owner, batch, append) {
    if (!alive || !sketchReady || !editing || !owner || coordinateOwner !== owner) {
      return { ok: false, message: "Coordinate entry is no longer available." };
    }
    clearCoordinatePreview(owner);
    try {
      const { shapes, labels } = prepareCoordinateShapes(batch, view.spatialReference, ([x, y]) => {
        const projected = geographicToWebMercator(
          new Point({ x, y, spatialReference: { wkid: 4326 } })
        );
        return projected && [projected.x, projected.y];
      });
      const graphics = shapes.map(
        ({ type, ...properties }) =>
          new Graphic({
            geometry: new GEOMETRY_CLASSES[type](properties),
            symbol: EDITABLE_SYMBOLS[type],
          })
      );
      if (append) return sketch.addCoordinateBatch(owner, graphics);
      const result = sketch.validateCoordinateBatch(owner, graphics);
      if (!result.ok) return result;
      // Never reuse preview identities in Sketch, or put labels in its layer.
      const display = graphics.map(
        ({ geometry }) =>
          new Graphic({
            geometry: geometry.clone(),
            symbol: COORDINATE_PREVIEW_SYMBOLS[geometry.type],
          })
      );
      const anchors = labels.map(
        ({ geometry: { type: _type, ...properties }, text }) =>
          new Graphic({
            geometry: new Point(properties),
            symbol: {
              type: "text",
              text,
              color: "#003a34",
              haloColor: "#ffffff",
              haloSize: 1.5,
              yoffset: 10,
              font: { size: 11, weight: "bold" },
            },
          })
      );
      coordinateLayer.addMany([...display, ...anchors]);
      coordinateAreas = display.map(({ geometry }) => geometry);
      return { ok: true };
    } catch (error) {
      clearCoordinatePreview(owner);
      return { ok: false, message: error.message };
    }
  }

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
      if (!value && coordinateOwner) {
        clearCoordinatePreview(coordinateOwner);
        coordinateOwner = undefined;
      }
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
    beginCoordinateEntry(owner) {
      if (!alive || !sketchReady || !editing || coordinateOwner || !owner) return false;
      coordinateOwner = owner;
      if (!sketch.beginCoordinateEntry(owner)) {
        if (coordinateOwner === owner) coordinateOwner = undefined;
        return false;
      }
      return coordinateOwner === owner;
    },
    endCoordinateEntry,
    clearCoordinatePreview,
    previewCoordinates: (owner, batch) => coordinateBatch(owner, batch, false),
    addCoordinates: (owner, batch) => coordinateBatch(owner, batch, true),
    undo: () => sketch?.undo(),
    redo: () => sketch?.redo(),
    clear(options) {
      if (options?.all && coordinateOwner) {
        clearCoordinatePreview(coordinateOwner);
        coordinateOwner = undefined;
      }
      sketch?.clear(options);
    },
    showPackage: (id, { reload = false } = {}) =>
      overlay.setPackage(id, { reload, autoFocus: Boolean(id) }),
    async focus() {
      const preview = coordinateAreas.length > 0;
      const areas = preview ? coordinateAreas.slice() : (sketch?.getAreas() ?? []);
      if (!preview && calculatedPolygon) areas.push(calculatedPolygon);
      if (!areas.length) return overlay.focus();
      // A newer preview, edit or close must retire an in-flight preview Fit.
      let navigation;
      if (preview) {
        coordinateFit?.abort();
        navigation = new AbortController();
        coordinateFit = navigation;
      }
      try {
        const first = areas[0];
        const coincident =
          first.type === "point" &&
          areas.every((area) => area.type === "point" && area.x === first.x && area.y === first.y);
        const target = coincident ? { target: first, scale: Math.min(view.scale, 50_000) } : areas;
        await view.goTo(target, {
          animate: false,
          ...(navigation && { signal: navigation.signal }),
        });
        return !navigation || (coordinateFit === navigation && !navigation.signal.aborted);
      } catch {
        return false;
      } finally {
        if (coordinateFit === navigation) coordinateFit = undefined;
      }
    },
    destroy() {
      alive = false;
      clearCoordinatePreview(coordinateOwner);
      coordinateOwner = undefined;
      overlay.destroy();
      detachBasemap();
      // The component releases its own view handles before the feature destroys the view.
      void Promise.resolve(sketch?.destroy())
        .catch(() => {})
        .finally(() => view.destroy());
    },
  };
}
