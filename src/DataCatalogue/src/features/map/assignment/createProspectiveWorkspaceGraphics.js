import Graphic from "@arcgis/core/Graphic.js";
import FeatureLayer from "@arcgis/core/layers/FeatureLayer.js";
import Polygon from "@arcgis/core/geometry/Polygon.js";
import GraphicsLayer from "@arcgis/core/layers/GraphicsLayer.js";
import * as projectOperator from "@arcgis/core/geometry/operators/projectOperator.js";
import * as simplifyOperator from "@arcgis/core/geometry/operators/simplifyOperator.js";
import { normalizePreviewPolygon } from "../../../shared/api/bindingPreview.js";
import { createMapLabelLayers } from "../labels/createMapLabelLayers.js";
import { assertDisplayablePackageGeometry } from "../packages/packageGeometryDisplay.js";
import { createProspectiveWorkspaceOverlay } from "./createProspectiveWorkspaceOverlay.js";
import { PROSPECTIVE_WORKSPACE_SYMBOL } from "./prospectiveWorkspaceSymbol.js";

export const PROSPECTIVE_LAYER_ID = "data-catalogue-assignment-prospective-workspaces";

export function createProspectiveWorkspaceGraphics({ map, view, onFailure }) {
  const layer = new GraphicsLayer({
    id: PROSPECTIVE_LAYER_ID,
    title: "Expected Workspace matches",
    popupEnabled: false,
  });
  // Install below the saved Workspace layer so its solid outline stays legible.
  map.add(layer);
  const labels = createMapLabelLayers({
    map,
    FeatureLayer,
    Graphic,
    kind: "prospectiveWorkspace",
    color: PROSPECTIVE_WORKSPACE_SYMBOL.outline.color,
  });
  let projectionReady;
  return createProspectiveWorkspaceOverlay({
    layer,
    labels,
    onFailure,
    detach: () => map.remove(layer),
    async prepare(pipelineId, workspace, signal) {
      await view.when();
      signal.throwIfAborted();
      const { geometry } = workspace;
      let polygon = geometry.curveRings
        ? new Polygon({
            curveRings: geometry.curveRings,
            spatialReference: geometry.spatialReference,
          })
        : Polygon.fromJSON(geometry);
      if (!polygon?.spatialReference) throw new Error("Preview polygon has no usable reference.");
      if (!polygon.spatialReference.equals(view.spatialReference)) {
        // ArcGIS projection densifies native curve segments.
        if (geometry.curveRings) throw new Error("The preview curve requires lossy projection.");
        if (!projectOperator.projectIsLoaded()) {
          projectionReady ??= projectOperator.projectLoad().catch((error) => {
            projectionReady = null;
            throw error;
          });
          await projectionReady;
          signal.throwIfAborted();
        }
        polygon = projectOperator.projectExecute(polygon, view.spatialReference);
      }
      assertDisplayablePackageGeometry(polygon);
      const normalized = normalizePreviewPolygon(
        geometry.curveRings
          ? {
              curveRings: polygon.curveRings,
              spatialReference: polygon.spatialReference.toJSON(),
            }
          : polygon.toJSON()
      );
      if (
        polygon.type !== "polygon" ||
        (geometry.curveRings
          ? JSON.stringify(normalized) !== JSON.stringify(geometry)
          : normalized.rings?.length !== geometry.rings.length) ||
        !simplifyOperator.simplifyIsSimple(polygon)
      ) {
        throw new Error("Preview polygon cannot be displayed faithfully.");
      }
      return new Graphic({
        geometry: polygon,
        symbol: PROSPECTIVE_WORKSPACE_SYMBOL,
        attributes: { pipelineId, workspaceId: workspace.id },
      });
    },
  });
}
