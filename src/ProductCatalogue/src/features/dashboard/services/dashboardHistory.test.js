import assert from "node:assert/strict";
import test from "node:test";
import { fetchDashboardProductHistory } from "./dashboardHistory.js";

test("reads actual package history with event status and exact candidate revision", async () => {
  const calls = [];
  const history = await fetchDashboardProductHistory("ENC A", {
    get: async (path) => {
      calls.push(path);
      return {
        candidates: [
          {
            candidateId: "c",
            productId: "p",
            packageId: "k",
            edition: 4,
            update: 0,
            status: "Error",
          },
        ],
        events: [
          {
            eventId: 1,
            atUtc: "2026-12-15T10:00:00Z",
            operation: "Export",
            actor: "User",
            candidateId: "c",
            productId: "p",
            packageId: "k",
            status: "Exporting",
          },
          {
            eventId: 2,
            atUtc: "2026-12-15T11:00:00Z",
            operation: "Validate",
            status: "ReadyForDistribution",
          },
        ],
      };
    },
  });
  assert.deepEqual(calls, ["products/ENC%20A/history"]);
  assert.deepEqual(
    history.events.map(({ id, title }) => [id, title]),
    [
      ["2", "Validation requested"],
      ["1", "Export requested"],
    ]
  );
  assert.deepEqual(history.events[1].details, [
    { label: "Status", value: "Exporting" },
    { label: "Edition", value: "4" },
    { label: "Update", value: "0" },
  ]);
  assert.equal(history.events[0].details[0].value, "Ready for distribution");
  assert.equal(history.events[1].actor, "User");
});

test("empty history is valid, malformed responses are not successful empty history", async () => {
  const history = await fetchDashboardProductHistory("ENC", {
    get: async () => ({ Candidates: [], Events: [] }),
  });
  assert.deepEqual(history.events, []);
  for (const body of [null, { events: [] }, { candidates: [], events: [{}] }]) {
    await assert.rejects(fetchDashboardProductHistory("ENC", { get: async () => body }), /History/);
  }
});
