import { formatDashboardStatus, getDashboardStatusTone } from "../domain/dashboardStatus.js";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { runInNewContext } from "node:vm";
import {
  createDefaultDashboardFilters,
  normalizeDashboardFilters,
} from "../domain/dashboardFilters.js";

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((resolvePromise, rejectPromise) => {
    resolve = resolvePromise;
    reject = rejectPromise;
  });
  return { promise, resolve, reject };
}

function createActivity(index) {
  return {
    id: `activity-${index}`,
    datasetName: `Product ${index}`,
    links: { history: true, internalValidationReports: [], icEncReports: [] },
  };
}

function createTableViewport(rowCount, rowHeight) {
  const headerHeight = 30;
  const viewportHeight = 240;
  const maxScrollTop = Math.max(0, headerHeight + rowCount * rowHeight - viewportHeight);
  let scrollTop = 0;
  let scrollLeft = 0;
  const rows = Array.from({ length: rowCount }, (_, index) => ({
    getBoundingClientRect() {
      const top = headerHeight + index * rowHeight - scrollTop;
      return { top, bottom: top + rowHeight, height: rowHeight };
    },
  }));
  return {
    clientTop: 0,
    clientHeight: viewportHeight,
    get scrollTop() {
      return scrollTop;
    },
    set scrollTop(value) {
      scrollTop = Math.max(0, Math.min(value, maxScrollTop));
    },
    get scrollLeft() {
      return scrollLeft;
    },
    set scrollLeft(value) {
      scrollLeft = Math.max(0, Math.min(value, 300));
    },
    getBoundingClientRect: () => ({ top: 0, bottom: viewportHeight }),
    querySelector: (selector) =>
      selector === "thead th" ? { getBoundingClientRect: () => ({ bottom: headerHeight }) } : null,
    querySelectorAll: (selector) => (selector === "tbody > tr" ? rows : []),
  };
}

async function createHarness() {
  const source = await readFile(new URL("dashboardPage.js", import.meta.url), "utf8");
  const activities = Array.from({ length: 50 }, (_, index) => createActivity(index));
  const reports = [];
  const histories = [];
  const notices = [];
  const keyboard = new Map();
  let wrapper = null;
  let rowHeight = 40;
  const page = {
    isConnected: true,
    querySelector: (selector) =>
      selector === ".pc-dashboard-activity__table-wrapper" ? wrapper : null,
    replaceChildren(_header, body) {
      wrapper = body.wrapper;
    },
  };

  // Exercise the real render and panel publication boundaries. Only layout,
  // unrelated header/body content and external services need to be simulated.
  const ui = runInNewContext(
    source
      .replace(/^import[\s\S]*?from "[^"]+";\r?\n/gm, "")
      .replace("export function", "function") +
      `\ncreateHeader = () => ({});
        createBody = fixtureBody;
        ({ renderDashboardPage, openDashboardHistory, closeDashboardHistory,
           openDashboardReports, closeDashboardReports });`,
    {
      formatDashboardStatus,
      getDashboardStatusTone,
      Error,
      createDefaultDashboardFilters,
      normalizeDashboardFilters,
      DASHBOARD_DEFAULT_PAGE_SIZE: 50,
      document: {
        activeElement: null,
        getElementById: (id) => (id === "product-dashboard-page" ? page : null),
        querySelector: () => null,
        addEventListener: (type, callback) => keyboard.set(type, callback),
      },
      HTMLInputElement: class {},
      HTMLSelectElement: class {},
      HTMLButtonElement: class {},
      CSS: { escape: (value) => value },
      fixtureBody: ({ dashboard }) => ({
        wrapper: dashboard ? createTableViewport(dashboard.activities.length, rowHeight) : null,
      }),
      fetchDashboardValidationReports(datasetName, { reportType }) {
        const request = deferred();
        reports.push({ datasetName, reportType, ...request });
        return request.promise;
      },
      fetchDashboardProductHistory(datasetName) {
        const request = deferred();
        histories.push({ datasetName, ...request });
        return request.promise;
      },
      noticeError: (...args) => notices.push(args),
    }
  );
  const render = (overrides = {}) =>
    ui.renderDashboardPage({ range: {}, dashboard: { activities }, ...overrides });
  const scroll = (top, left = 0) => {
    wrapper.scrollTop = top;
    wrapper.scrollLeft = left;
  };
  const position = () => [wrapper.scrollTop, wrapper.scrollLeft];
  render();

  return {
    ...ui,
    activities,
    reports,
    histories,
    notices,
    render,
    scroll,
    position,
    viewport: () => wrapper,
    setRowHeight: (height) => {
      rowHeight = height;
    },
    escape: () => keyboard.get("keydown")({ key: "Escape" }),
  };
}

async function flush() {
  await new Promise((resolve) => setImmediate(resolve));
}

