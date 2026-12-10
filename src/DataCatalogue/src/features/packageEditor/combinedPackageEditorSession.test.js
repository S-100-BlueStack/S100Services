import assert from "node:assert/strict";
import test from "node:test";
import { GEOMETRY_FIELDS, geometryModes } from "../../shared/api/packageGeometryEvidence.js";
import { validateGeometryReceipt } from "../../shared/api/packageGeometryEditor.js";
import { createPackageEditorSession } from "./createPackageEditorSession.js";

const id = "A";
const title = "metaData.title";
const points = GEOMETRY_FIELDS[1];
const revision = (letter) => letter.repeat(64);
const spatialReference = { wkid: 4326 };
const polygon = (end) => ({
  rings: [
    [
      [0, 0],
      [0, end],
      [end, end],
      [end, 0],
      [0, 0],
    ],
  ],
  spatialReference,
});
const point = (x) => ({ x, y: 1, spatialReference });
const pointOp = (x) => ({ mode: "replace", geometries: [point(x)] });
const flush = () => new Promise((resolve) => setImmediate(resolve));

function fixture() {
  const calls = [];
  const geometryOutcomes = [];
  const detailsOutcomes = [];
  const geometryReadbacks = [];
  const opts = { rev: "A", title: "Before", point: 1, aoi: 2 };
  const getDetails = () => ({
    id,
    category: "GeneralSubmission",
    editContext: {
      editRevision: revision(opts.detailsRevision ?? opts.rev),
      readOnlyReason: null,
      current: { [title]: opts.title },
      editableFields: [title],
    },
  });
  const getGeometry = () => ({
    id,
    groups: [polygon(opts.aoi), [point(opts.point)], null, null],
    context: {
      editRevision: revision(opts.geometryRevision ?? opts.rev),
      readOnlyReason: null,
      fields: GEOMETRY_FIELDS.map((field, index) => ({
        field,
        allowedModes: geometryModes(index),
        comparison: "unchanged",
        current: { present: index < 2 },
        original: { present: index < 2 },
      })),
    },
  });
  const service = {
    async read() {
      calls.push("details GET");
      return getDetails();
    },
    async readGeometry(_id, { original } = {}) {
      calls.push(original ? "Original GET" : "geometry GET");
      const geometry = getGeometry();
      return original ? { ...geometry, originalGroups: geometry.groups } : geometry;
    },
    async save(_base, changes) {
      calls.push("details PATCH");
      opts.title = changes[title];
      opts.rev = opts.rev === "A" ? "B" : "C";
      return getDetails();
    },
    async saveGeometry(base, ops) {
      calls.push("geometry PATCH");
      if (opts.failure) throw opts.failure;
      if (!opts.noOp) {
        opts.point = ops[points]?.geometries[0].x ?? opts.point;
        if (ops.aoi && !opts.sameAoi) opts.aoi = 7;
        opts.rev = opts.rev === "A" ? "B" : "C";
      }
      return validateGeometryReceipt(base, getGeometry(), ops);
    },
  };
  const editor = createPackageEditorSession({
    service,
    onChange() {},
    onConfirmed: (item) => detailsOutcomes.push(item),
    onGeometryOutcome: (result) => geometryOutcomes.push(result),
    onGeometryReadback: (geometry, evidence) => geometryReadbacks.push({ geometry, evidence }),
  });
  return {
    editor,
    opts,
    service,
    calls,
    geometryOutcomes,
    detailsOutcomes,
    geometryReadbacks,
    getDetails,
    getGeometry,
  };
}

test("paired open has two GETs, requires identical revisions, and retries explicitly", async () => {
  const { editor, calls, opts } = fixture();
  opts.geometryRevision = "B";
  editor.open(id);
  await flush();
  assert.equal(editor.snapshot().review, "pair");
  assert.equal(editor.snapshot().coherent, false);
  assert.equal(await editor.save(), false);
  assert.equal(await editor.saveGeometry(), false);
  opts.geometryRevision = "A";
  await editor.read();
  assert.equal(editor.snapshot().review, null);
  assert.equal(editor.snapshot().coherent, true);
  assert.deepEqual(calls, ["details GET", "geometry GET", "details GET", "geometry GET"]);
});

