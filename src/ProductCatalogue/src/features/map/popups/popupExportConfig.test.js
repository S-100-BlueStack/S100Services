import assert from "node:assert/strict";
import test from "node:test";

import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import { EXPORT_TARGET } from "../../data/domain/exportTarget.js";
import { PRODUCT_CORRECTIONS_LAYER_ID } from "../config/layerDefinitions.js";
import { resolveProductContext } from "../../products/domain/productContext.js";
import { createPopupExportActions } from "./popupExportConfig.js";
import { EXPORT_TYPE, isSupportedExportAction } from "./popupExportContract.js";

function createCompatibilityContext(datasetName = "AOI-001") {
  return resolveProductContext({
    attributes: {
      layerId: PRODUCT_CORRECTIONS_LAYER_ID,
      datasetName,
    },
  });
}

function createMockContext(sourceId) {
  const source = createDataSourceRegistry({ isDevelopment: true }).byId.get(sourceId);
  const layerDefinition = source.layerDefinitions[0];
  const layer = {
    customId: layerDefinition.id,
    appSourceDefinition: source,
    appSourceId: source.id,
    appSourceLabel: source.label,
    appSourceCapabilities: source.capabilities,
    appProductType: source.productType,
    appExportConfiguration: source.exportConfiguration,
  };
  const graphic = {
    layer,
    attributes: {
      sourceId: source.id,
      productKey: `${source.id}-001`,
      datasetName: `${source.id}-001`,
      productType: source.productType,
      layerId: layerDefinition.id,
      layerKind: layerDefinition.layerKind,
    },
  };
  return resolveProductContext({ graphic });
}

test("compatibility AOI exposes one candidate command for the next version", () => {
  const context = createCompatibilityContext();
  const [candidate, other] = createPopupExportActions(context);
  assert.equal(other, undefined);
  assert.equal(candidate.presentationLabel, "S-101 Candidate");
  assert.equal(candidate.helpText, "Create the next S-101 export candidate.");
  assert.equal(candidate.backendTarget, EXPORT_TARGET.S101);
  assert.equal(candidate.operationKind, EXPORT_TYPE.CANDIDATE);
  assert.equal(isSupportedExportAction({ ...candidate, productContext: context }), true);
});

test("S-57 candidate export uses the selected source's specification and label", () => {
  const context = createMockContext("s57");
  const [candidate] = createPopupExportActions(context);
  assert.equal(candidate.helpText, "Create the next S-57 export candidate.");
  assert.equal(candidate.backendTarget, EXPORT_TARGET.S57);
});

test("Paper Charts keeps source-specific parent help and disabled Edition/Update placeholders", () => {
  const context = createMockContext("paper-charts");
  const actions = createPopupExportActions(context);

  assert.equal(context.exportConfiguration.helpText, "Paper Charts export is not available yet.");

  assert.deepEqual(
    actions.map((action) => action.label),
    ["Edition", "Update"]
  );
  for (const action of actions) {
    assert.equal(action.enabled, false);
    assert.equal(action.implemented, false);
    assert.equal(action.backendTarget, null);
    assert.equal(action.handler, null);
    assert.equal(action.displayLabel, null);
    assert.equal(action.helpText, null);
    assert.match(action.availabilityReason, /Paper Charts export is not available yet/);
  }
});

test("S-102 keeps source-specific parent help and disabled Edition/Update placeholders", () => {
  const context = createMockContext("s102");
  const actions = createPopupExportActions(context);

  assert.equal(context.exportConfiguration.helpText, "S-102 export is not available yet.");

  assert.deepEqual(
    actions.map((action) => action.label),
    ["Edition", "Update"]
  );
  for (const action of actions) {
    assert.equal(action.enabled, false);
    assert.equal(action.handler, null);
    assert.equal(action.displayLabel, null);
    assert.equal(action.helpText, null);
    assert.match(action.availabilityReason, /S-102 export is not available yet/);
  }
});

test("source without popup export configuration hides Export fail closed", () => {
  const context = Object.freeze({
    sourceId: "unknown-source",
    sourceLabel: "Unknown source",
    capabilities: Object.freeze({ popupExport: true }),
    exportConfiguration: null,
  });

  assert.deepEqual(createPopupExportActions(context), []);
});
