import { createWorkspaceWorkUnitService } from "../../products/services/workspaceWorkUnitService.js";
import assert from "node:assert/strict";
import test from "node:test";

import { REVIEW_PRODUCT_LOAD_STATE, loadReviewHistories } from "./reviewHistoryLoader.js";
import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import { createWorkspaceProductService } from "../../products/services/workspaceProductService.js";

function context(sourceId, datasetName) {
  return { sourceId, sourceLabel: sourceId, datasetName, productType: `${sourceId}-product` };
}

test("compatibility History remains loaded while mock History is unavailable", async () => {
  const contexts = new Map([
    ["AOI-1", context("compatibility-aoi", "AOI-1")],
    ["PAPER-1", context("paper-charts", "PAPER-1")],
    ["S102-1", context("s102", "S102-1")],
  ]);
  const historyCalls = [];
  const workspaceProductService = {
    resolveProduct: async (name) => ({ status: "resolved", product: contexts.get(name) }),
  };
  const results = await loadReviewHistories([...contexts.keys()], {
    workspaceProductService,
    workspaceWorkUnitService: createWorkspaceWorkUnitService({
      registry: createDataSourceRegistry({ isDevelopment: true }),
      productService: workspaceProductService,
    }),
    fetchHistory: async (name, options) => {
      historyCalls.push([name, options.productContext.sourceId]);
      return {
        endpointAvailable: options.productContext.sourceId === "compatibility-aoi",
        events: [],
      };
    },
  });
  assert.deepEqual(
    results.map((item) => item.loadState),
    [
      REVIEW_PRODUCT_LOAD_STATE.LOADED,
      REVIEW_PRODUCT_LOAD_STATE.UNAVAILABLE,
      REVIEW_PRODUCT_LOAD_STATE.UNAVAILABLE,
    ]
  );
  assert.deepEqual(
    historyCalls.map((call) => call[1]),
    ["compatibility-aoi", "paper-charts", "s102"]
  );
});

test("Review isolates failed Product resolution from other columns", async () => {
  const results = await loadReviewHistories(["AOI-1", "BROKEN"], {
    workspaceProductService: {
      resolveProduct: async (name) =>
        name === "BROKEN"
          ? { status: "failed", error: "Provider failed" }
          : { status: "resolved", product: context("compatibility-aoi", name) },
    },
    fetchHistory: async () => ({ endpointAvailable: true, events: [] }),
  });
  assert.equal(results[0].loadState, REVIEW_PRODUCT_LOAD_STATE.LOADED);
  assert.equal(results[1].loadState, REVIEW_PRODUCT_LOAD_STATE.FAILED);
  assert.equal(results[1].error, "Provider failed");
});

function createIdentityWorkspaceService() {
  const registry = createDataSourceRegistry({ isDevelopment: true });
  // This fixture exercises ordinary source-aware Products. Package ownership has
  // separate complete-mapping tests rather than incomplete legacy AOI stubs.
  const definitions = registry.definitions.map((source) => ({
    ...source,
    workUnit: null,
    workspace: { ...source.workspace, workUnitSourceId: null },
  }));
  const ordinaryRegistry = {
    ...registry,
    definitions,
    byId: new Map(definitions.map((source) => [source.id, source])),
  };
  const service = createWorkspaceProductService({
    registry: ordinaryRegistry,
    loadTargetedProduct: async (datasetName) => ({
      success: true,
      data: {
        Data: {
          Geometry: { x: 10, y: 56 },
          Attributes: { DatasetName: datasetName, ProductSpecification: "S101" },
        },
      },
    }),
    loadCompatibilityCatalog: async () => ({
      Data: [{ name: "1149E", datasetName: "101DK0041149E" }],
    }),
    loadSource: async (source) => {
      if (source.id === "s101") return [{ datasetName: "101DK0041149E", productName: "1149E" }];
      if (source.id === "paper-charts" || source.id === "s57") {
        return [];
      }
      return [{ datasetName: "102DK0041149E", productName: "1149E" }];
    },
    normalizeSource: (entries, source) => {
      const products =
        source.workspace.resolution === "targeted-product-aoi"
          ? entries.map((entry) => ({
              datasetName: entry.Attributes.DatasetName,
              productName: "1149E",
            }))
          : entries;
      const features = products.map((entry) => ({
        type: "Feature",
        geometry: { type: "Point", coordinates: [10, 56] },
        properties: {
          sourceId: source.id,
          sourceLabel: source.label,
          productType: source.productType,
          productKey: `${source.id}:1149E`,
          datasetName: entry.datasetName,
          productName: entry.productName,
          status: "Available",
        },
      }));
      return {
        products: features.map((feature) => feature.properties),
        layers: [{ data: { type: "FeatureCollection", features } }],
      };
    },
  });
  return {
    service,
    workUnitService: createWorkspaceWorkUnitService({
      registry: ordinaryRegistry,
      productService: service,
    }),
  };
}

test("Review resolves same visible Product name independently by datasetName", async () => {
  const { service: workspaceProductService, workUnitService: workspaceWorkUnitService } =
    createIdentityWorkspaceService();
  await workspaceProductService.loadCatalog();
  const historyCalls = [];
  const results = await loadReviewHistories(["101DK0041149E", "102DK0041149E"], {
    workspaceProductService,
    workspaceWorkUnitService,
    fetchArtifacts: async () => [],
    fetchHistory: async (datasetName, { productContext }) => {
      historyCalls.push([datasetName, productContext.sourceId]);
      return {
        endpointAvailable: productContext.sourceId === "s101",
        availabilityReason: productContext.sourceId === "s101" ? null : "History unavailable",
        events: [],
      };
    },
  });

  assert.deepEqual(
    historyCalls.toSorted(([left], [right]) => left.localeCompare(right)),
    [
      ["101DK0041149E", "s101"],
      ["102DK0041149E", "s102"],
    ]
  );
  assert.deepEqual(
    results.map((product) => [product.datasetName, product.sourceId, product.loadState]),
    [
      ["101DK0041149E", "s101", REVIEW_PRODUCT_LOAD_STATE.LOADED],
      ["102DK0041149E", "s102", REVIEW_PRODUCT_LOAD_STATE.UNAVAILABLE],
    ]
  );
});
