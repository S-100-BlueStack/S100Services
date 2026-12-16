import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { createCatalogueClient } from "../../shared/api/catalogueClient.js";
import { createCatalogueService } from "../../shared/api/catalogueService.js";
import { createArchivePackageService } from "../../shared/api/archivePackageCreation.js";
import { createManualPackageService } from "../../shared/api/manualPackageCreation.js";
import { createPackageGeometrySource } from "../map/packages/createPackageGeometrySource.js";
import { createPackageGeometryOverlay } from "../map/packages/createPackageGeometryOverlay.js";
import { createPackageCreationSession } from "./createPackageCreationSession.js";
import { createPackageCreatorPage } from "./createPackageCreatorPage.js";
import { archiveError } from "./archiveDraft.js";

const baseUrl = "https://example.invalid/catalogue";
const packages = baseUrl + "/v1/packages";
const id = "0123456789abcdefgh";
const location = packages + "/" + id;
const absoluteUri = "database://ac244992-5e12-4762-abcd-000000000001";
const category = "WorkZone";
const categories = [{ id: category }, { id: "GeneralSubmission" }];
const file = new File(["fictional"], "A.ZIP");
const severity = "18446744073709551615";
const item = {
  id,
  category,
  absoluteUri: absoluteUri.toUpperCase() + "/",
  fileName: file.name,
  metaData: {
    shortId: "ALT-003-26",
    type: category,
    source: category,
    title: "<img onerror=alert()>",
    refId: "42",
  },
  descriptions: [{ description: "<script>bad()</script>", language: "da" }],
  severity,
  hasPipeline: false,
  assignmentStatus: "notAssigned",
  pipelineBindings: [],
};

function reply(status, body, route) {
  return () =>
    new Response(JSON.stringify(body)?.replace(`"${severity}"`, severity), {
      status,
      headers: { "Content-Type": "application/json", ...(route && { Location: route }) },
    });
}
const upload = reply(201, { absoluteUri });
const created = reply(201, item);
const offline = () => Promise.reject(new Error("offline"));
const tick = () => new Promise((resolve) => setImmediate(resolve));

function transport(...responses) {
  const calls = [];
  const client = createCatalogueClient({
    baseUrl,
    credentials: "include",
    fetchImpl(url, options) {
      calls.push({ url, ...options });
      return responses.shift()();
    },
  });
  const catalogue = createCatalogueService(client);
  const changes = [];
  return {
    calls,
    client,
    catalogue,
    changes,
    archiveService: createArchivePackageService({ client, catalogue }),
    onCatalogueChange: (event) => changes.push(event),
  };
}

function fixture(...responses) {
  const api = transport(...responses);
  const states = [];
  const session = createPackageCreationSession({ ...api, onState: (state) => states.push(state) });
  session.reset({ archive: true });
  session.selectArchive(file);
  return { ...api, session, states, run: () => session.importArchive(categories) };
}

test("archive preflight, exact category and selection never dispatch a mutation", async () => {
  const max = 16 * 1024 * 1024;
  assert.equal(archiveError({ name: "test.ZiP", size: max }), "");
  for (const invalid of [
    null,
    new File([], "a.zip"),
    new File(["zip"], "a.rar", { type: "application/zip" }),
    { name: "test.zip", size: max + 1 },
  ]) {
    const { session, calls, run } = fixture();
    session.reset();
    session.selectArchive(invalid);
    await run();
    assert.equal(calls.length, 0);
  }
  const { session, calls } = fixture();
  await session.importArchive([{ id: "workzone" }]);
  await session.submit({});
  assert.equal(calls.length, 0);
});

test("one multipart File, exact create JSON, exact uint64 and no metadata GET", async () => {
  const { session, calls, changes, run } = fixture(upload, created);
  assert.equal(calls.length, 0);
  const pending = run();
  assert.equal(session.reset({ abandon: true }), false);
  await Promise.all([pending, run()]);
  await run();
  assert.deepEqual(
    calls.map((c) => c.url),
    [packages + "/repository", packages]
  );
  for (const call of calls) {
    assert.equal(call.method, "POST");
    assert.equal(call.credentials, "include");
    assert.equal(call.redirect, "error");
    assert.ok(call.signal instanceof AbortSignal);
  }
  assert.deepEqual(calls[0].headers, { Accept: "application/json" });
  assert.ok(calls[0].body instanceof FormData);
  assert.deepEqual([...calls[0].body.keys()], ["File"]);
  assert.equal(calls[0].body.get("File").name, file.name);
  assert.equal(await calls[0].body.get("File").text(), "fictional");
  assert.equal(calls[1].headers["Content-Type"], "application/json");
  assert.deepEqual(JSON.parse(calls[1].body), { category, absoluteUri, importFromArchive: true });
  assert.equal(session.snapshot().item.severity, severity);
  assert.deepEqual(changes, [{ membership: false }]);
});

