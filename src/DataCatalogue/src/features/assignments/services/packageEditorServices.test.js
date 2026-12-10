import assert from "node:assert/strict";
import test from "node:test";
import { createPackageEditorServices } from "./packageEditorServices.js";

test("Assignment refresh keeps server membership while authoritative details supersede and retire receipt protection", async (t) => {
  const calls = [];
  const item = (title, severity, lastUpdatedUtc = "2026-12-01T10:00:00.1234567Z") => ({
    id: "A",
    title,
    severity,
    lastUpdatedUtc,
    metadataValues: { title },
    editContext: { title },
  });
  const old = item("Old", "0");
  const receipt = item("Saved", "18446744073709551614");
  const external = item("External", "9007199254740993");
  const reverted = item("Old", "0", "2026-12-01T10:00:00.1234568Z");
  let current = receipt;
  let failing = false;
  const service = createPackageEditorServices(
    {
      async packageEditContext(id, { forDisplay }) {
        calls.push([id, forDisplay]);
        if (failing) throw new Error("Offline");
        return current;
      },
    },
    (_stage, operation, signal) => operation({ signal })
  );
  const page = (items) => ({
    items,
    total: items.length ? 76 : 0,
    page: 2,
    pageSize: 25,
    appliedQuery: "harbour",
  });
  const serverRow = (value) => ({
    ...value,
    pipelineIds: ["unrelated-binding"],
    status: "Assigned",
  });
  service.confirm(receipt);
  const immediate = await service.reconcilePage(page([serverRow(old)]), {
    selected: receipt,
    reuse: "A",
  });
  assert.equal(immediate.result.items[0].title, "Saved");
  assert.deepEqual(immediate.result.items[0].pipelineIds, ["unrelated-binding"]);
  assert.equal(immediate.result.items[0].status, "Assigned");
  assert.deepEqual(
    [immediate.result.total, immediate.result.page, immediate.result.appliedQuery],
    [76, 2, "harbour"]
  );
  assert.deepEqual(calls, []);

  current = external;
  const later = await service.reconcilePage(page([serverRow(receipt)]), { selected: receipt });
  assert.equal(later.current, external);
  assert.equal(later.result.items[0].severity, external.severity);
  assert.equal(service.isGuarded("A"), true);
  assert.deepEqual(calls, [["A", false]]);

  failing = true;
  const stale = await service.reconcilePage(page([serverRow(old)]), { selected: external });
  assert.match(stale.error.message, /Offline/);
  assert.equal(stale.result.items[0].title, "External");
  assert.equal(service.isGuarded("A"), true);
  failing = false;
  const absent = await service.reconcilePage(page([]), { selected: external });
  assert.deepEqual(absent.result, page([]));
  assert.equal(calls.length, 2);

  const caughtUp = await service.reconcilePage(page([serverRow(external)]), { selected: external });
  assert.equal(caughtUp.current, external);
  assert.equal(service.isGuarded("A"), false);
  assert.equal(calls.length, 3);
  assert.equal(
    (await service.reconcilePage(page([serverRow(external)]), { selected: external })).current,
    null
  );
  assert.equal(calls.length, 3);
  current = reverted;
  const after = await service.reconcilePage(page([serverRow(reverted)]), { selected: external });
  assert.equal(after.current, reverted);
  assert.equal(calls.length, 4);
  t.diagnostic(
    "Immediate receipt and absent row each use 0 detail reads. Each affected on-page refresh uses at most 1; unchanged projection after retirement uses 0."
  );
});

test("The editor adapter bounds the write wait and records transport abortion without replay", async () => {
  const { withBindingRequestDeadline } = await import("./withBindingRequestDeadline.js");
  let writes = 0;
  let interrupted = false;
  const service = createPackageEditorServices(
    {
      savePackageEdit(_item, _changes, { signal }) {
        writes++;
        signal.addEventListener(
          "abort",
          () => {
            interrupted = true;
          },
          { once: true }
        );
        return new Promise(() => {});
      },
    },
    (stage, operation, signal) =>
      withBindingRequestDeadline(operation, { stage, signal, timeoutMs: 5 })
  );
  await assert.rejects(service.save({}, { severity: "0" }), /timed out/);
  assert.equal(writes, 1);
  assert.equal(interrupted, true);
});
