import SpatialReference from "@arcgis/core/geometry/SpatialReference.js";
import * as projectOperator from "@arcgis/core/geometry/operators/projectOperator.js";
import { simplifyIsSimple } from "@arcgis/core/geometry/operators/simplifyOperator.js";
import { linearizeCreatorGeometry } from "./loadAoiGeometry.js";
import Graphic from "@arcgis/core/Graphic.js";
import GraphicsLayer from "@arcgis/core/layers/GraphicsLayer.js";
import Point from "@arcgis/core/geometry/Point.js";
import Multipoint from "@arcgis/core/geometry/Multipoint.js";
import Polyline from "@arcgis/core/geometry/Polyline.js";
import Polygon from "@arcgis/core/geometry/Polygon.js";
import {
  geographicToWebMercator,
  webMercatorToGeographic,
} from "@arcgis/core/geometry/support/webMercatorUtils.js";
import { GEOMETRY_FIELDS, GEOMETRY_LABELS } from "../../../shared/api/packageGeometryEvidence.js";
import {
  geometryFromGroups,
  replacementShape,
  sameGeometryValue,
} from "../../../shared/api/packageGeometryEditor.js";
import { createBaseMapView } from "../core/createBaseMapView.js";
import { createPackageGraphics } from "../packages/createPackageGraphics.js";
import { createAoiSketch } from "./createAoiSketch.js";
import { prepareCoordinateShapes } from "./prepareCoordinateShapes.js";
import { createEditorGeometryDisplay } from "./createEditorGeometryDisplay.js";
import {
  coordinateGroup,
  editorGroupChanges,
  editorGroupForShape,
  editorGroupHasGeometry,
  editorScopeGroups,
  editorTools,
  editorWorkingGroups,
  editorWritableGroups,
  emptyEditorGroup,
} from "./packageEditorGeometryDraft.js";

const TYPES = { point: Point, multipoint: Multipoint, polyline: Polyline, polygon: Polygon };
const SYMBOLS = {
  aoi: {
    type: "simple-fill",
    color: [176, 60, 214, 0.035],
    outline: { color: [176, 60, 214, 0.98], style: "dash", width: 3.2 },
  },
  point: {
    type: "simple-marker",
    style: "circle",
    color: [255, 192, 58, 0.98],
    size: 8,
    outline: { color: [40, 50, 60, 0.95], width: 1.2 },
  },
  polyline: { type: "simple-line", color: [0, 135, 200, 0.95], width: 2.4 },
  polygon: {
    type: "simple-fill",
    color: [0, 135, 200, 0.15],
    outline: { color: [0, 135, 200, 0.95], width: 1.8 },
  },
};
const KINDS = ["package-aoi", "package-point", "package-curve", "package-surface"];

function toolGeometry(geometry, view) {
  if (geometry.spatialReference.equals(view.spatialReference)) return geometry;
  if (geometry.spatialReference.wkid === 4326 && view.spatialReference.isWebMercator) {
    return geographicToWebMercator(geometry);
  }
  throw new Error(
    "The stored geometry cannot be edited in this map reference without reprojection."
  );
}