test("automatic Process bindings invalidate membership without separate writes", async () => {
  const bound = {
    ...item,
    hasPipeline: true,
    assignmentStatus: "assigned",
    pipelineBindings: [{ id: "binding", pipelineId: "S101" }],
  };
  const { changes, calls, run, session } = fixture(upload, reply(201, bound, location));
  await run();
  assert.deepEqual(session.snapshot().item.pipelineIds, ["S101"]);
  assert.deepEqual(changes, [{ membership: true }]);
  assert.equal(calls.length, 2);
});

test("known upload rejections retain file and never create", async () => {
  for (const code of [400, 401, 403, 413]) {
    const { session, changes, calls, run } = fixture(reply(code, { detail: "Rejected" }));
    await run();
    assert.equal(session.snapshot().status, "rejected");
    assert.equal(session.snapshot().file, file);
    assert.equal(calls.length, 1);
    assert.deepEqual(changes, []);
  }
});

test("uncertain upload, malformed root and private URI components block all writes", async () => {
  for (const response of [
    offline,
    reply(500),
    reply(200, { absoluteUri }),
    reply(201, {}),
    ...[
      "database://00000000-0000-0000-0000-000000000000",
      "database://bad",
      "https://example.invalid",
      absoluteUri + "/path",
      absoluteUri + ":1",
      absoluteUri + "?",
      absoluteUri + "#",
      absoluteUri.replace("//", "//user@"),
    ].map((uri) => reply(201, { absoluteUri: uri })),
  ]) {
    const { session, changes, calls, run } = fixture(response);
    await run();
    await run();
    await session.reconcile();
    assert.equal(session.snapshot().status, "unknown");
    assert.equal(session.reset(), false);
    assert.equal(session.reset({ abandon: true }), true);
    assert.equal(calls.length, 1);
    assert.deepEqual(changes, []);
  }
});

test("safe create-only retry keeps the original upload", async () => {
  for (const code of [400, 401, 403, 409]) {
    const { session, calls, changes, run } = fixture(
      upload,
      reply(code, { detail: "Review" }),
      created
    );
    await run();
    assert.equal(session.snapshot().receipt.absoluteUri, absoluteUri);
    assert.match(session.snapshot().message, /Review/);
    assert.deepEqual(changes, []);
    await Promise.all([run(), run()]);
    assert.equal(session.snapshot().status, "confirmed");
    assert.deepEqual(
      calls.map((c) => c.url),
      [packages + "/repository", packages, packages]
    );
    assert.equal(calls[1].body, calls[2].body);
  }
});

test("404 disables receipt reuse and replacement needs a new upload", async () => {
  const { session, calls, run } = fixture(upload, reply(404), offline);
  await run();
  await run();
  assert.equal(session.snapshot().unavailable, true);
  assert.ok(session.snapshot().receipt);
  assert.equal(calls.length, 2);
  session.reset();
  session.selectArchive(new File(["next"], "next.zip"));
  assert.equal(session.snapshot().receipt, undefined);
  await run();
  assert.equal(calls[2].body.get("File").name, "next.zip");
});

test("untrusted, conflicting or missing identity cannot drive reconciliation or replay", async () => {
  for (const response of [
    offline,
    reply(500),
    reply(201, { id }),
    reply(201, item, packages + "/abcdefghijklmnopqr"),
    reply(201, { ...item, category: "ENC" }, location),
    reply(201, { ...item, absoluteUri: absoluteUri + "/private" }, location),
    reply(201, { ...item, absoluteUri: absoluteUri.slice(0, -1) + "2" }),
    ...[
      location + "?foo",
      location + "#",
      location.replace("https://", "https://user@"),
      location.replace("/catalogue", "/other"),
      location.replace("example", "other"),
    ].map((route) => reply(201, {}, route)),
  ]) {
    const { session, changes, calls, run } = fixture(upload, response);
    await run();
    await run();
    await session.reconcile();
    assert.equal(session.snapshot().status, "unknown");
    assert.ok(!session.snapshot().knownId);
    assert.equal(session.reset(), false);
    assert.equal(calls.length, 2);
    assert.deepEqual(changes, [{ membership: true }]);
  }
});

test("partial acknowledgement survives 404 and contradiction, then recovers edited metadata by ID only", async () => {
  for (const response of [
    reply(201, {}, location),
    reply(201, { id, category, absoluteUri }),
    reply(201, item, location + "?private"),
    reply(201, { ...item, hasPipeline: true }),
    reply(201, { ...item, severity: 3 }),
    () =>
      new Response("{", {
        status: 201,
        headers: { Location: location, "Content-Type": "application/json" },
      }),
  ]) {
    const { session, changes, calls, run } = fixture(
      upload,
      response,
      reply(404),
      reply(200, { ...item, category: "ENC" }),
      reply(200, { ...item, absoluteUri: "urn:other" }),
      reply(200, { ...item, severity: 0 })
    );
    await run();
    for (let i = 0; i < 3; i++) {
      await Promise.all([session.reconcile(), session.reconcile()]);
      await run();
      const state = session.snapshot();
      assert.equal(state.acknowledged, true);
      assert.equal(state.knownId, id);
      assert.equal(state.receipt.absoluteUri, absoluteUri);
      assert.match(state.readError, /Read-only/);
      assert.equal(state.status, "unknown");
    }
    await session.reconcile();
    assert.equal(session.snapshot().item.severity, "0");
    assert.deepEqual(changes, [{ membership: true }]);
    assert.deepEqual(
      calls.slice(2).map((c) => [c.method, c.url]),
      Array(4).fill(["GET", location])
    );
  }
});

