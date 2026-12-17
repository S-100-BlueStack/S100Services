import assert from "node:assert/strict";
import test from "node:test";
import { startPackageMapPopupRefresh } from "./packageMapPopupRefresh.js";
import { createSourceStatusRefreshCoordinator } from "../../dataSources/services/sourceStatusRefreshCoordinator.js";

test("popup pulse coalesces with source requests and suppresses hidden or retired sessions", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout", "Date"] });
  const calls = [];
  const documentRef = { hidden: false };
  let current = true;
  const coordinator = createSourceStatusRefreshCoordinator({
    dataSourceController: {
      getState: () => ({ enabled: true, requestedEnabled: true, loading: false }),
      refreshProductStatus: async (...args) => {
        calls.push(args);
        return { success: true };
      },
    },
  });
  const observation = { sourceId: "s102", datasetName: "CELL" };
  const stop = startPackageMapPopupRefresh({
    ...observation,
    isCurrent: () => current,
    request: coordinator.request,
    documentRef,
  });
  t.after(() => {
    stop();
    coordinator.destroy();
  });
  const settle = () => new Promise((resolve) => setImmediate(resolve));
  await coordinator.request(observation);
  await settle();
  assert.deepEqual(calls, [["s102", "CELL"]]);
  documentRef.hidden = true;
  t.mock.timers.tick(30_000);
  await settle();
  assert.equal(calls.length, 1);
  documentRef.hidden = false;
  t.mock.timers.tick(30_000);
  await settle();
  assert.equal(calls.length, 2);
  current = false;
  t.mock.timers.tick(30_000);
  await settle();
  assert.equal(calls.length, 2);
});