test("either Save order carries the proven sibling draft, keeps the modal open and uses one sibling GET", async (t) => {
  for (const spatialFirst of [true, false]) {
    const { editor, calls, geometryOutcomes, detailsOutcomes } = fixture();
    editor.open(id);
    await flush();
    editor.set(title, "After");
    editor.setGeometry(points, pointOp(2));
    assert.deepEqual(calls, ["details GET", "geometry GET"]);
    const first = spatialFirst ? editor.saveGeometry : editor.save;
    const second = spatialFirst ? editor.save : editor.saveGeometry;
    const inFlight = first();
    assert.equal(await second(), false);
    assert.equal(editor.close(), false);
    assert.equal(await inFlight, true);
    const interim = editor.snapshot();
    assert.equal(interim.coherent, true);
    assert.equal(interim.base.editContext.editRevision, revision("B"));
    if (spatialFirst) assert.equal(interim.draft[title], "After");
    else assert.deepEqual(interim.operations[points], pointOp(2));
    assert.equal(await second(), true);
    assert.equal(editor.snapshot().dirty, false);
    assert.equal(geometryOutcomes.length, 1);
    assert.equal(geometryOutcomes[0].aoiChanged, false);
    assert.equal(detailsOutcomes.length, 1);
    assert.deepEqual(
      calls.slice(2),
      spatialFirst
        ? ["geometry PATCH", "details GET", "details PATCH", "geometry GET"]
        : ["details PATCH", "geometry GET", "geometry PATCH", "details GET"]
    );
    t.diagnostic(calls.join(", "));
  }
});

test("geometry invalidation follows acknowledged changes and unresolved AOI risk independently", async (t) => {
  for (const type of ["detail", "aoi", "sameAOI", "noOp", "uncertainDetail", "uncertainAOI"]) {
    await t.test(type, async () => {
      const { editor, opts, calls, geometryOutcomes, detailsOutcomes } = fixture();
      editor.open(id);
      await flush();
      editor.set(title, "Draft");
      editor.setGeometry(points, pointOp(2));
      if (["aoi", "sameAOI", "uncertainAOI"].includes(type))
        editor.setGeometry("aoi", { mode: "calculate" });
      opts.noOp = type === "noOp";
      opts.sameAoi = type === "sameAOI";
      const uncertain = type.startsWith("uncertain");
      if (uncertain) opts.failure = new Error("Dropped response");
      assert.equal(await editor.saveGeometry(), !uncertain);
      assert.equal(editor.snapshot().draft[title], "Draft");
      assert.deepEqual(detailsOutcomes, []);
      assert.deepEqual(
        calls.slice(2),
        type === "noOp"
          ? ["geometry PATCH"]
          : uncertain
            ? ["geometry PATCH", "details GET", "geometry GET"]
            : ["geometry PATCH", "details GET"]
      );
      if (type === "noOp") {
        assert.deepEqual(geometryOutcomes, []);
        assert.equal(editor.snapshot().coherent, true);
      } else {
        const [outcome] = geometryOutcomes;
        assert.equal(geometryOutcomes.length, 1);
        assert.equal(outcome.aoiChanged, type === "aoi" || type === "uncertainAOI");
        assert.equal(Boolean(outcome.uncertain), uncertain);
        if (uncertain) {
          assert.equal(editor.snapshot().review, "uncertain");
          assert.deepEqual(editor.snapshot().operations[points], pointOp(2));
        }
      }
    });
  }
});

test("lazy Original is deduplicated and a stale Original locks both writes until fresh review", async () => {
  const { editor, calls, opts } = fixture();
  editor.open(id);
  await flush();
  await Promise.all([editor.openOriginal(), editor.openOriginal()]);
  editor.closeOriginal();
  await editor.openOriginal();
  assert.equal(calls.filter((method) => method === "Original GET").length, 1);
  editor.set(title, "First receipt");
  assert.equal(await editor.save(), true);
  opts.rev = "C";
  await editor.openOriginal();
  assert.equal(editor.snapshot().review, "conflict");
  assert.equal(await editor.saveGeometry(), false);
  await editor.read();
  assert.equal(editor.reapply(), true);
  assert.equal(editor.snapshot().geometry.context.editRevision, revision("C"));
});

test("an intervening revision and changed geometry preimage prevent automatic and explicit reapply", async () => {
  const { editor, opts, service, getGeometry } = fixture();
  editor.open(id);
  await flush();
  editor.setGeometry(points, pointOp(2));
  editor.set(title, "First receipt");
  service.readGeometry = async () => {
    opts.rev = "C";
    opts.point = 3;
    return getGeometry();
  };
  assert.equal(await editor.save(), true);
  assert.equal(editor.snapshot().review, "conflict");
  assert.equal(editor.snapshot().base.editContext.editRevision, revision("B"));
  await editor.read();
  assert.equal(editor.reapply(), false);
  assert.deepEqual(editor.snapshot().operations[points], pointOp(2));
  editor.discardGeometryDraft(points);
  assert.equal(editor.reapply(), true);
  assert.equal(editor.snapshot().geometry.context.editRevision, revision("C"));
});

test("partial open shows verified Details with writes held until a coherent retry", async () => {
  const { editor, service, getGeometry, calls } = fixture();
  let fails = true;
  service.readGeometry = async () => {
    calls.push("geometry GET");
    if (fails) throw new Error("Geometry access unavailable");
    return getGeometry();
  };
  editor.open(id);
  await flush();
  assert.equal(editor.snapshot().base.id, id);
  assert.match(editor.snapshot().geometryReadError, /unavailable/);
  editor.set(title, "Held");
  assert.deepEqual(editor.snapshot().draft, {});
  assert.equal(await editor.save(), false);
  fails = false;
  await editor.read();
  assert.equal(editor.snapshot().coherent, true);
  assert.equal(editor.snapshot().geometryReadError, false);
  assert.deepEqual(calls, ["details GET", "geometry GET", "details GET", "geometry GET"]);
});