test("metadata readback retains the authoritative archive filename and ordered descriptions", async () => {
  const recovered = {
    ...item,
    fileName: "server-name.zip",
    descriptions: [
      { language: null, description: "Stored HTML" },
      { language: "da", description: "<p>Original tekst</p>" },
    ],
  };
  const { session, calls, changes, run } = fixture(
    upload,
    reply(201, {}, location),
    reply(200, recovered)
  );
  await run();
  await session.reconcile();
  const state = session.snapshot();
  assert.equal(state.status, "confirmed");
  assert.equal(state.acknowledged, true);
  assert.equal(state.item.fileName, recovered.fileName);
  assert.deepEqual(state.item.descriptionEntries, recovered.descriptions);
  assert.equal(state.item.severity, severity);
  assert.deepEqual(
    calls.map((c) => [c.method, c.url]),
    [
      ["POST", packages + "/repository"],
      ["POST", packages],
      ["GET", location],
    ]
  );
  assert.deepEqual(changes, [{ membership: true }]);
});

for (const [label, invalid] of [
  ["missing filename", { ...item, fileName: undefined }],
  ["invalid filename", { ...item, fileName: 42 }],
  ["unsafe numeric filename", { ...item, fileName: Number.MAX_SAFE_INTEGER + 1 }],
  ["blank filename", { ...item, fileName: " " }],
  ["missing descriptions", { ...item, descriptions: undefined }],
  ["invalid descriptions", { ...item, descriptions: "not an array" }],
  ["missing filename and descriptions", { ...item, fileName: undefined, descriptions: undefined }],
  ["invalid description entry", { ...item, descriptions: [...item.descriptions, null] }],
  ["invalid description text", { ...item, descriptions: [{ language: null, description: 1 }] }],
  [
    "invalid description language",
    { ...item, descriptions: [{ language: 1, description: "text" }] },
  ],
  [
    "unsafe numeric description language",
    { ...item, descriptions: [{ language: Number.MAX_SAFE_INTEGER + 1, description: "text" }] },
  ],
  [
    "unsafe numeric description text",
    { ...item, descriptions: [{ language: null, description: Number.MAX_SAFE_INTEGER + 1 }] },
  ],
  ["missing description language", { ...item, descriptions: [{ description: "text" }] }],
  ["missing metadata title", { ...item, metaData: { ...item.metaData, title: undefined } }],
  ["invalid metadata title", { ...item, metaData: { ...item.metaData, title: 1 } }],
  [
    "unsafe numeric metadata title",
    { ...item, metaData: { ...item.metaData, title: Number.MAX_SAFE_INTEGER + 1 } },
  ],
  ["missing metadata reference", { ...item, metaData: { ...item.metaData, refId: undefined } }],
  ["invalid severity", { ...item, severity: "18446744073709551616" }],
]) {
  test(`invalid archive readback (${label}) retains the acknowledged write and allows only GET recovery`, async () => {
    const { session, calls, changes, run } = fixture(
      upload,
      reply(201, {}, location),
      reply(200, invalid),
      reply(200, item)
    );
    await run();
    const acknowledged = session.snapshot();
    await Promise.all([session.reconcile(), session.reconcile()]);
    const failed = session.snapshot();
    assert.equal(failed.status, "unknown");
    assert.equal(failed.acknowledged, true);
    assert.equal(failed.knownId, id);
    assert.equal(failed.receipt, acknowledged.receipt);
    assert.equal(failed.evidence, acknowledged.evidence);
    assert.equal(failed.item, undefined);
    assert.match(failed.readError, /Read-only check failed/);
    assert.equal(session.reset(), false);
    await run();
    assert.equal(calls.length, 3);
    await Promise.all([session.reconcile(), session.reconcile()]);
    const recovered = session.snapshot();
    assert.equal(recovered.status, "confirmed");
    assert.equal(recovered.readError, null);
    assert.equal(recovered.item.fileName, item.fileName);
    assert.deepEqual(recovered.item.descriptionEntries, item.descriptions);
    assert.deepEqual(
      calls.map((c) => [c.method, c.url]),
      [
        ["POST", packages + "/repository"],
        ["POST", packages],
        ["GET", location],
        ["GET", location],
      ]
    );
    assert.deepEqual(changes, [{ membership: true }]);
  });
}

