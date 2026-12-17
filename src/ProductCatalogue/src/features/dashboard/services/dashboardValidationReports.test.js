import assert from "node:assert/strict";
import test from "node:test";
import { fetchDashboardValidationReports } from "./dashboardValidationReports.js";

const name = "Harbour primary";
const context = {
  datasetName: name,
  contentConfiguration: {
    internalValidation: { implemented: true, loaderId: "electronic-artifacts" },
    icEncReports: { implemented: true, loaderId: "electronic-artifacts" },
  },
  data: { attributes: { productSpecification: 101 } },
};
const artifact = (id, overrides = {}) => ({
  id,
  trackId: `track-${id}`,
  datasetName: name,
  productSpecification: "S101",
  kind: "ValidationReport",
  fileName: `${id}.xml`,
  url: `https://example.invalid/artifacts/${id}`,
  ...overrides,
});
function harness(products = [artifact("a"), artifact("b")], { resolution = null } = {}) {
  const calls = [];
  const params = {
    resolveProduct: async (value) => {
      calls.push(["resolve", value]);
      return resolution ?? { status: "resolved", product: context };
    },
    fetchArtifacts: async (value, options) => {
      calls.push(["artifacts", value, options.productContext]);
      return products;
    },
  };
  return { params, calls };
}

test("on-demand Dashboard validation returns all files with matching Product/specification ownership", async () => {
  const h = harness([
    artifact("a"),
    artifact("b"),
    artifact("foreign", { datasetName: "Other Product" }),
    artifact("wrong-spec", { productSpecification: "S57" }),
  ]);
  const result = await fetchDashboardValidationReports(name, h.params);
  assert.deepEqual(
    result.reports.map((report) => report.id),
    ["a", "b"]
  );
  assert.equal(result.hasUnattributedArtifacts, false);
  assert.deepEqual(
    h.calls.map(([type]) => type),
    ["resolve", "artifacts"]
  );
  assert.equal(h.calls[1][2], context);
});

test("unknown, unsupported and contradictory Product contexts fail closed without fetching artifacts", async () => {
  for (const resolution of [
    { status: "not-found", product: null },
    { status: "resolved", product: { ...context, datasetName: "Different" } },
    { status: "resolved", product: { ...context, contentConfiguration: null } },
  ]) {
    const h = harness([], { resolution });
    await assert.rejects(fetchDashboardValidationReports(name, h.params));
    assert.equal(h.calls.filter(([type]) => type === "artifacts").length, 0);
  }
});

test("conflicting artifact ownership never yields a download link", async () => {
  const h = harness([
    artifact("same", { trackId: "shared" }),
    artifact("other", { trackId: "shared", datasetName: "Another Product" }),
  ]);
  const result = await fetchDashboardValidationReports(name, h.params);
  assert.deepEqual(result.reports, []);
  assert.equal(result.hasUnattributedArtifacts, true);
});

test("Dashboard IC-ENC lookup uses explicit artifact kinds rather than filenames and does not leak internal validation", async () => {
  const h = harness([
    artifact("ic-enc", { kind: "IcEncReport" }),
    artifact("validation", { fileName: "IC-ENC Accepted.pdf", kind: "ValidationReport" }),
    artifact("unknown", { kind: null }),
    artifact("foreign", { kind: "IcEncReport", datasetName: "Other Product" }),
  ]);
  const result = await fetchDashboardValidationReports(name, {
    ...h.params,
    reportType: "ic-enc",
  });
  assert.deepEqual(
    result.reports.map((r) => r.id),
    ["ic-enc"]
  );
  assert.equal(result.hasUnknownKinds, true);
  assert.equal(result.hasUnattributedArtifacts, false);
});

test("Dashboard IC-ENC lookup rejects missing capability and does not fetch artifacts", async () => {
  const h = harness([], {
    resolution: {
      status: "resolved",
      product: {
        ...context,
        contentConfiguration: {
          internalValidation: { implemented: true, loaderId: "electronic-artifacts" },
        },
      },
    },
  });
  await assert.rejects(
    fetchDashboardValidationReports(name, { ...h.params, reportType: "ic-enc" })
  );
  assert.equal(h.calls.filter(([type]) => type === "artifacts").length, 0);
});

test("package activity reports use the actual Product-scoped artifact endpoint and exact download route", async () => {
  const id = "11111111-1111-4111-8111-111111111111";
  const activity = {
    datasetName: name,
    packageName: name,
    productSpecification: "S-101",
    links: { history: true },
  };
  const calls = [];
  const result = await fetchDashboardValidationReports(name, {
    activity,
    reportType: "ic-enc",
    get: async (path) => {
      calls.push(path);
      return [
        { artifactId: id, candidateId: "candidate", kind: "IcEncReport", fileName: "report.zip" },
      ];
    },
    resolveProduct: () => assert.fail("Unnecessary AOI resolution"),
  });
  assert.deepEqual(calls, ["products/Harbour%20primary/artifacts"]);
  assert.equal(result.reports[0].artifact.datasetName, name);
  assert.equal(result.reports[0].artifact.candidateId, "candidate");
  assert.ok(result.reports[0].url.endsWith(`/artifacts/${id}/download`));
  assert.equal(result.reports[0].artifact.originalReportUrl, `/artifacts/${id}/download`);
  await assert.rejects(
    fetchDashboardValidationReports(name, {
      activity: { ...activity, productSpecification: "S-102" },
      get: () => assert.fail("Unsupported source"),
    }),
    /not available/
  );
});