function toWire(geometry, index, before) {
  if (!before) geometry = linearizeCreatorGeometry(geometry);
  const geographic = geometry.spatialReference.isWebMercator
    ? webMercatorToGeographic(geometry)
    : geometry;
  const json = geographic.toJSON();
  // Preserve unchanged vertices byte-for-value through a display projection.
  // Sketch edits use full native geometry while the stored XY remains the edit source.
  if (before) {
    const key = ["rings", geometry.type === "point" ? null : "points", "paths", "rings"][index];
    const visible = geometry.toJSON();
    const previous = before.original.toJSON();
    if (key) {
      const pairs = new Map();
      const seed = (old, exact) => pairs.set(JSON.stringify(old), exact);
      if (key === "points") previous[key].forEach((xy, i) => seed(xy, before.prepared[key][i]));
      else
        previous[key].forEach((part, i) =>
          part.forEach((xy, j) => seed(xy, before.prepared[key][i][j]))
        );
      const original = (xy, prior, exact, projected) =>
        sameGeometryValue(xy, prior) ? exact : (pairs.get(JSON.stringify(xy)) ?? projected);
      if (key === "points")
        json[key] = visible[key].map((xy, i) =>
          original(xy, previous[key][i], before.prepared[key][i], json[key][i])
        );
      else {
        if (visible[key].length !== previous[key].length)
          throw new Error(
            "This edit would change the number of stored parts. Rebuild the group explicitly."
          );
        json[key] = visible[key].map((part, i) =>
          part.map((xy, j) =>
            original(xy, previous[key][i][j], before.prepared[key][i][j], json[key][i][j])
          )
        );
      }
    } else {
      if (previous.x === visible.x) json.x = before.prepared.x;
      if (previous.y === visible.y) json.y = before.prepared.y;
    }
  }
  const shape = replacementShape(json, index).geometry;
  if (index !== 1 && !simplifyIsSimple((index === 2 ? Polyline : Polygon).fromJSON(shape))) {
    throw new Error(
      "This edit would require restructuring the stored geometry. Adjust the drawing."
    );
  }
  return shape;
}

function combine(shapes, index) {
  if (index === 1) return shapes;
  if (!shapes.length) return null;
  if (index === 0) return shapes[0];
  const key = index === 2 ? "paths" : "rings";
  const shape = replacementShape(
    { [key]: shapes.flatMap((shape) => shape[key]), spatialReference: { wkid: 4326 } },
    index
  ).geometry;
  if (!simplifyIsSimple((index === 2 ? Polyline : Polygon).fromJSON(shape))) {
    throw new Error(
      "The new part would require changing the structure of existing paths or rings."
    );
  }
  return shape;
}

function geometryInstance(shape, index) {
  const type =
    index === 1
      ? shape.points
        ? "multipoint"
        : "point"
      : ["polygon", null, "polyline", "polygon"][index];
  return TYPES[type].fromJSON(shape);
}

function editableSeed(shape, index) {
  if (
    (shape.spatialReference?.latestWkid ?? shape.spatialReference?.wkid) === 4326 &&
    !shape.hasZ &&
    !shape.hasM
  )
    return replacementShape(shape, index).geometry;

  // Server replacement eligibility proves neutral dimensions and native round
  // trip. Keep the unprojected base untouched for conflict and revision proof.
  const raw = geometryInstance(shape, index);
  const geographic = raw.spatialReference.equals(SpatialReference.WGS84);
  if (!geographic && !projectOperator.isLoaded()) {
    throw new Error("Projection support for this stored geometry is unavailable.");
  }
  const json = (geographic ? raw : projectOperator.execute(raw, SpatialReference.WGS84))?.toJSON();
  if (!json || json.curveRings || json.curvePaths) {
    throw new Error("This stored shape cannot be represented as a linear WGS 84 replacement.");
  }
  const flat = Object.fromEntries(
    Object.entries(json).flatMap(([name, value]) => {
      if (name === "x" || name === "y") return [[name, value]];
      if (name === "points") return [[name, value.map((xy) => xy.slice(0, 2))]];
      if (name === "paths" || name === "rings")
        return [[name, value.map((part) => part.map((xy) => xy.slice(0, 2)))]];
      return [];
    })
  );
  return replacementShape({ ...flat, spatialReference: { wkid: 4326 } }, index).geometry;
}

const draftGraphic = (geometry, index) =>
  new Graphic({
    geometry,
    symbol:
      index === 0 ? SYMBOLS.aoi : SYMBOLS[geometry.type === "multipoint" ? "point" : geometry.type],
  });

