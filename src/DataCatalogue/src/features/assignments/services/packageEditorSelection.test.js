import assert from "node:assert/strict";
import test from "node:test";
import { PACKAGE_EDIT_FIELDS } from "../../../shared/domain/packageMetadata.js";
import { createCatalogueClient } from "../../../shared/api/catalogueClient.js";
import { createCatalogueService } from "../../../shared/api/catalogueService.js";
import { createAssignmentSession } from "../state/createAssignmentSession.js";
import { createLiveAssignmentServices } from "./liveAssignmentServices.js";

const TIME = "2026-12-01T10:00:00.1234567Z";
const ORIGINAL = { title: "Original", type: "Grid ", source: "Source", refId: null };
const ORIGINAL_SEVERITY = "9007199254740991";
const RECEIPT = { title: "Local edit", severity: "18446744073709551614", revision: "B" };
const EXTERNAL = { title: " External change ", severity: "9007199254740993", revision: "C" };
const RECOVERY = { title: "New external change", severity: "18446744073709551615", revision: "D" };
const SHOW_ALL = { type: "ENC", search: "harbour", pageSize: 1, page: 1 };

function packageWire(
  id,
  snapshot = {},
  { editContext = true, pipelineId = "bound", general = false } = {}
) {
  const {
    title = ORIGINAL.title,
    severity = ORIGINAL_SEVERITY,
    revision = "A",
    descriptions = null,
  } = snapshot;
  const source = { fileName: "grid.enc", absoluteUri: "/synthetic/grid.enc" };
  const altered = [];
  if (title !== ORIGINAL.title) altered.push("metaData.title");
  if (severity !== ORIGINAL_SEVERITY) altered.push("severity");
  if (general && descriptions?.length) altered.push("descriptions");

  return {
    id,
    category: general ? "GeneralSubmission" : "ENC",
    descriptions,
    ...source,
    lastUpdatedUtc: TIME,
    metaData: { ...ORIGINAL, title, shortId: id },
    severity,
    assignmentStatus: "assigned",
    hasPipeline: true,
    pipelineBindings: [{ id: `${id}:${pipelineId}`, pipelineId }],
    ...(editContext
      ? {
          editContext: {
            contractVersion: 2,
            descriptionEdit: { readOnlyReason: general ? null : "importedCategory" },
            comparisonScope: general ? "metadataSeverityAndDescriptions" : "metadataAndSeverity",
            editRevision: revision.repeat(64),
            original: {
              metaData: ORIGINAL,
              ...source,
              severity: ORIGINAL_SEVERITY,
              severityAvailable: true,
              createdAtUtc: TIME,
              ...(general ? { descriptionSnapshot: { entries: null } } : {}),
            },
            editableFields: general
              ? [...PACKAGE_EDIT_FIELDS, "descriptions"]
              : ["metaData.title", "severity"],
            modifiedFields: altered,
            readOnlyReason: null,
          },
        }
      : {}),
  };
}

function packageResponse(value) {
  const json = JSON.stringify(value).replace(/"severity":"(\d+)"/g, '"severity":$1');
  return new Response(json, { headers: { "Content-Type": "application/json" } });
}