for (const descriptions of [null, []]) {
  test(`archive readback accepts nullable edited metadata and ${descriptions === null ? "null" : "empty"} descriptions`, async () => {
    const updated = {
      ...item,
      metaData: { ...item.metaData, title: null, type: null, source: null, refId: null },
      descriptions,
      severity: null,
      hasPipeline: true,
      assignmentStatus: "assigned",
      pipelineBindings: [{ id: `${id}::S101`, pipelineId: "S101" }],
    };
    const { session, calls, run } = fixture(upload, reply(201, {}, location), reply(200, updated));
    await run();
    await session.reconcile();
    const state = session.snapshot();
    assert.equal(state.status, "confirmed");
    assert.equal(state.item.fileName, item.fileName);
    assert.equal(state.item.title, null);
    assert.equal(state.item.type, null);
    assert.equal(state.item.references, null);
    assert.equal(state.item.publication, null);
    assert.deepEqual(state.item.descriptionEntries, []);
    assert.equal(state.item.severity, null);
    assert.deepEqual(state.item.pipelineIds, ["S101"]);
    assert.equal(calls.length, 3);
  });
}

test("archive readback preserves the exact edited uint64 value", async () => {
  const exact = "9007199254740993";
  const response = () =>
    new Response(JSON.stringify({ ...item, severity: exact }).replace(`"${exact}"`, exact), {
      status: 200,
      headers: { "Content-Type": "application/json" },
    });
  const { session, calls, run } = fixture(upload, reply(201, {}, location), response);
  await run();
  await session.reconcile();
  assert.equal(session.snapshot().status, "confirmed");
  assert.equal(session.snapshot().item.severity, exact);
  assert.equal(calls.length, 3);
});

test("archive readback retains the existing missing Severity semantics", async () => {
  const { session, calls, run } = fixture(
    upload,
    reply(201, {}, location),
    reply(200, { ...item, severity: undefined })
  );
  await run();
  await session.reconcile();
  assert.equal(session.snapshot().status, "confirmed");
  assert.equal(session.snapshot().item.severity, null);
  assert.equal(calls.length, 3);
});

for (const token of ["1e0", "1.00000000000000001"]) {
  test(`archive readback rejects noninteger Severity JSON token ${token}`, async () => {
    const invalid = () =>
      new Response(JSON.stringify(item).replace(`"${severity}"`, token), {
        status: 200,
        headers: { "Content-Type": "application/json" },
      });
    const { session, calls, run } = fixture(
      upload,
      reply(201, {}, location),
      invalid,
      reply(200, item)
    );
    await run();
    await session.reconcile();
    assert.equal(session.snapshot().status, "unknown");
    assert.equal(session.snapshot().acknowledged, true);
    assert.match(session.snapshot().readError, /Read-only check failed/);
    await session.reconcile();
    assert.equal(session.snapshot().status, "confirmed");
    assert.equal(session.snapshot().item.severity, severity);
    assert.deepEqual(
      calls.map((call) => call.method),
      ["POST", "POST", "GET", "GET"]
    );
  });
}

test("ordinary and manual source readbacks retain their existing non-archive projection", async () => {
  const manual = { ...item, category: "GeneralSubmission", descriptions: undefined };
  const api = transport(reply(200, manual), reply(201, {}, location), reply(200, manual));
  const ordinary = await api.catalogue.package(id);
  const service = createManualPackageService(api);
  const session = createPackageCreationSession({ ...api, service, onState() {} });
  await session.submit({ category: manual.category, absoluteUri: manual.absoluteUri });
  assert.equal(session.snapshot().status, "unknown");
  await session.reconcile();
  const state = session.snapshot();
  assert.equal(state.status, "confirmed");
  assert.equal(Object.hasOwn(ordinary, "fileName"), false);
  assert.equal(Object.hasOwn(state.item, "fileName"), false);
  assert.equal(state.item.sourceReadback, manual.absoluteUri);
  assert.deepEqual(state.item.descriptionEntries, []);
  assert.deepEqual(
    api.calls.map((call) => call.method),
    ["GET", "POST", "GET"]
  );
});

test("unexpected success or server error can only be checked by trusted ID", async () => {
  for (const response of [reply(200, item), reply(503, {}, location)]) {
    const { session, calls, run } = fixture(upload, response, reply(200, item));
    await run();
    await run();
    assert.equal(session.snapshot().acknowledged, false);
    await session.reconcile();
    assert.equal(session.snapshot().status, "confirmed");
    assert.deepEqual(
      calls.map((c) => c.method),
      ["POST", "POST", "GET"]
    );
  }
});

test("late upload, create and reconciliation cannot publish after disposal or suspension", async () => {
  for (const retire of ["destroy", "suspendArchive"]) {
    for (const stage of [0, 1, 2]) {
      const { promise, resolve } = Promise.withResolvers();
      const { session, calls, states, run } = fixture(
        ...[upload, reply(201, {}, location)].slice(0, stage),
        () => promise
      );
      const pending = run();
      await tick();
      const reading = stage === 2 && session.reconcile();
      await tick();
      const count = states.length;
      session[retire]();
      if (stage === 2) assert.equal(calls.at(-1).signal.aborted, true);
      resolve([upload, created, reply(200, item)][stage]());
      await Promise.all([pending, reading]);
      assert.equal(calls.length, stage + 1);
      assert.equal(states.length, count);
    }
  }
});