test("geometry can be read-only while independently eligible Details still save", async () => {
  const { editor, service, getGeometry } = fixture();
  service.readGeometry = async () => {
    const geometry = getGeometry();
    geometry.context.readOnlyReason = "unsupportedCategory";
    geometry.context.fields = geometry.context.fields.map((field) => ({
      ...field,
      allowedModes: [],
    }));
    return geometry;
  };
  editor.open(id);
  await flush();
  editor.setGeometry(points, pointOp(2));
  assert.equal(await editor.saveGeometry(), false);
  editor.set(title, "Eligible details");
  assert.equal(await editor.save(), true);
  assert.equal(editor.snapshot().base.editContext.current[title], "Eligible details");
  assert.equal(editor.snapshot().coherent, true);
});

test("Original failure is retried only through the explicit retry action", async () => {
  const { editor, service, getGeometry, calls } = fixture();
  service.readGeometry = async (_id, { original } = {}) => {
    calls.push(original ? "Original GET" : "geometry GET");
    if (original) throw new Error("Original unavailable");
    return getGeometry();
  };
  editor.open(id);
  await flush();
  await editor.openOriginal();
  editor.closeOriginal();
  await editor.openOriginal();
  assert.match(editor.snapshot().originalError, /unavailable/);
  assert.equal(calls.filter((item) => item === "Original GET").length, 1);
  await editor.openOriginal({ retry: true });
  assert.equal(calls.filter((item) => item === "Original GET").length, 2);
});

test("the first committed geometry write with a dropped response publishes verified current during review", async (t) => {
  for (const kind of ["detail", "aoi", "unchanged AOI"]) {
    await t.test(kind, async () => {
      const { editor, opts, service, calls, geometryOutcomes, geometryReadbacks } = fixture();
      const save = service.saveGeometry;
      service.saveGeometry = async (...args) => {
        await save(...args);
        throw new Error("Response lost after commit");
      };
      editor.open(id);
      await flush();
      editor.set(title, "Held details");
      editor.setGeometry(points, pointOp(2));
      if (kind !== "detail") editor.setGeometry("aoi", { mode: "calculate" });
      opts.sameAoi = kind === "unchanged AOI";
      assert.equal(await editor.saveGeometry(), false);
      const review = editor.snapshot();
      assert.equal(review.review, "uncertain");
      assert.equal(review.draft[title], "Held details");
      assert.deepEqual(review.operations[points], pointOp(2));
      assert.equal(review.geometry.context.editRevision, revision("A"));
      const actual = geometryReadbacks.at(-1);
      assert.equal(actual.evidence.recoveryKind, "geometry");
      assert.equal(actual.evidence.recoveryAttempt, true);
      assert.equal(actual.geometry.context.editRevision, revision("B"));
      assert.deepEqual(actual.geometry.groups[1], [point(2)]);
      assert.equal(editor.close(), true);
      assert.equal(editor.snapshot(), null);
      assert.equal(geometryOutcomes.length, 1);
      assert.equal(geometryOutcomes[0].receipt, undefined);
      assert.equal(geometryOutcomes[0].current, actual.geometry);
      assert.equal(geometryOutcomes[0].aoiChanged, kind === "aoi");
      assert.equal(geometryOutcomes[0].observedAoiChange, kind === "aoi");
      assert.deepEqual(calls, [
        "details GET",
        "geometry GET",
        "geometry PATCH",
        "details GET",
        "geometry GET",
      ]);
    });
  }
});

test("closing before recovery finishes aborts the pair and suppresses late geometry publication", async () => {
  const { editor, service, opts, getGeometry, getDetails, geometryReadbacks, geometryOutcomes } =
    fixture();
  editor.open(id);
  await flush();
  editor.setGeometry("aoi", { mode: "calculate" });
  opts.failure = new Error("Response lost");
  let finish;
  let signal;
  service.read = async () => getDetails();
  service.readGeometry = (_id, options) => {
    signal = options.signal;
    return new Promise((resolve) => {
      finish = resolve;
    });
  };
  const saving = editor.saveGeometry();
  await flush();
  assert.equal(editor.snapshot().review, "uncertain");
  assert.equal(editor.close(), true);
  assert.equal(signal.aborted, true);
  assert.equal(geometryOutcomes.length, 1, "The unresolved work is queued before leaving");
  finish(getGeometry());
  assert.equal(await saving, false);
  assert.equal(editor.snapshot(), null);
  assert.equal(geometryReadbacks.length, 1, "Only the original open published");
  assert.equal(geometryOutcomes.length, 1);
  assert.equal(geometryOutcomes[0].aoiChanged, true, "Unverified AOI risk remains pending");
  assert.equal(geometryOutcomes[0].current, undefined);
});
