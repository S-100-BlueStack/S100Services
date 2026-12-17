import assert from "node:assert/strict";
import test from "node:test";

import {
  packageStatusColorConfig,
  statusColorConfig,
} from "../../../shared/config/colorsConfig.js";
import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import {
  lifecyclePackageStatus,
  packageLifecycleLabel,
} from "../../dataSources/domain/packageLifecycle.js";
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
  const observation = {
    lifecycleStatus: value,
    packageStatus: lifecyclePackageStatus(value, false),
  };
  return {
    layer: { appSourceDefinition: source },
    attributes: {
      packageLifecycleLabel: packageLifecycleLabel(observation),
      workUnitStatus: observation,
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

test("S-102 header tones follow canonical package lifecycle and remain header-only", () => {
  for (const [status, group] of [
    ["Idle", 0],
    ["Exporting", 9],
    ["Error", 4],
    ["ReadyForDistribution", 2],
    ["InTransit", 3],
    ["Rejected", 7],
    ["Future", undefined],
  ]) {
    const graphic = bathymetricSurfaceGraphic(status);
    const header = packageStatusColorConfig[group]?.header;
    assert.deepEqual(resolveGraphicStatusPresentation(graphic), {
      isPackage: false,
      status: null,
      label: packageLifecycleLabel(graphic.attributes.workUnitStatus),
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