class Control extends EventTarget {
  constructor(tagName = "div") {
    super();
    this.tagName = tagName.toUpperCase();
  }
  nodes = new Map();
  querySelector(selector) {
    if (!this.nodes.has(selector)) this.nodes.set(selector, new Control());
    return this.nodes.get(selector);
  }
  value = "";
  textContent = "";
  childNodes = [];
  attributes = new Map();
  style = {};
  setAttribute(name, value) {
    this.attributes.set(name, value);
  }
  removeAttribute(name) {
    this.attributes.delete(name);
  }
  append(...children) {
    this.childNodes.push(...children);
  }
  replaceChildren(...children) {
    this.childNodes = children;
  }
  click() {
    if (!this.disabled) this.dispatchEvent(new Event("click"));
  }
  focus() {
    this.focused = true;
  }
  remove() {}
}

function mount(
  t,
  api,
  {
    failMap = false,
    readCategories = async () => categories,
    searchReferences,
    initialArchive = true,
    confirmDraft = false,
    manualGeometry = false,
  } = {}
) {
  const controls = new Map();
  function get(name) {
    if (!controls.has(name)) controls.set(name, new Control());
    return controls.get(name);
  }
  const root = get("root");
  root.querySelector = (selector) => get(selector.match(/="([^"]+)"/)[1]);
  get("form").elements = { namedItem: get };
  get("form").reset = () => {};
  const old = { window: globalThis.window, document: globalThis.document };
  globalThis.window = new EventTarget();
  globalThis.document = {
    createElement(tag) {
      if (tag === "section" && !root.innerHTML) return root;
      if (tag === "template")
        return { content: { childNodes: [{ nodeType: 1, tagName: "SCRIPT" }] } };
      return new Control(tag);
    },
    createDocumentFragment: () => new Control(),
  };
  let editing;
  const prompts = [];
  const page = createPackageCreatorPage({
    ...api,
    readCategories,
    searchReferences,
    confirm(message) {
      prompts.push(message);
      return confirmDraft;
    },
    basemapSettings: { getValue() {}, getThemeMode() {}, subscribe: () => () => {} },
    createMap({ onPreviewState, onReady, onSketchState }) {
      if (failMap) {
        failMap = false;
        throw new Error("WebGL offline");
      }
      const overlay = createPackageGeometryOverlay({
        source: createPackageGeometrySource({ catalogue: api.catalogue }),
        onStatus: onPreviewState,
        renderer: {
          clear() {},
          stop() {},
          destroy() {},
          replace() {},
          prepare: ({ aoi }) => ({ graphics: aoi ? [{}] : [], detailCount: aoi ? 1 : 0 }),
        },
      });
      onReady(manualGeometry, manualGeometry ? "" : "Sketch unavailable");
      if (manualGeometry)
        onSketchState({
          mode: "aoi",
          drawing: false,
          aoi: polygon,
          aoiCount: 1,
          activeCount: 1,
          visibleCount: 1,
          hasDraft: true,
          showInactive: true,
        });
      return {
        view: null,
        clear() {},
        setCalculatedPreview() {},
        setEditing(value) {
          editing = value;
        },
        showPackage: overlay.setPackage,
        destroy: overlay.destroy,
      };
    },
  });
  t.after(() => {
    page.destroy();
    Object.assign(globalThis, old);
  });
  page.activate();
  assert.equal(get("manualMode").attributes.get("aria-pressed"), "true");
  if (initialArchive) {
    get("archiveMode").click();
    assert.equal(get("mapTools").hidden, true);
    assert.equal(get("fields").hidden, true);
    assert.equal(get("coordinateOpen").hidden, true);
  }
  function select() {
    get("archiveFile").files = [file];
    get("archiveFile").dispatchEvent(new Event("change"));
    assert.equal(editing ?? false, false);
  }
  return { page, get, select, prompts };
}

const polygon = {
  rings: [
    [
      [12, 55],
      [12, 56],
      [13, 56],
      [13, 55],
      [12, 55],
    ],
  ],
  spatialReference: { wkid: 4326 },
};
const geometry = reply(200, {
  aoi: polygon,
  detailedGeometry: { points: [], curves: null, surfaces: polygon },
});

