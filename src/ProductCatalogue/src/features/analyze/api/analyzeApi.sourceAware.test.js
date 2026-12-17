import { createWorkspaceWorkUnitService } from "../../products/services/workspaceWorkUnitService.js";
import assert from "node:assert/strict";
import test from "node:test";

import { fetchAnalyzeProducts } from "./analyzeApi.js";
import { createDataSourceRegistry } from "../../dataSources/config/dataSourceRegistry.js";
import { createWorkspaceProductService } from "../../products/services/workspaceProductService.js";
import {
  createCompatibilityWorkspaceProductContext,
  createWorkspaceProductContext,
} from "../../products/domain/productContext.js";

const unavailableContent = {
  history: {
    visible: true,
    implemented: false,
    loaderId: null,
    availabilityReason: "History unavailable",
  },
  icEncReports: {
    visible: true,
    implemented: false,
    loaderId: null,
    availabilityReason: "Reports unavailable",
  },
  internalValidation: {
    visible: true,
    implemented: false,
    loaderId: null,
    availabilityReason: "Validation unavailable",
  },
};

function resolved(product) {
  return { status: "resolved", product, providerErrors: [] };
}

function mockContext(sourceId, label, datasetName, productType) {
  return createWorkspaceProductContext({
    sourceId,
    sourceLabel: label,
    productKey: datasetName,
    datasetName,
    productType,
    capabilities: { analyze: true, history: true, icEncReports: true, internalValidation: true },
    contentConfiguration: unavailableContent,
    data: {
      attributes: { datasetName, status: "MockStatus", displayScale: 25000 },
      feature: {
        type: "Feature",
        properties: { datasetName },
        geometry: { type: "Point", coordinates: [10, 56] },
      },
    },
  });
}

test("compatibility Analyze keeps the existing AOI endpoint", async () => {
  const calls = [];
  const product = createCompatibilityWorkspaceProductContext("AOI-1");
  const [result] = await fetchAnalyzeProducts(["AOI-1"], {
    workspaceProductService: { resolveProduct: async () => resolved(product) },
    get: async (...args) => {
      calls.push(args);
      return { Data: { Name: "AOI-1", Geometry: { rings: [] }, Status: 4 } };
    },
  });
  assert.equal(calls[0][0], "products/AOI-1/aoi");
  assert.equal(result.workspaceLoadState, "loaded");
  assert.ok(result.aoiGeometry);
});

test("compatibility Analyze API failure returns truthful failed Product without synthetic content", async () => {
  const product = createCompatibilityWorkspaceProductContext("AOI-FAILED");
  const [result] = await fetchAnalyzeProducts(["AOI-FAILED"], {
    workspaceProductService: { resolveProduct: async () => resolved(product) },
    get: async () => {
      throw new Error("Analyze backend unavailable");
    },
  });

  assert.equal(result.workspaceLoadState, "failed");
  assert.equal(result.datasetName, "AOI-FAILED");
  assert.equal(result.sourceId, product.sourceId);
  assert.equal(result.productKey, product.productKey);
  assert.equal(result.productContext, product);
  assert.equal(result.loadError, "Analyze backend unavailable");
  assert.equal(result.aoiGeometry, null);
  assert.equal(result.sourceFeature, null);
  assert.equal(result.status, null);
  assert.equal(result.edition, null);
  assert.equal(result.update, null);
  assert.equal(result.issueDate, null);
  assert.equal(result.errorMessage, "");
  assert.equal(result.xml, null);
  assert.deepEqual(result.internalValidationReports, []);
  assert.equal(result.raw, null);
  assert.equal(result.isMock, false);
});

test("mixed compatibility Analyze failure preserves successful Product independently", async () => {
  const contexts = new Map([
    ["AOI-GOOD", createCompatibilityWorkspaceProductContext("AOI-GOOD")],
    ["AOI-BROKEN", createCompatibilityWorkspaceProductContext("AOI-BROKEN")],
  ]);
  const results = await fetchAnalyzeProducts([...contexts.keys()], {
    workspaceProductService: { resolveProduct: async (name) => resolved(contexts.get(name)) },
    get: async (endpoint) => {
      if (endpoint.includes("AOI-BROKEN")) {
        throw new Error("Backend failed for AOI-BROKEN");
      }

      return {
        Data: {
          Name: "AOI-GOOD",
          Geometry: {
            rings: [
              [
                [10, 56],
                [11, 56],
                [10, 56],
              ],
            ],
          },
          Status: 4,
          Xml: "<Report />",
        },
      };
    },
  });

  assert.equal(results[0].workspaceLoadState, "loaded");
  assert.ok(results[0].aoiGeometry);
  assert.equal(results[0].status, 4);
  assert.equal(results[0].xml, "<Report />");

  assert.equal(results[1].workspaceLoadState, "failed");
  assert.equal(results[1].loadError, "Backend failed for AOI-BROKEN");
  assert.equal(results[1].aoiGeometry, null);
  assert.equal(results[1].status, null);
  assert.equal(results[1].xml, null);
});

