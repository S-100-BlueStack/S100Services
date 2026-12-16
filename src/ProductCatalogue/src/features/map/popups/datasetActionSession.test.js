import assert from "node:assert/strict";
import test from "node:test";
import { createDatasetActionSession } from "./datasetActionSession.js";

const name = "102DK00TEST";
const status = (names, owner = name) => ({
  success: true,
  data: {
    Data: {
      ActionSnapshot: "observed-surface",
      DatasetName: owner,
      Status: "ReadyForDistribution",
      AvailableActions: names,
    },
  },
});

test("standalone actions are exact-owner server commands and refresh invalidates stale eligibility", async () => {
  const calls = [];
  let response = status(["Publish", "Hold"]);
  let finish;
  const session = createDatasetActionSession({
    datasetName: name,
    specification: "S-102",
    request: async (path, options) => {
      if (path.startsWith("jobs?")) return { success: true, status: 200, data: [] };
      calls.push([path, options.method]);
      if (path.includes("/status")) return response;
      response = status([]);
      return {
        success: true,
        status: 202,
        data: {
          jobId: "71ccb411-30f7-4b58-bb85-4af5f6c9872a",
          datasetName: name,
          productSpecification: "S-102",
        },
      };
    },
  });
  assert.equal(session.available("Publish"), false);
  await session.refresh();
  assert.equal(session.available("Publish"), true);
  response = new Promise((resolve) => {
    finish = resolve;
  });
  const pending = session.refresh();
  assert.equal(session.available("Publish"), false);
  assert.equal(await session.invoke("Publish"), false);
  finish(status(["Publish"]));
  await pending;
  assert.equal(await session.invoke("Publish"), true);
  assert.deepEqual(calls[2], [`datasets/${name}/publications?productSpecification=S-102`, "POST"]);
  assert.equal(session.available("Publish"), false);
  session.destroy();
});

test("missing arrays and mismatched resource identities fail closed", async () => {
  for (const response of [
    status(undefined),
    status(["Hold"], "OTHER"),
    status(["Unsupported"]),
    { success: false },
  ]) {
    const session = createDatasetActionSession({
      datasetName: name,
      specification: "S-102",
      request: async () => response,
    });
    await session.refresh();
    assert.equal(session.available("Hold"), false);
    assert.equal(session.available("Publish"), false);
    session.destroy();
  }
});

test("S-102 retains its standalone hold and release endpoints", async () => {
  const calls = [];
  let response = status(["Hold"]);
  const session = createDatasetActionSession({
    datasetName: name,
    specification: "S-102",
    request: async (path, options) => {
      if (path.includes("/status")) return response;
      if (path.startsWith("jobs?")) return { success: true, status: 200, data: [] };
      calls.push([path, options.method]);
      response = status(options.method === "PUT" ? ["Release"] : ["Hold"]);
      return { success: true };
    },
  });
  await session.refresh();
  assert.equal(await session.invoke("Hold"), true);
  assert.equal(await session.invoke("Release"), true);
  assert.deepEqual(calls, [
    [`products/${name}/hold?productSpecification=S-102`, "PUT"],
    [`products/${name}/hold?productSpecification=S-102`, "DELETE"],
  ]);
  session.destroy();
});

test("standalone action session cannot dispatch ENC member holds", async () => {
  for (const specification of ["S-101", "S-57"]) {
    const session = createDatasetActionSession({
      datasetName: name,
      specification,
      request: async () => {
        throw new Error("Unexpected request");
      },
    });
    assert.equal(await session.refresh(), false);
    assert.equal(await session.invoke("Hold"), false);
    session.destroy();
  }
});

test("export and cataloguing use only API-advertised standalone actions", async () => {
  const calls = [];
  let response = status(["Export"]);
  const session = createDatasetActionSession({
    datasetName: name,
    specification: "S-102",
    request: async (path, options) => {
      if (path.includes("/status")) return response;
      // Job discovery is a read, not one of the mutations under test.
      if (path.startsWith("jobs?") && options.method === "GET")
        return { success: true, status: 200, data: [] };
      calls.push([path, options.method]);
      if (path.startsWith("catalogue/"))
        assert.equal(options.headers["X-Action-Snapshot"], "observed-surface");
      if (path.includes("/exports"))
        assert.equal(options.headers?.["X-Action-Snapshot"], undefined);
      response = status(path.includes("/exports") ? ["CatalogueDataset"] : []);
      return { success: true };
    },
  });
  await session.refresh();
  assert.equal(await session.invoke("CatalogueDataset"), false);
  assert.equal(await session.invoke("Export"), true);
  assert.equal(await session.invoke("CatalogueDataset"), true);
  assert.deepEqual(calls, [
    [`datasets/${name}/exports?productSpecification=S-102`, "POST"],
    [`catalogue/${name}?productSpecification=S-102`, "POST"],
  ]);
  session.destroy();
});