test("the public ZIP example stays local until explicit import", async (t) => {
  const api = transport(upload, created, geometry);
  const { get, page } = mount(t, api);
  await tick();
  const link = get("example");
  assert.match(page.element.innerHTML, /<a data-creator="example" download>Download example ZIP/);
  assert.equal(link.href, "/samples/ExamplePackage.zip");
  const bytes = await readFile(new URL(`../../../public${link.href}`, import.meta.url));
  assert.equal(
    createHash("sha256").update(bytes).digest("hex"),
    "6060b91e007863936fb643bf0feabf3bb21db4996184f0c0eb3bc3e38056bb90"
  );
  link.click();
  assert.equal(page.allowLeave(), true);
  assert.equal(get("import").disabled, true);
  const sample = new File([bytes], "ExamplePackage.zip");
  get("archiveFile").files = [sample];
  get("archiveFile").dispatchEvent(new Event("change"));
  assert.equal(get("import").disabled, false);
  link.click();
  assert.equal(api.calls.length, 0);
  get("import").click();
  await tick();
  const uploaded = api.calls[0].body.get("File");
  assert.equal(uploaded.name, sample.name);
  assert.deepEqual(JSON.parse(api.calls[1].body), {
    category,
    absoluteUri,
    importFromArchive: true,
  });
  assert.deepEqual(Buffer.from(await uploaded.arrayBuffer()), bytes);
  assert.equal(get("result").hidden, false);
  assert.deepEqual(
    api.calls.map((call) => call.method),
    ["POST", "POST", "GET"]
  );
});

test("Creator shares category retries, guards pending and uncertain uploads and keeps manual mode independent", async (t) => {
  let reads = 0;
  const api = transport(offline);
  const { get, page, select, prompts } = mount(t, api, {
    async readCategories() {
      if (++reads === 1) throw new Error("offline");
      if (reads === 2) return [{ id: "GeneralSubmission" }, { id: "workzone" }];
      return categories;
    },
  });
  await tick();
  assert.match(get("archiveCategory").textContent, /offline/);
  assert.match(page.element.innerHTML, /Import ZIP archive/);
  assert.match(page.element.innerHTML, /prepared ZIP archive .*16 MiB compressed/);
  assert.match(page.element.innerHTML, /ZIP requirements/);
  assert.match(page.element.innerHTML, /workzone\.json .*caseNumber .*aoi\.geojson .*WGS 84/);
  assert.doesNotMatch(page.element.innerHTML, /WorkZone/);
  assert.match(page.element.innerHTML, /dc-archive-help dc-archive-category dc-archive-selection/);
  get("retryArchiveCategory").click();
  await tick();
  assert.equal(get("archiveFile").disabled, true);
  assert.match(get("archiveCategory").textContent, /required category is missing/);
  assert.doesNotMatch(get("archiveCategory").textContent, /WorkZone/);
  assert.equal(get("reloadCategories").hidden, true);
  get("retryArchiveCategory").click();
  await tick();
  assert.equal(reads, 3);
  assert.equal(get("archiveCategory").textContent, "");
  assert.match(page.element.innerHTML, /type="file"[^>]+aria-describedby/);
  select();
  assert.equal(get("import").focused, true);
  assert.match(get("selection").textContent, /A.ZIP.*9 bytes/);
  assert.equal(page.allowLeave(), false);
  get("manualMode").click();
  assert.equal(get("fields").hidden, true);
  assert.equal(api.calls.length, 0);
  get("import").click();
  get("import").click();
  assert.equal(page.allowLeave(), false);
  await tick();
  assert.equal(get("manualMode").disabled, true);
  assert.equal(get("clearArchive").disabled, true);
  assert.equal(page.allowLeave(), false);
  get("abandon").click();
  assert.match(prompts.at(-1), /duplicate attachment/);
  assert.equal(api.calls.length, 1);
});

for (const failMap of [false, true]) {
  test(`stored geometry retry is read-only with initial map failure = ${failMap}`, async (t) => {
    const api = transport(upload, created, offline, geometry);
    const { get, page, select } = mount(t, api, { failMap });
    await tick();
    select();
    get("import").click();
    await tick();
    assert.equal(get("result").hidden, false);
    assert.ok(
      get("resultFields").childNodes.some((node) => node.textContent === item.metaData.title)
    );
    const section = get("description").childNodes[0];
    assert.equal(section.childNodes.at(-1).childNodes[0].childNodes.length, 0);
    assert.equal(get("status").focused, true);
    if (failMap) {
      assert.match(get("mapStatus").textContent, /WebGL/);
      assert.equal(api.calls.length, 2);
      get("retryPreview").click();
      await tick();
    }
    assert.equal(get("retryPreview").hidden, false);
    assert.match(get("mapStatus").textContent, /unavailable/);
    assert.equal(get("retryHelp").hidden, false);
    assert.equal(get("references").open, false);
    assert.match(get("status").textContent, /ALT-003-26 created/);
    get("retryPreview").click();
    get("retryPreview").click();
    await tick();
    assert.equal(get("retryPreview").hidden, true);
    assert.match(get("mapStatus").textContent, /AOI displayed/);
    assert.equal(get("retryHelp").hidden, true);
    assert.deepEqual(
      api.calls.map((c) => [c.method, c.url]),
      [
        ["POST", packages + "/repository"],
        ["POST", packages],
        ["GET", location + "/geometry"],
        ["GET", location + "/geometry"],
      ]
    );
    assert.deepEqual(api.changes, [{ membership: false }]);
    assert.equal(page.allowLeave(), true);
    get("another").click();
    assert.equal(get("import").disabled, true);
    get("manualMode").click();
    assert.equal(get("fields").hidden, false);
  });
}