test("Validation open, success and toggle close keep the latest Activity position", async () => {
  const h = await createHarness();
  const item = h.activities[24];
  h.scroll(981, 120);
  const original = h.viewport();
  const pending = h.openDashboardReports(item, "internal");
  assert.notEqual(h.viewport(), original);
  assert.deepEqual(h.position(), [981, 120]);
  assert.equal(h.reports.length, 1);

  h.scroll(1402, 70);
  h.reports[0].resolve({ reports: [] });
  await pending;
  assert.deepEqual(h.position(), [1402, 70]);

  h.scroll(602, 220);
  await h.openDashboardReports(item, "internal");
  assert.deepEqual(h.position(), [602, 220]);
  assert.equal(h.reports.length, 1);
});

test("History success, direct IC-ENC links and Escape preserve Activity context", async () => {
  const h = await createHarness();
  h.scroll(820, 180);
  const pending = h.openDashboardHistory(h.activities[22]);
  assert.deepEqual(h.position(), [820, 180]);
  await flush();
  assert.equal(h.histories.length, 1);
  h.scroll(1280, 40);
  h.histories[0].resolve({ events: [] });
  await pending;
  assert.deepEqual(h.position(), [1280, 40]);

  await h.openDashboardReports(
    { ...h.activities[32], links: { icEncReports: [{ url: "/reports/example" }] } },
    "ic-enc"
  );
  assert.deepEqual(h.position(), [1280, 40]);
  assert.equal(h.reports.length, 0);
  h.scroll(540, 100);
  h.escape();
  assert.deepEqual(h.position(), [540, 100]);
});

test("History and report failures use the latest scroll position", async () => {
  const h = await createHarness();
  h.scroll(800, 30);
  const report = h.openDashboardReports(h.activities[20], "ic-enc");
  h.scroll(1234, 150);
  h.reports[0].reject(new Error("Report unavailable"));
  await report;
  assert.deepEqual(h.position(), [1234, 150]);

  const history = h.openDashboardHistory(h.activities[30]);
  assert.deepEqual(h.position(), [1234, 150]);
  await flush();
  h.scroll(725, 200);
  h.histories[0].reject(new Error("History unavailable"));
  await history;
  assert.deepEqual(h.position(), [725, 200]);
  assert.equal(h.notices.length, 1);
  h.closeDashboardHistory();
  assert.deepEqual(h.position(), [725, 200]);
});

test("Stale panel requests cannot replace the current Activity viewport", async () => {
  const h = await createHarness();
  const first = h.openDashboardReports(h.activities[10], "internal");
  h.scroll(405, 35);
  const second = h.openDashboardReports(h.activities[18], "ic-enc");
  assert.deepEqual(h.position(), [405, 35]);
  h.scroll(680, 210);
  const current = h.viewport();
  h.reports[0].resolve({ reports: [] });
  await first;
  assert.equal(h.viewport(), current);
  assert.deepEqual(h.position(), [680, 210]);

  h.closeDashboardReports();
  const closed = h.viewport();
  h.scroll(1030, 145);
  h.reports[1].reject(new Error("Late failure"));
  await second;
  assert.equal(h.viewport(), closed);
  assert.deepEqual(h.position(), [1030, 145]);
});

test("Query renders reset scroll and pending panels cannot restore the old page", async () => {
  const h = await createHarness();
  h.scroll(900, 200);
  const pending = h.openDashboardReports(h.activities[22], "internal");
  for (const overrides of [
    { pageNumber: 2 },
    { sortBy: "product", sortDirection: "asc" },
    { filters: { search: "new" } },
    { range: { from: "2026-11-29" } },
    { pageSize: 100 },
    { loading: true },
  ]) {
    h.scroll(1100, 120);
    h.render(overrides);
    assert.deepEqual(h.position(), [0, 0]);
  }
  h.render({ dashboard: { activities: h.activities.slice().reverse() }, pageNumber: 2 });
  h.scroll(210, 55);
  h.reports[0].resolve({ reports: [] });
  await pending;
  assert.deepEqual(h.position(), [210, 55]);
});

test("A visible row stays anchored below the sticky header when row heights change", async () => {
  const h = await createHarness();
  h.scroll(981, 120);
  h.setRowHeight(50);
  const pending = h.openDashboardReports(h.activities[24], "internal");
  // Row 24 was 21 pixels above the header's lower edge. Its offset, not the
  // original absolute pixel value, must survive the layout change.
  assert.deepEqual(h.position(), [1221, 120]);
  h.reports[0].resolve({ reports: [] });
  await pending;
  assert.deepEqual(h.position(), [1221, 120]);
  h.setRowHeight(40);
  h.closeDashboardReports();
  assert.deepEqual(h.position(), [981, 120]);
});

test("The top of the list stays at the top and absent or empty lists do not fail", async () => {
  const h = await createHarness();
  h.scroll(0, 120);
  const pending = h.openDashboardReports(h.activities[0], "internal");
  assert.deepEqual(h.position(), [0, 120]);
  h.render({ dashboard: null });
  h.reports[0].resolve({ reports: [] });
  await pending;
  assert.equal(h.viewport(), null);
  h.render({ dashboard: { activities: [] } });
  h.closeDashboardReports();
  assert.deepEqual(h.position(), [0, 0]);
});