function held() {
  let resolve;
  const promise = new Promise((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

function fixture({ general = false, saved = RECEIPT } = {}) {
  const calls = [];
  const wire = (id, value, options) => packageWire(id, value, { ...options, general });
  const server = {
    detail: (_id) => saved,
    projection: saved,
    bindings: (packageId) => [
      { id: "original-binding", packageId, pipelineId: "bound", workspaces: [] },
    ],
  };
  const client = createCatalogueClient({
    baseUrl: "/api",
    async fetchImpl(path, { method, body }) {
      const url = new URL(path, "https://isolated.example");
      const { pathname, searchParams } = url;
      if (pathname === "/api/v1/dispatcher/bindings") {
        const packageId = searchParams.get("packageId");
        calls.push(["bindings", packageId]);
        return Response.json(await server.bindings(packageId));
      }
      if (pathname === "/api/v1/packages") {
        calls.push(["list", searchParams.get("q"), searchParams.get("page")]);
        return packageResponse({
          items: [wire("a", server.projection, { editContext: false, pipelineId: "projected" })],
          page: 2,
          pageSize: 1,
          totalCount: 3,
          totalPages: 3,
          appliedQuery: "harbour",
        });
      }
      const [, , , packages, id, operation] = pathname.split("/");
      assert.equal(packages, "packages");
      if (operation === "binding-comments") {
        calls.push(["comments", id]);
        return Response.json({ packageId: id, items: [], nextBefore: null });
      }
      if (method === "PATCH") {
        assert.deepEqual(searchParams.getAll("contractVersion"), ["2"]);
        calls.push(["patch", id, body]);
        return packageResponse(wire(id, saved));
      }

      assert.equal(method, "GET");
      assert.equal(searchParams.get("includeEditContext"), "true");
      assert.deepEqual(searchParams.getAll("contractVersion"), ["2"]);
      calls.push(["detail", id]);
      const value = await server.detail(id);
      return value instanceof Response ? value : packageResponse(wire(id, value));
    },
  });
  const services = createLiveAssignmentServices(createCatalogueService(client));
  const session = createAssignmentSession({ services });

  async function establishReceipt() {
    server.detail = () => ({});
    const base = await services.editor.read("a");
    const receipt = await services.editor.save(
      base,
      general
        ? {
            descriptions: saved.descriptions.map(({ language, description }) => ({
              language,
              text: description,
            })),
          }
        : { "metaData.title": saved.title, severity: saved.severity }
    );
    services.editor.confirm(receipt);
    server.detail = () => saved;
    calls.length = 0;
  }

  async function refresh(selected = session.snapshot().feature) {
    const result = await services.features.search(
      general ? { ...SHOW_ALL, type: "GeneralSubmission" } : SHOW_ALL
    );
    return services.editor.reconcilePage(result, { selected });
  }
  return { calls, server, services, session, establishReceipt, refresh };
}

const failure = () => new Response(null, { status: 503 });

test("Accepted authoritative reselection protects row metadata on detail failure and allows recovery and retirement", async (t) => {
  const f = fixture();
  await f.establishReceipt();
  assert.equal(await f.session.select("b"), true);
  f.server.detail = () => EXTERNAL;
  assert.equal(await f.session.select("a"), true);

  const selected = f.session.snapshot().feature;
  assert.equal(selected.title, EXTERNAL.title);
  assert.equal(selected.severity, EXTERNAL.severity);
  assert.equal(selected.type, "ENC");
  assert.equal(selected.editContext.current["metaData.type"], ORIGINAL.type);
  f.session.setAssigned("bound", false);
  f.session.setAssigned("draft", true);
  const draft = f.session.snapshot().draft;

  f.server.detail = failure;
  const failed = await f.refresh();
  assert.equal(failed.error.status, 503);
  assert.equal(failed.current, null);
  const [row] = failed.result.items;
  assert.deepEqual(
    [row.id, row.title, row.severity, row.type],
    ["a", EXTERNAL.title, EXTERNAL.severity, "ENC"]
  );
  assert.deepEqual(row.metadataValues, { ...ORIGINAL, title: EXTERNAL.title });
  assert.equal(row.editContext.current.severity, EXTERNAL.severity);
  assert.deepEqual(row.pipelineIds, ["projected"]);
  assert.equal(row.status, "Assigned");
  assert.deepEqual(
    [failed.result.page, failed.result.total, failed.result.appliedQuery],
    [1, 3, "harbour"]
  );
  assert.deepEqual(f.session.snapshot().draft, draft);
  assert.equal(f.services.editor.isGuarded("a"), true);

  f.server.detail = () => RECOVERY;
  const recovered = await f.refresh();
  assert.equal(recovered.current.severity, RECOVERY.severity);
  assert.equal(recovered.result.items[0].title, RECOVERY.title);
  assert.equal(f.session.publishMetadata(recovered.current), true);
  assert.deepEqual(f.session.snapshot().draft, draft);
  assert.equal(f.services.editor.isGuarded("a"), true);

  f.server.projection = RECOVERY;
  await f.refresh();
  assert.equal(f.services.editor.isGuarded("a"), false);
  const unchanged = await f.refresh();
  assert.equal(unchanged.current, null);
  assert.equal(unchanged.result.items[0].severity, RECOVERY.severity);
  assert.deepEqual(
    f.calls.filter(([kind]) => kind !== "comments" && kind !== "bindings"),
    [
      ["detail", "b"],
      ["detail", "a"],
      ["list", "harbour", "2"],
      ["detail", "a"],
      ["list", "harbour", "2"],
      ["detail", "a"],
      ["list", "harbour", "2"],
      ["detail", "a"],
      ["list", "harbour", "2"],
    ]
  );
  t.diagnostic(
    "Reselection uses one existing detail GET per Package. Failed, recovering and catch-up refreshes each use one list GET and one detail GET. Unchanged refresh after retirement uses one list GET."
  );
  f.session.destroy();
});

test("An unaccepted selection cannot advance the metadata guard", async (t) => {
  for (const outcome of ["superseded", "cleared", "failed", "disposed"]) {
    await t.test(outcome, async () => {
      const f = fixture();
      await f.establishReceipt();
      f.server.detail = () => EXTERNAL;
      const waiting = held();
      const entered = held();
      f.server.bindings = (id) => {
        if (id !== "a")
          return [{ id: "binding-b", packageId: id, pipelineId: "bound", workspaces: [] }];
        entered.resolve();
        return waiting.promise;
      };
      const selection = f.session.select("a");
      await entered.promise;
      await new Promise((resolve) => setImmediate(resolve));

      if (outcome === "superseded") assert.equal(await f.session.select("b"), true);
      if (outcome === "cleared") assert.equal(f.session.clear(), true);
      if (outcome === "disposed") f.session.destroy();
      waiting.resolve(
        outcome === "failed"
          ? []
          : [{ id: "binding-a", packageId: "a", pipelineId: "bound", workspaces: [] }]
      );
      assert.equal(await selection, false);
      if (outcome === "failed")
        assert.match(f.session.snapshot().selectionError, /changed during selection/);

      f.server.detail = failure;
      const result = await f.refresh();
      assert.equal(result.error.status, 503);
      assert.equal(result.result.items[0].title, RECEIPT.title);
      assert.equal(result.result.items[0].severity, RECEIPT.severity);
      f.session.destroy();
    });
  }
});

test("A list verification started before an accepted selection cannot replace its guarded metadata", async () => {
  const f = fixture();
  await f.establishReceipt();
  const waiting = held();
  const entered = held();
  f.server.detail = () => {
    entered.resolve();
    return waiting.promise;
  };
  const stale = f.refresh();
  await entered.promise;

  f.server.detail = () => EXTERNAL;
  assert.equal(await f.session.select("a"), true);
  waiting.resolve(RECEIPT);
  const result = await stale;
  assert.equal(result.result.items[0].title, EXTERNAL.title);
  assert.equal(result.current, null);
  assert.equal(f.services.editor.isGuarded("a"), true);
  f.session.destroy();
});

test("An older selection cannot revive a guard retired during its read", async () => {
  const f = fixture();
  await f.establishReceipt();
  const waiting = held();
  const entered = held();
  f.server.bindings = () => {
    entered.resolve();
    return waiting.promise;
  };
  const selection = f.session.select("a");
  await entered.promise;
  await new Promise((resolve) => setImmediate(resolve));
  await f.refresh();
  assert.equal(f.services.editor.isGuarded("a"), false);
  waiting.resolve([{ id: "binding-a", packageId: "a", pipelineId: "bound", workspaces: [] }]);
  assert.equal(await selection, true);
  assert.equal(f.services.editor.isGuarded("a"), false);
  f.session.destroy();
});

for (const retireGuard of [false, true]) {
  const guardState = retireGuard ? "retired guard" : "active guard";

  test(`Pending selection uses newer accepted list metadata with the ${guardState}`, async (t) => {
    const f = fixture();
    t.after(() => f.session.destroy());
    await f.establishReceipt();
    assert.equal(await f.session.select("b"), true);

    const waiting = held();
    f.server.bindings = () => waiting.promise;
    t.after(() => waiting.resolve([]));

    const selectionGeometry = { featureClass: "AOI", globalId: "selection" };
    f.server.detail = (id) =>
      packageResponse({
        ...packageWire(id, RECEIPT),
        geometryRef: selectionGeometry,
      });

    // Hold the binding response until the real adapter has returned the old detail.
    const detailReady = held();
    const readSelection = f.services.features.readSelection;
    f.services.features.readSelection = async (id) => {
      const reading = await readSelection(id);
      detailReady.resolve(reading.feature);
      return reading;
    };
    const selection = f.session.select("a");
    const earlierDetail = await detailReady.promise;
    assert.equal(earlierDetail.title, RECEIPT.title);
    assert.equal(earlierDetail.severity, RECEIPT.severity);
    assert.equal(earlierDetail.editContext.editRevision, RECEIPT.revision.repeat(64));
    assert.equal(f.session.snapshot().feature.id, "b");
    assert.equal(f.session.snapshot().loading, true);

    f.server.detail = (id) =>
      packageResponse({
        ...packageWire(id, EXTERNAL),
        geometryRef: { featureClass: "AOI", globalId: "verification" },
      });
    if (retireGuard) f.server.projection = EXTERNAL;

    const { result, current, error } = await f.refresh();
    assert.equal(error, undefined);
    assert.equal(current, null, "The catalogue verified A while B was selected");
    assert.equal(f.services.editor.isGuarded("a"), !retireGuard);
    const [row] = result.items;
    assert.deepEqual(
      [row.id, row.title, row.severity, row.type],
      ["a", EXTERNAL.title, EXTERNAL.severity, "ENC"]
    );
    assert.deepEqual(row.metadataValues, { ...ORIGINAL, title: EXTERNAL.title });
    assert.equal(row.editContext.editRevision, EXTERNAL.revision.repeat(64));
    assert.equal(row.editContext.current["metaData.title"], EXTERNAL.title);
    assert.equal(row.editContext.current.severity, EXTERNAL.severity);
    assert.deepEqual([result.page, result.total, row.pipelineIds], [1, 3, ["projected"]]);

    const publications = [];
    const unsubscribe = f.session.subscribe(({ feature, loading }) => {
      if (!loading && feature?.id === "a") publications.push(feature);
    });
    t.after(unsubscribe);

    waiting.resolve([
      { id: "original-binding", packageId: "a", pipelineId: "bound", workspaces: [] },
    ]);
    assert.equal(await selection, true);
    const { feature, record, draft } = f.session.snapshot();
    assert.deepEqual(
      [feature.id, feature.packageId, feature.type, feature.category],
      ["a", "a", "ENC", "ENC"]
    );
    assert.deepEqual([feature.title, feature.severity], [row.title, row.severity]);
    assert.deepEqual(feature.metadataValues, row.metadataValues);
    assert.deepEqual(feature.editContext, row.editContext);
    assert.deepEqual(feature.editContext.source, earlierDetail.editContext.source);
    assert.deepEqual(feature.editContext.original, earlierDetail.editContext.original);
    assert.deepEqual(feature.geometryRef, selectionGeometry);
    assert.deepEqual(feature.pipelineIds, ["bound"]);
    assert.deepEqual(Object.keys(record.relations), ["bound"]);
    assert.deepEqual(draft.activeIds, ["bound"]);
    assert.ok(publications.length > 0);
    assert.ok(publications.every((published) => published.title === EXTERNAL.title));
    assert.equal(f.services.editor.isGuarded("a"), !retireGuard);

    assert.deepEqual(
      f.calls.filter(([kind]) => kind !== "comments" && kind !== "bindings"),
      [
        ["detail", "b"],
        ["detail", "a"],
        ["list", "harbour", "2"],
        ["detail", "a"],
      ]
    );
    assert.deepEqual(
      f.calls.filter(([kind]) => kind === "bindings"),
      [
        ["bindings", "b"],
        ["bindings", "a"],
      ]
    );
    t.diagnostic(
      "Returning to A uses one detail and one binding GET. The overlapping refresh uses one list and one detail GET."
    );
  });
}

test("Selection retains its newer detail if an earlier verification retires the guard", async (t) => {
  const f = fixture();
  t.after(() => f.session.destroy());
  await f.establishReceipt();

  const verificationReady = held();
  const verificationDetail = held();
  f.server.detail = () => {
    verificationReady.resolve();
    return verificationDetail.promise;
  };
  const refresh = f.refresh();
  await verificationReady.promise;

  const waiting = held();
  t.after(() => waiting.resolve([]));
  f.server.bindings = () => waiting.promise;
  f.server.detail = () => EXTERNAL;
  const detailReady = held();
  const readSelection = f.services.features.readSelection;
  f.services.features.readSelection = async (id) => {
    const reading = await readSelection(id);
    detailReady.resolve(reading.feature);
    return reading;
  };
  const selection = f.session.select("a");
  assert.equal((await detailReady.promise).title, EXTERNAL.title);

  verificationDetail.resolve(RECEIPT);
  const { result } = await refresh;
  assert.equal(result.items[0].title, RECEIPT.title);
  assert.equal(f.services.editor.isGuarded("a"), false);

  waiting.resolve([
    { id: "original-binding", packageId: "a", pipelineId: "bound", workspaces: [] },
  ]);
  assert.equal(await selection, true);
  assert.equal(f.session.snapshot().feature.title, EXTERNAL.title);
  assert.equal(f.session.snapshot().feature.severity, EXTERNAL.severity);
  assert.equal(f.services.editor.isGuarded("a"), false);
});

const descriptionSnapshot = (revision, entries) => ({ revision, descriptions: entries });
const duplicate = { language: "en", description: "Same text" };
const savedDescriptions = descriptionSnapshot("B", [duplicate, duplicate]);
const externalDescriptions = descriptionSnapshot("C", [
  { language: null, description: duplicate.description },
  duplicate,
]);

test("A failed older list verification cannot roll back a newer accepted description-only selection", async (t) => {
  const f = fixture({ general: true, saved: savedDescriptions });
  t.after(() => f.session.destroy());
  await f.establishReceipt();
  const waiting = held();
  const entered = held();
  f.server.detail = () => {
    entered.resolve();
    return waiting.promise;
  };
  const oldRefresh = f.refresh();
  await entered.promise;
  f.server.detail = () => externalDescriptions;
  assert.equal(await f.session.select("a"), true);
  waiting.resolve(failure());

  const { result, current, error } = await oldRefresh;
  assert.equal(current, null);
  assert.equal(error.status, 503);
  assert.equal(result.items[0].lastUpdatedUtc, TIME);
  assert.deepEqual(result.items[0].descriptionEntries, externalDescriptions.descriptions);
  assert.deepEqual(result.items[0].editContext, f.session.snapshot().feature.editContext);
  assert.equal(f.services.editor.isGuarded("a"), true);
  assert.deepEqual(
    f.calls.filter(([kind]) => kind !== "comments"),
    [
      ["list", "harbour", "2"],
      ["detail", "a"],
      ["detail", "a"],
      ["bindings", "a"],
    ]
  );
});

test("Description-only verification retires the guard without losing the latest evidence in a pending selection", async (t) => {
  const f = fixture({ general: true, saved: savedDescriptions });
  t.after(() => f.session.destroy());
  await f.establishReceipt();

  const waiting = held();
  f.server.bindings = () => waiting.promise;
  t.after(() => waiting.resolve([]));
  const detailReady = held();
  const readSelection = f.services.features.readSelection;
  f.services.features.readSelection = async (id) => {
    const loaded = await readSelection(id);
    detailReady.resolve(loaded.feature);
    return loaded;
  };
  const geometryRef = { featureClass: "AOI", globalId: "selected" };
  f.server.detail = (id) =>
    packageResponse({ ...packageWire(id, savedDescriptions, { general: true }), geometryRef });
  const selection = f.session.select("a");
  assert.deepEqual((await detailReady.promise).descriptionEntries, savedDescriptions.descriptions);

  f.server.detail = () => externalDescriptions;
  const lagging = await f.refresh();
  assert.deepEqual(lagging.result.items[0].descriptionEntries, externalDescriptions.descriptions);
  assert.equal(
    f.services.editor.isGuarded("a"),
    true,
    "Equal timestamps and scalars cannot prove catch-up"
  );
  f.server.projection = externalDescriptions;
  await f.refresh();
  assert.equal(f.services.editor.isGuarded("a"), false);
  waiting.resolve([{ id: "binding-a", packageId: "a", pipelineId: "bound", workspaces: [] }]);

  assert.equal(await selection, true);
  const { feature, record, draft } = f.session.snapshot();
  assert.deepEqual(feature.descriptionEntries, externalDescriptions.descriptions);
  assert.deepEqual(feature.editContext.currentDescriptions, externalDescriptions.descriptions);
  assert.equal(feature.editContext.editRevision, "C".repeat(64));
  assert.deepEqual(feature.geometryRef, geometryRef);
  assert.deepEqual(Object.keys(record.relations), ["bound"]);
  assert.deepEqual(draft.activeIds, ["bound"]);
  await f.refresh();
  assert.deepEqual(
    f.calls.filter(([kind]) => kind !== "comments"),
    [
      ["detail", "a"],
      ["bindings", "a"],
      ["list", "harbour", "2"],
      ["detail", "a"],
      ["list", "harbour", "2"],
      ["detail", "a"],
      ["list", "harbour", "2"],
    ]
  );
  t.diagnostic(
    "Same-timestamp description lag and catch-up: each uses one list GET and one detail GET; retired guard: one list GET only."
  );
});