test("normal page import reads geometry once without requiring Sketch or duplicating metadata", async (t) => {
  const api = transport(upload, created, geometry);
  const { get, select, page } = mount(t, api);
  await tick();
  select();
  get("import").click();
  await tick();
  assert.deepEqual(
    api.calls.map((call) => call.url),
    [packages + "/repository", packages, location + "/geometry"]
  );
  assert.equal(get("fit").disabled, false);
  assert.equal(get("retryPreview").hidden, true);
  page.deactivate();
  page.activate();
  assert.equal(get("manualMode").attributes.get("aria-pressed"), "true");
  assert.equal(get("result").hidden, true);
});

test("page preserves acknowledgement and source through failure and checks metadata before geometry", async (t) => {
  const api = transport(upload, reply(201, {}, location), offline, reply(200, item), geometry);
  const { get, select, page } = mount(t, api);
  await tick();
  select();
  get("import").click();
  await tick();
  assert.match(get("status").textContent, /acknowledged/);
  assert.match(get("status").textContent, /Do not import again/);
  assert.match(get("status").textContent, /reads metadata only/);
  assert.equal(api.calls.length, 2);
  assert.equal(page.allowLeave(), false);
  get("reconcile").click();
  await tick();
  assert.match(get("status").textContent, /acknowledged.*Read-only check failed/);
  assert.equal(get("import").disabled, true);
  get("reconcile").click();
  await tick();
  assert.deepEqual(
    api.calls.map((call) => call.url),
    [packages + "/repository", packages, location, location, location + "/geometry"]
  );
  assert.equal(get("result").hidden, false);
  assert.ok(get("resultFields").childNodes.some((node) => node.textContent === item.fileName));
  assert.deepEqual(api.changes, [{ membership: true }]);
});

test("forced departure during upload prevents late creation and retains uncertainty on return", async (t) => {
  const { promise, resolve } = Promise.withResolvers();
  const api = transport(() => promise, created);
  const { page, get, select } = mount(t, api);
  await tick();
  select();
  get("import").click();
  page.deactivate();
  resolve(upload());
  await tick();
  page.activate();
  assert.equal(api.calls.length, 1);
  assert.match(get("status").textContent, /Upload outcome unknown/);
  assert.equal(page.allowLeave(), false);
});

test("a transport deadline never implies that upload or creation rolled back", async () => {
  const timeout = ({ signal }) =>
    new Promise((resolve, reject) => {
      signal.addEventListener("abort", () => reject(signal.reason));
      setTimeout(resolve, 50);
    });
  for (const stage of ["upload", "create"]) {
    const client = createCatalogueClient({
      fetchImpl: (url, options) =>
        stage === "create" && url.endsWith("/repository") ? upload() : timeout(options),
    });
    const archiveService = createArchivePackageService({ client, timeoutMs: 5 });
    const session = createPackageCreationSession({
      archiveService,
      onState() {},
      onCatalogueChange() {},
    });
    session.reset({ archive: true });
    session.selectArchive(file);
    await session.importArchive(categories);
    assert.equal(session.snapshot().stage, stage);
    assert.equal(session.snapshot().status, "unknown");
    assert.equal(session.reset(), false);
  }
});

test("an empty stored result offers read-only recovery and reset retires the pending preview", async (t) => {
  const { promise, resolve } = Promise.withResolvers();
  const api = transport(
    upload,
    created,
    reply(200, { aoi: null, detailedGeometry: null }),
    () => promise
  );
  const { get, select } = mount(t, api);
  await tick();
  select();
  get("import").click();
  await tick();
  assert.equal(get("retryPreview").hidden, false);
  assert.match(get("mapStatus").textContent, /No Package geometry/);
  get("retryPreview").click();
  get("another").click();
  assert.equal(api.calls.at(-1).signal.aborted, true);
  resolve(geometry());
  await tick();
  assert.equal(get("result").hidden, true);
  assert.equal(get("geometryPanel").hidden, true);
  assert.equal(get("retryPreview").hidden, true);
  assert.equal(api.calls.length, 4);
});

test("an invalid selection explains replacement without sending an upload", async (t) => {
  const api = transport();
  const { get } = mount(t, api);
  await tick();
  get("archiveFile").files = [{ name: "empty.zip", size: 0 }];
  get("archiveFile").dispatchEvent(new Event("change"));
  assert.equal(get("archiveFile").attributes.get("aria-invalid"), "true");
  assert.match(get("status").textContent, /must not be empty.*Clear the selection/);
  assert.equal(get("clearArchive").focused, true);
  assert.equal(get("import").disabled, true);
  assert.equal(api.calls.length, 0);
});

