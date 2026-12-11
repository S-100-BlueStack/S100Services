import assert from "node:assert/strict";
import test from "node:test";

import {
  packageStatusColorConfig,
  statusColorConfig,
} from "../../../shared/config/colorsConfig.js";
import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import { readBathymetricSurfaceStatus } from "../../dataSources/domain/bathymetricSurfaceStatus.js";
import { WORK_UNIT_PACKAGE_STATUS_SYMBOLIZATION } from "./correctionSymbolResolver.js";
import { resolveGraphicStatusPresentation } from "./graphicStatusPresentation.js";

function packageGraphic(status, representativeStatus = 15) {
  return {
    layer: { appSymbolization: WORK_UNIT_PACKAGE_STATUS_SYMBOLIZATION },
    attributes: {
      status: representativeStatus,
      workUnitStatus: { packageStatus: status },
    },
  };
}

test("Package marker, popup header and overlap picker use the aggregate backend status", () => {
  const presentation = resolveGraphicStatusPresentation(packageGraphic(2));
  assert.equal(presentation.isPackage, true);
  assert.equal(presentation.status, 2);
  assert.equal(presentation.label, "Ready");
  assert.deepEqual(presentation.colors, packageStatusColorConfig[2]);
  assert.notEqual(presentation.colors?.outline, statusColorConfig[15].outline);
});

test("Package presentation doesn't infer Idle or a member status when aggregate state is unknown", () => {
  const presentation = resolveGraphicStatusPresentation(packageGraphic(undefined, 15));
  assert.equal(presentation.isPackage, true);
  assert.equal(presentation.status, undefined);
  assert.equal(presentation.label, "Unknown");
  assert.equal(presentation.colors, null);
});

test("Ordinary Product presentation continues to use ProductState and its color", () => {
  const presentation = resolveGraphicStatusPresentation({
    attributes: { status: 15, workUnitStatus: { packageStatus: 2 } },
    layer: {},
  });
  assert.equal(presentation.isPackage, false);
  assert.equal(presentation.status, 15);
  assert.equal(presentation.label, null);
  assert.deepEqual(presentation.colors, statusColorConfig[15]);
});

function bathymetricSurfaceGraphic(value) {
  const registry = createDataSourceRegistry({ env: { VITE_ENABLE_S102: "true" } });
  const source = registry.byId.get("s102");
  const { status, label } = readBathymetricSurfaceStatus(value);
  return {
    layer: { appSourceDefinition: source },
    attributes: {
      bathymetricSurfaceStatus: status,
      bathymetricSurfaceStatusLabel: label,
      status: 15,
      workUnitStatus: { packageStatus: 4 },
    },
  };
}

test("S-102 Idle uses the ENC Idle header tone without supplying an outline color", () => {
  const presentation = resolveGraphicStatusPresentation(bathymetricSurfaceGraphic("Idle"));
  assert.deepEqual(presentation, {
    isPackage: false,
    status: null,
    label: "Idle",
    colors: { header: resolveGraphicStatusPresentation(packageGraphic(0)).colors.header },
  });
});

test("S-102 header tones follow external state changes and keep their original labels", () => {
  const graphic = bathymetricSurfaceGraphic("Idle");
  for (const [status, header] of [
    ["Idle", statusColorConfig[1].header],
    ["Exporting", statusColorConfig[9].header],
    ["Error", statusColorConfig[15].header],
    ["ReadyForDistribution", statusColorConfig[11].header],
    ["Sending", statusColorConfig[6].header],
    ["Submitted", statusColorConfig[6].header],
    ["DeliveryNeedsReview", packageStatusColorConfig[5].header],
    ["Unknown", null],
  ]) {
    const state = readBathymetricSurfaceStatus(status);
    graphic.attributes.bathymetricSurfaceStatus = state.status;
    graphic.attributes.bathymetricSurfaceStatusLabel = state.label;
    assert.deepEqual(resolveGraphicStatusPresentation(graphic), {
      isPackage: false,
      status: null,
      label: state.label,
      colors: header ? { header } : null,
    });
  }
});

test("label-only sources without a header tone keep the existing neutral presentation", () => {
  assert.deepEqual(
    resolveGraphicStatusPresentation({
      layer: { appSourceDefinition: { statusLabelField: "externalLabel" } },
      attributes: { externalLabel: "Idle", status: 15 },
    }),
    { isPackage: false, status: null, label: "Idle", colors: null }
  );
});