export function createPackageEditorMap({
  container,
  sketchHost,
  runtimeConfig,
  basemapSettings,
  onState,
  onDraft,
  onError,
}) {
  const sketchLayer = new GraphicsLayer({ popupEnabled: false });
  const aoiOutline = new GraphicsLayer({ popupEnabled: false });
  const previewLayer = new GraphicsLayer({ popupEnabled: false });
  const { map, view, detachBasemap } = createBaseMapView({
    container,
    runtimeConfig,
    basemapSettings,
    positionSlot: "packageEditor",
    viewOptions: { popupEnabled: false, popup: null },
  });
  const display = createPackageGraphics({ map, view, id: "data-catalogue-package-editor" });
  map.addMany([sketchLayer, aoiOutline, previewLayer]);
  view.ui.move("zoom", "top-right");

  const viewReady = view.when();
  let viewAvailable = false;
  let alive = true;
  let sketch;
  let sketchReady = false;
  let sketchState;
  let viewState;
  let busySync = false;
  let plan;
  let seedError = "";
  let toolError = "";
  let coordinateOwner;
  let coordinates = [];
  const exactInputs = new WeakMap();

  const rendering = createEditorGeometryDisplay({
    ready: viewReady,
    renderer: {
      prepare: display.prepare,
      focus: display.focus,
      stop: display.stop,
      focusCoordinates: (positions) => view.goTo(positions, { animate: false }),
    },
    publish(prepared, frame) {
      // Draw the purple dashes above blue boundaries, including when the blue
      // polygon is being edited on Sketch's dedicated layer.
      const aoi = prepared.graphics.find((graphic) => graphic.attributes.kind === "package-aoi");
      const graphics = prepared.graphics.filter(
        (graphic) => graphic !== aoi && !frame.activeKinds.includes(graphic.attributes.kind)
      );
      display.replace({ ...prepared, graphics });
      aoiOutline.removeAll();
      if (aoi && !frame.activeKinds.includes("package-aoi")) {
        aoi.symbol = SYMBOLS.aoi;
        aoiOutline.add(aoi);
      }
    },
    onError,
  });

  function notifyState() {
    onState({
      ...sketchState,
      ready: viewAvailable,
      coordinateGroups: plan?.enabled ? plan.editable : [],
      message: sketchState?.message,
      toolError: [toolError, seedError].filter(Boolean).join(" "),
    });
  }

  function publish(sketchSnapshot) {
    sketchState = sketchSnapshot;
    if (!alive || busySync) return;
    if (
      plan?.enabled &&
      !sketchSnapshot.drawing &&
      sketchSnapshot.mode === plan.scope &&
      sketchSnapshot.result &&
      sketchSnapshot.result !== plan.result
    ) {
      const after = sketchSnapshot.result;
      const changes = editorGroupChanges(viewState.base, plan.result, after, plan.scope);
      plan.result = after;
      for (const [field, operation] of Object.entries(changes)) {
        const index = GEOMETRY_FIELDS.indexOf(field);
        plan.input[index] =
          operation?.mode === "replace"
            ? (operation.geometry ?? operation.geometries)
            : operation?.mode === "clear"
              ? emptyEditorGroup(index)
              : viewState.base.groups[index];
      }
      if (Object.keys(changes).length) onDraft(changes);
    }
    notifyState();
  }

  function syncSketch(next, working) {
    const { base, operations, scope, enabled, originalOpen } = next;
    const writable = enabled && !originalOpen ? editorWritableGroups(base, operations, scope) : [];
    if (!writable.length) {
      if (plan) plan.enabled = false;
      sketch.setEditing(false);
      return;
    }
    const input = working.map((value, index) => (writable.includes(index) ? value : null));
    if (
      plan &&
      plan.scope === scope &&
      sameGeometryValue(writable, plan.writable) &&
      sameGeometryValue(input, plan.input)
    ) {
      plan.enabled = Boolean(plan.editable.length);
      seedError = plan.seedError;
      sketch.setEditing(plan.enabled);
      return;
    }
    if (sketchState?.drawing || coordinateOwner) return;
    if (sketch.getMode() !== scope && !sketch.setMode(scope)) return;

    const entries = [];
    const editable = [];
    const result = [null, [], null, null];
    const skipped = [];
    for (const index of writable) {
      const value = input[index];
      const shapes = index === 1 ? value : value ? [value] : [];
      try {
        const seeded = shapes.map((shape) => {
          const prepared = editableSeed(shape, index);
          const geometry = toolGeometry(geometryInstance(prepared, index), view);
          if (!geometry) throw new Error("Unsupported editing projection.");
          return [
            draftGraphic(geometry.clone(), index),
            { original: geometry, prepared: { index, shape: prepared } },
          ];
        });
        result[index] = combine(
          seeded.map(([, entry]) => entry.prepared.shape),
          index
        );
        entries.push(...seeded);
        editable.push(index);
      } catch {
        skipped.push(GEOMETRY_LABELS[index]);
      }
    }
    if (!sketch.seedGroup(scope, entries, result)) return;
    seedError = skipped.length ? `Unavailable for map editing: ${skipped.join(", ")}.` : "";
    plan = {
      scope,
      writable,
      editable,
      input,
      result,
      seedError,
      enabled: Boolean(editable.length),
    };
    sketch.setEditorTools(editorTools(editable));
    sketch.setEditing(plan.enabled);
  }

  function sync(next) {
    viewState = next;
    if (!alive || !next?.base || busySync) return;
    const { base, operations, scope, showInactive, original, originalOpen } = next;
    const working = editorWorkingGroups(base, operations);
    if (sketchReady) {
      busySync = true;
      seedError = "";
      try {
        syncSketch(next, working);
      } catch (error) {
        if (plan) plan.enabled = false;
        sketchHost.inert = true;
        toolError = `Map drawing tools are unavailable. ${error.message}`;
        sketchReady = false;
      } finally {
        busySync = false;
      }
    }
    const active = plan?.enabled && plan.scope === scope && !originalOpen ? plan.editable : [];
    sketchLayer.visible = Boolean(active.length);
    const groups =
      originalOpen && original
        ? original
        : working.map((value, index) =>
            originalOpen || showInactive || editorScopeGroups(scope).includes(index)
              ? value
              : emptyEditorGroup(index)
          );
    rendering.show({
      geometry: geometryFromGroups(groups),
      initialAoi: base.groups[0],
      activeKinds: active.map((index) => KINDS[index]),
      original: originalOpen,
    });
    notifyState();
  }

  void viewReady
    .then(() => {
      if (!alive) return;
      viewAvailable = true;
      if (viewState) sync(viewState);
    })
    .catch(() => {});

  async function initializeSketch() {
    await Promise.all([
      import("@arcgis/map-components/components/arcgis-sketch"),
      viewReady,
      projectOperator.isLoaded() ? null : projectOperator.load().catch(() => {}),
    ]);
    await customElements.whenDefined("arcgis-sketch");
    if (!alive) return;
    function adapter(scope) {
      return {
        prepare(geometry, previous, graphic) {
          const index = previous?.prepared.index ?? editorGroupForShape(scope, geometry.type);
          if (!plan?.editable.includes(index)) throw new Error("This geometry group is protected.");
          const before = previous && {
            original: previous.original,
            prepared: previous.prepared.shape,
          };
          return {
            index,
            shape: (!previous && exactInputs.get(graphic)) || toWire(geometry, index, before),
          };
        },
        combine(shapes) {
          const result = [null, [], null, null];
          for (const index of editorScopeGroups(scope)) {
            result[index] = combine(
              shapes.filter((shape) => shape.index === index).map(({ shape }) => shape),
              index
            );
          }
          // Validate policy while Sketch can still roll back the completed operation.
          editorGroupChanges(viewState.base, plan.result, result, scope);
          return result;
        },
      };
    }
    sketch = createAoiSketch({
      component: document.createElement("arcgis-sketch"),
      host: sketchHost,
      view,
      layer: sketchLayer,
      symbol: SYMBOLS.aoi,
      pointSymbol: SYMBOLS.point,
      polylineSymbol: SYMBOLS.polyline,
      onState: publish,
      canSelectEditorGraphics: () =>
        sketchLayer.visible &&
        viewState?.enabled &&
        !viewState.originalOpen &&
        plan?.enabled &&
        plan.scope === viewState.scope,
      groupPolicy: {
        tools: { aoi: [], detailed: [] },
        labels: { aoi: "Edit simplified AOI", detailed: "Edit detailed geometry" },
        polygonSymbols: { aoi: SYMBOLS.aoi, detailed: SYMBOLS.polygon },
        adapters: { aoi: adapter("aoi"), detailed: adapter("detailed") },
        replaceOnCreate: ["aoi"],
      },
    });
    await sketch.ready;
    if (!alive) return;
    sketchReady = true;
    if (viewState) sync(viewState);
  }
  void initializeSketch().catch(() => {
    if (!alive) return;
    toolError = "Map drawing tools are unavailable. Check ArcGIS assets and WebGL.";
    notifyState();
  });

  function coordinateBatch(owner, batch, append) {
    if (!alive || owner !== coordinateOwner)
      return { ok: false, message: "Coordinate entry is no longer available." };
    const index = coordinateGroup(batch.type);
    if (!plan?.editable.includes(index))
      return { ok: false, message: "This geometry group is protected." };
    try {
      // Preview projects positions for display, while the seed retains the exact input XY.
      if (view.spatialReference.isWebMercator) {
        prepareCoordinateShapes(batch, view.spatialReference, ([x, y]) => {
          const point = geographicToWebMercator(
            new Point({ x, y, spatialReference: { wkid: 4326 } })
          );
          return point && [point.x, point.y];
        });
      }
      const { shapes, labels } = prepareCoordinateShapes(batch, { wkid: 4326 });
      const graphics = shapes.map(({ type, ...properties }) => {
        const source = new TYPES[type](properties);
        const graphic = draftGraphic(toolGeometry(source, view), index);
        exactInputs.set(graphic, replacementShape(source.toJSON(), index).geometry);
        return graphic;
      });
      if (append) return sketch.addCoordinateBatch(owner, graphics);
      const result = sketch.validateCoordinateBatch(owner, graphics);
      if (!result.ok) return result;
      coordinates = graphics.map(({ geometry }) => geometry);
      previewLayer.addMany([
        ...graphics,
        ...labels.map(
          ({ geometry, text }) =>
            new Graphic({
              geometry: new Point(geometry),
              symbol: {
                type: "text",
                text,
                color: "#12344a",
                haloColor: "#fff",
                haloSize: 1.5,
                yoffset: 10,
              },
            })
        ),
      ]);
      return result;
    } catch (error) {
      return { ok: false, message: error.message };
    }
  }

  return {
    sync,
    cancelActive: () => sketch?.cancelActive(),
    undo: () => sketch?.undo(),
    redo: () => sketch?.redo(),
    fit() {
      if (!viewState?.base) return;
      const { base, operations, original, originalOpen } = viewState;
      const groups = originalOpen ? original : editorWorkingGroups(base, operations);
      if (groups) return rendering.fit(geometryFromGroups(groups), coordinates);
    },
    beginCoordinateEntry(owner) {
      if (!sketch?.beginCoordinateEntry(owner)) return false;
      coordinateOwner = owner;
      return true;
    },
    clearCoordinatePreview(owner) {
      if (owner !== coordinateOwner) return;
      coordinates = [];
      previewLayer.removeAll();
    },
    endCoordinateEntry(owner) {
      if (owner !== coordinateOwner) return;
      coordinates = [];
      previewLayer.removeAll();
      coordinateOwner = null;
      sketch?.endCoordinateEntry(owner);
    },
    previewCoordinates: (owner, batch) => coordinateBatch(owner, batch, false),
    addCoordinates: (owner, batch) => coordinateBatch(owner, batch, true),
    destroy() {
      alive = false;
      rendering.destroy();
      display.destroy();
      detachBasemap();
      void Promise.resolve(sketch?.destroy())
        .catch(() => {})
        .finally(() => view.destroy());
    },
  };
}
