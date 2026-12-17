import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { runInNewContext } from "node:vm";

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((resolvePromise, rejectPromise) => {
    resolve = resolvePromise;
    reject = rejectPromise;
  });
  return { promise, resolve, reject };
}

async function createHarness() {
  const source = await readFile(new URL("dashboardPage.js", import.meta.url), "utf8");
  const historyRequests = [];
  const notices = [];
  // Run the original History controller; only its imported service and DOM-render boundaries are mocked.
  const controller = runInNewContext(
    source
      .replace(/^import[\s\S]*?from "[^"]+";\r?\n/gm, "")
      .replace("export function", "function") +
      "\n({ openDashboardHistory, closeDashboardHistory, getState: () => dashboardHistoryState });",
    {
      Error,
      createDefaultDashboardFilters: () => ({}),
      fetchDashboardProductHistory(datasetName) {
        const request = deferred();
        historyRequests.push({ datasetName, ...request });
        return request.promise;
      },
      noticeError: (...args) => notices.push(args),
    }
  );

  return { ...controller, historyRequests, notices };
}

function historyFor(datasetName) {
  return { datasetName, events: [], endpointAvailable: true };
}

test("a failed History request can be retried on a later user open", async () => {
  const h = await createHarness();
  const first = h.openDashboardHistory("A");
  assert.equal(h.historyRequests.length, 1);
  h.historyRequests[0].reject(new Error("History unavailable"));
  await first;
  assert.equal(h.getState().error.message, "History unavailable");
  assert.equal(h.notices.length, 1);
  h.closeDashboardHistory();
  const second = h.openDashboardHistory("A");
  assert.equal(h.historyRequests.length, 2);
  h.historyRequests[1].resolve(historyFor("A"));
  await second;
  assert.equal(h.getState().history.datasetName, "A");
  assert.equal(h.getState().error, null);
});

test("latest History selection wins without a lookup request", async () => {
  const h = await createHarness();
  const first = h.openDashboardHistory("A");
  const second = h.openDashboardHistory("B");
  assert.deepEqual(
    h.historyRequests.map(({ datasetName }) => datasetName),
    ["A", "B"]
  );
  h.historyRequests[1].resolve(historyFor("B"));
  await second;
  h.historyRequests[0].resolve(historyFor("A"));
  await first;
  assert.equal(h.getState().history.datasetName, "B");
});

test("closing or changing selection while History is pending suppresses stale results and notices", async () => {
  const h = await createHarness();
  const first = h.openDashboardHistory("A");
  const second = h.openDashboardHistory("B");
  h.historyRequests[0].reject(new Error("Stale A failure"));
  await first;
  assert.equal(h.getState().datasetName, "B");
  assert.equal(h.notices.length, 0);
  h.closeDashboardHistory();
  h.historyRequests[1].resolve(historyFor("B"));
  await second;
  assert.equal(h.getState().isOpen, false);
  assert.equal(h.getState().history, null);
  assert.equal(h.notices.length, 0);
});
