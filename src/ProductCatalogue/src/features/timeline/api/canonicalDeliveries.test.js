import assert from "node:assert/strict";
import test from "node:test";
import { fetchDashboardProductHistory } from "../../dashboard/services/dashboardHistory.js";

const id = (n) => `00000000-0000-0000-0000-${String(n).padStart(12, "0")}`;
const reservedAtUtc = "2026-12-01T10:00:00.1234567+00:00";
const completedAtUtc = "2026-12-01T10:01:00Z";
const acknowledgedAtUtc = "2026-12-01T10:02:00Z";
const transfer = {
  deliveryId: id(4),
  candidateId: id(3),
  jobId: id(5),
  reservedAtUtc,
  state: "Delivered",
  mode: "Live",
  completedAtUtc,
};
const candidate = {
  productId: id(1),
  packageId: id(2),
  candidateId: id(3),
  edition: 2,
  update: 0,
};

async function read(deliveries, extra = [], events = []) {
  const calls = [];
  const history = await fetchDashboardProductHistory("ENC", {
    get: async (path) => {
      calls.push(path);
      return { candidates: [{ ...candidate, deliveries }, ...extra], events };
    },
  });
  assert.deepEqual(calls, ["products/ENC/history"]);
  return history;
}

test("Dashboard retains separate delivery attempts without events or artifact reads", async () => {
  const history = await read(
    [
      transfer,
      {
        ...transfer,
        deliveryId: id(6),
        jobId: id(7),
        reservedAtUtc: "2026-11-30T00:00:00Z",
        completedAtUtc: null,
        state: "Absent",
      },
    ],
    [
      {
        ...candidate,
        candidateId: id(8),
        deliveries: [
          {
            ...transfer,
            candidateId: id(8),
            deliveryId: id(9),
            jobId: id(10),
            mode: "Simulation",
            decision: "Accepted",
            acknowledgedAtUtc,
          },
        ],
      },
    ]
  );
  assert.deepEqual(history.events, []);
  assert.deepEqual(
    history.deliveries.items.map((d) => [d.candidateId, d.mode, d.state, d.decision]),
    [
      [id(3), "Live", "Delivered", null],
      [id(8), "Simulation", "Delivered", "Accepted"],
      [id(3), "Live", "Absent", null],
    ]
  );
});

test("contradictory or duplicate evidence suppresses the delivery section data only", async () => {
  const event = { ...candidate, operation: "Publish", atUtc: reservedAtUtc, eventId: 1 };
  for (const invalid of [
    { mode: "Other" },
    { candidateId: id(99) },
    { jobId: id(0) },
    { state: "Sent" },
    { decision: 0 },
    { decision: "Accepted", state: "Reserved", acknowledgedAtUtc },
    { reservedAtUtc: "invalid" },
    { completedAtUtc: "2026-11-30T00:00:00Z" },
    { decision: "Rejected", acknowledgedAtUtc: null },
  ]) {
    const history = await read([{ ...transfer, ...invalid }], [], [event]);
    assert.deepEqual(history.deliveries, { unavailable: true, items: [] });
    assert.equal(history.events[0].title, "Distribution requested");
  }
  const duplicate = await read(
    [transfer],
    [
      {
        ...candidate,
        candidateId: id(8),
        deliveries: [{ ...transfer, candidateId: id(8) }],
      },
    ]
  );
  assert.equal(duplicate.deliveries.unavailable, true);
});

test("missing and empty lists do not add a section or create events", async () => {
  for (const list of [undefined, []]) assert.equal((await read(list)).deliveries, null);
});

test("one job cannot own two transfers for one candidate", async () => {
  const history = await read([transfer, { ...transfer, deliveryId: id(90) }]);
  assert.equal(history.deliveries.unavailable, true);
});

test("reservation and uncertainty are never inferred to mean success", async () => {
  for (const state of ["Reserved", "Uncertain"]) {
    const history = await read([{ ...transfer, state, completedAtUtc: null }]);
    assert.equal(history.deliveries.items[0].state, state);
    assert.equal(history.deliveries.items[0].decision, null);
  }
});