test("archive references are sent only with creation and are checked on read-only recovery", async () => {
  const ids = ["target-A", "target-B"];
  const f = fixture(upload, created, reply(200, { ...item, referencedPackageIds: ids }));
  await f.session.importArchive(categories, ids);
  assert.equal(f.session.snapshot().status, "unknown");
  assert.deepEqual(JSON.parse(f.calls[1].body).referencedPackageIds, ids);
  assert.equal(f.calls[0].body.has("referencedPackageIds"), false);
  await f.session.reconcile();
  assert.equal(f.session.snapshot().status, "confirmed");
  assert.equal(f.calls[2].method, "GET");
});

test("definite archive rejection permits reference correction without another upload", async () => {
  const ids = ["target-A", "target-B"];
  const f = fixture(
    upload,
    reply(400, { title: "Unknown reference" }),
    reply(201, {
      ...item,
      referencedPackageIds: ["target-B"],
    })
  );
  await f.session.importArchive(categories, ids);
  assert.equal(f.session.snapshot().status, "rejected");
  await f.session.importArchive(categories, ["target-B"]);
  assert.equal(f.session.snapshot().status, "confirmed");
  assert.deepEqual(
    f.calls.map(({ url }) => url),
    [packages + "/repository", packages, packages]
  );
  assert.deepEqual(JSON.parse(f.calls[2].body).referencedPackageIds, ["target-B"]);
});

const referencePage = async () => ({
  items: [
    { id: "target-A", shortId: "A", title: "First" },
    { id: "target-B", shortId: "B", title: "Second" },
  ],
  page: 0,
  pageSize: 25,
  total: 2,
});

function pickerControls(page, get) {
  const panel = get("packageReferences").childNodes[0];
  const trigger = panel.querySelector("[data-manage]");
  const dialog = page.element.childNodes.find(({ tagName }) => tagName === "CALCITE-DIALOG");
  return {
    trigger,
    dialog,
    summary: panel.querySelector("[data-summary]"),
    async choose(...indexes) {
      trigger.click();
      await tick();
      for (const index of indexes) {
        const checkbox = dialog.querySelector("[data-results]").childNodes[index].childNodes[0];
        checkbox.checked = true;
        checkbox.dispatchEvent(new Event("change"));
      }
    },
    apply() {
      dialog.querySelector("[data-apply]").click();
      dialog.dispatchEvent(new Event("calciteDialogClose"));
    },
  };
}

test("Creator modal supplies only applied references to manual creation and locks while pending", async (t) => {
  const pending = Promise.withResolvers();
  const api = transport(() => pending.promise);
  api.service = createManualPackageService({ client: api.client, catalogue: api.catalogue });
  const { page, get } = mount(t, api, {
    initialArchive: false,
    searchReferences: referencePage,
    manualGeometry: true,
  });
  const originalFormData = globalThis.FormData;
  globalThis.FormData = class {
    *[Symbol.iterator]() {
      yield ["absoluteUri", absoluteUri];
    }
  };
  t.after(() => {
    globalThis.FormData = originalFormData;
  });
  await tick();
  const picker = pickerControls(page, get);
  await picker.choose(1, 0);
  assert.equal(get("submit").disabled, true);
  get("form").dispatchEvent(new Event("submit", { cancelable: true }));
  assert.equal(api.calls.length, 0);
  assert.equal(picker.summary.childNodes.length, 0);
  picker.apply();
  assert.equal(picker.summary.childNodes.length, 2);
  assert.equal(get("submit").disabled, false);
  get("form").dispatchEvent(new Event("submit", { cancelable: true }));
  await tick();
  assert.deepEqual(JSON.parse(api.calls[0].body).referencedPackageIds, ["target-B", "target-A"]);
  assert.equal(picker.trigger.disabled, true);
  pending.resolve(reply(400, { title: "Rejected" })());
  await tick();
  assert.equal(picker.trigger.disabled, false);
  assert.equal(picker.summary.childNodes.length, 2);
});

test("Creator mode transition discards applied references; archive sends the new applied IDs only with creation", async (t) => {
  const api = transport(
    upload,
    reply(201, { ...item, referencedPackageIds: ["target-B"] }),
    geometry
  );
  const { page, get, select, prompts } = mount(t, api, {
    initialArchive: false,
    confirmDraft: true,
    searchReferences: referencePage,
  });
  await tick();
  const picker = pickerControls(page, get);
  await picker.choose(0);
  picker.apply();
  assert.equal(picker.summary.childNodes.length, 1);
  get("archiveMode").click();
  assert.equal(prompts.length, 1);
  assert.equal(picker.summary.childNodes.length, 0);
  select();
  await picker.choose(1);
  assert.equal(get("import").disabled, true);
  get("import").click();
  assert.equal(api.calls.length, 0);
  picker.apply();
  assert.equal(get("import").disabled, false);
  get("import").click();
  await tick();
  assert.equal(api.calls[0].body.has("referencedPackageIds"), false);
  assert.deepEqual(JSON.parse(api.calls[1].body).referencedPackageIds, ["target-B"]);
  assert.equal(get("result").hidden, false);
  assert.equal(picker.trigger.disabled, true);
});
