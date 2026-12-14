import assert from "node:assert/strict";
import test from "node:test";
import { createDatasetActionSession } from "./datasetActionSession.js";

const name = "102DK00TEST";
const status = (names, owner = name) => ({ success: true, data: { Data: { DatasetName: owner, Status: "ReadyForDistribution", AvailableActions: names } } });

test("standalone actions are exact-owner server commands and refresh invalidates stale eligibility", async () => {
  const calls = [];
  let response = status(["Publish", "Hold"]);
  let finish;
  const session = createDatasetActionSession({ datasetName: name, specification: "S-102", request: async (path, options) => {
    calls.push([path, options.method]);
    if (path.includes("/status")) return response;
    response = status([]);
    return { success: true };
  } });
  assert.equal(session.available("Publish"), false);
  await session.refresh();
  assert.equal(session.available("Publish"), true);
  response = new Promise((resolve) => { finish = resolve; });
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
  for (const response of [status(undefined), status(["Hold"], "OTHER"), status(["Unsupported"]), { success: false }]) {
    const session = createDatasetActionSession({ datasetName: name, specification: "S-102", request: async () => response });
    await session.refresh();
    assert.equal(session.available("Hold"), false);
    assert.equal(session.available("Publish"), false);
    session.destroy();
  }
});