test("Paper Charts and S-102 use source-owned geometry without compatibility requests or fabricated content", async () => {
  const contexts = new Map([
    ["PAPER-1", mockContext("paper-charts", "Paper Charts", "PAPER-1", "paper-chart")],
    ["S102-1", mockContext("s102", "S-102", "S102-1", "s102-product")],
  ]);
  let getCalls = 0;
  const workspaceProductService = { resolveProduct: async (name) => resolved(contexts.get(name)) };
  const results = await fetchAnalyzeProducts([...contexts.keys()], {
    workspaceProductService,
    workspaceWorkUnitService: createWorkspaceWorkUnitService({
      registry: createDataSourceRegistry({ isDevelopment: true }),
      productService: workspaceProductService,
    }),
    get: async () => {
      getCalls += 1;
      throw new Error("must not be called");
    },
  });
  assert.equal(getCalls, 0);
  for (const result of results) {
    assert.equal(result.workspaceLoadState, "loaded");
    assert.ok(result.sourceFeature?.geometry);
    assert.equal(result.aoiGeometry, null);
    assert.equal(result.xml, null);
    assert.deepEqual(result.internalValidationReports, []);
    assert.equal(result.isMock, false);
    assert.equal(result.contentAvailability.history.implemented, false);
  }
});

test("mixed Analyze returns local failed Product without dropping successful Products", async () => {
  const paper = mockContext("paper-charts", "Paper Charts", "PAPER-1", "paper-chart");
  const results = await fetchAnalyzeProducts(["PAPER-1", "BROKEN"], {
    workspaceProductService: {
      resolveProduct: async (name) =>
        name === "PAPER-1"
          ? resolved(paper)
          : { status: "failed", product: null, error: "Provider failed" },
    },
    get: async () => {
      throw new Error("must not be called");
    },
  });
  assert.equal(results[0].workspaceLoadState, "loaded");
  assert.equal(results[1].workspaceLoadState, "failed");
  assert.equal(results[1].loadError, "Provider failed");
});

function createIdentityWorkspaceService() {
  const registry = createDataSourceRegistry({ isDevelopment: true });
  return createWorkspaceProductService({
    registry,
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
          displayScale: 25000,
        },
      }));
      return {
        products: features.map((feature) => feature.properties),
        layers: [{ data: { type: "FeatureCollection", features } }],
      };
    },
  });
}

test("Analyze resolves S-102 by authoritative datasetName and mixed routes keep source identity", async () => {
  const workspaceProductService = createIdentityWorkspaceService();
  await workspaceProductService.loadCatalog();
  const calls = [];
  const get = async (endpoint) => {
    calls.push(endpoint);
    if (endpoint.endsWith("/history")) return { Data: [] };
    return {
      Data: {
        DatasetName: "101DK0041149E",
        Geometry: { rings: [] },
        Status: 4,
      },
    };
  };

  const [s102Only] = await fetchAnalyzeProducts(["102DK0041149E"], {
    workspaceWorkUnitService: {
      resolveWorkUnit: (name) => workspaceProductService.resolveProduct(name),
    },
    get,
  });
  assert.equal(calls.length, 0);
  assert.equal(s102Only.datasetName, "102DK0041149E");
  assert.equal(s102Only.sourceId, "s102");
  assert.equal(s102Only.productType, "s102-product");
  assert.equal(s102Only.productContext.sourceId, "s102");
  assert.equal(s102Only.sourceFeature.properties.datasetName, "102DK0041149E");

  const mixed = await fetchAnalyzeProducts(["101DK0041149E", "102DK0041149E"], {
    workspaceWorkUnitService: {
      resolveWorkUnit: (name) => workspaceProductService.resolveProduct(name),
    },
    get,
  });
  assert.deepEqual(calls, ["products/101DK0041149E", "artifact/101DK0041149E/history"]);
  assert.deepEqual(
    mixed.map((product) => [product.datasetName, product.sourceId]),
    [
      ["101DK0041149E", "s101"],
      ["102DK0041149E", "s102"],
    ]
  );
});
