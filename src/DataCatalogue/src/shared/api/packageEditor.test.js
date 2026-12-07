import assert from "node:assert/strict";
import test from "node:test";
import { createCatalogueClient } from "./catalogueClient.js";
import { createCatalogueService } from "./catalogueService.js";
import { PACKAGE_EDIT_FIELDS } from "../domain/packageMetadata.js";
import { serializePackageEdit } from "./packageEditor.js";

const ID = "opaque Package/id";
const TIME = "2026-12-01T10:00:00.1234567+00:00";
const OPEN = "a".repeat(64);
const SAVED = "B".repeat(64);
const META = { title: "Harbour", type: " Survey ", source: "Office", refId: "REF-01" };
const SOURCE = { fileName: "harbour.zip", absoluteUri: "/synthetic/harbour.zip" };

function wire({
  current = "9007199254740993",
  original = "9007199254740993",
  metadata = META,
  revision = OPEN,
  fields = PACKAGE_EDIT_FIELDS,
  modified = [],
  category = "GeneralSubmission",
  reason = null,
  status = "notAssigned",
  severityAvailable = true,
} = {}) {
  const values = {
    id: ID,
    category,
    ...SOURCE,
    metaData: metadata === null ? null : { shortId: "GS-042", ...metadata },
    lastUpdatedUtc: TIME,
    hasPipeline: false,
    pipelineBindings: [],
    assignmentStatus: status,
    severity: "$CURRENT",
    editContext: {
      original: {
        metaData: META,
        ...SOURCE,
        createdAtUtc: TIME,
        severity: "$ORIGINAL",
        severityAvailable,
      },
      editRevision: revision,
      editableFields: fields,
      modifiedFields: modified,
      readOnlyReason: reason,
      comparisonScope: "metadataAndSeverity",
    },
  };
  return JSON.stringify(values).replace('"$CURRENT"', current).replace('"$ORIGINAL"', original);
}

function fixture(replies) {
  const calls = [];
  const service = createCatalogueService(
    createCatalogueClient({
      baseUrl: "/api",
      credentials: "include",
      async fetchImpl(url, options) {
        calls.push({ url, ...options });
        const reply = replies.shift();
        assert.ok(reply !== undefined, "unexpected request");
        return reply instanceof Response
          ? reply
          : new Response(reply, {
              headers: { "Content-Type": "application/json" },
            });
      },
    })
  );
  return { service, calls };
}

test("Editor opt-in and sparse PATCH preserve exact wire integers, revision case, raw values and source", async () => {
  const title = '  <New> "label" 🚢  ';
  const { service, calls } = fixture([
    wire(),
    wire({
      current: "18446744073709551614",
      metadata: { ...META, title, refId: null },
      revision: SAVED,
      modified: ["metaData.title", "metaData.refId", "severity"],
    }),
  ]);
  const item = await service.packageEditContext(ID);
  assert.equal(item.severity, "9007199254740993");
  assert.equal(item.editContext.current["metaData.type"], " Survey ");
  const receipt = await service.savePackageEdit(item, {
    "metaData.title": title,
    "metaData.refId": null,
    severity: "18446744073709551614",
  });
  assert.equal(receipt.title, title);
  assert.equal(receipt.editContext.editRevision, SAVED);
  assert.deepEqual(receipt.editContext.original, item.editContext.original);
  assert.deepEqual(
    calls.map(({ url, method, credentials }) => [url, method, credentials]),
    [
      ["/api/v1/packages/opaque%20Package%2Fid?includeEditContext=true", "GET", "include"],
      ["/api/v1/packages/opaque%20Package%2Fid", "PATCH", "include"],
    ]
  );
  assert.equal(calls[1].headers["Content-Type"], "application/json");
  assert.equal(
    calls[1].body,
    `{"expectedRevision":"${OPEN}","metaData":{"title":${JSON.stringify(title)},"refId":null},"severity":18446744073709551614}`
  );
});

test("Editor rejects nonintegral and quoted Severity tokens before Number rounding", async () => {
  for (const token of [
    "-0",
    "-1",
    "1.0",
    "1.00000000000000001",
    "1e0",
    '"1"',
    "true",
    "9007199254740993.0",
    "18446744073709551616",
  ]) {
    for (const invalid of [{ current: token }, { original: token }]) {
      const { service, calls } = fixture([wire(invalid)]);
      await assert.rejects(service.packageEditContext(ID), /invalid JSON/);
      assert.equal(calls.length, 1);
    }
  }
  for (const token of [
    "0",
    "9007199254740991",
    "9007199254740993",
    "18446744073709551614",
    "18446744073709551615",
    "null",
  ]) {
    const { service } = fixture([wire({ current: token, original: token })]);
    const item = await service.packageEditContext(ID);
    assert.equal(item.editContext.original.values.severity, token === "null" ? null : token);
    assert.equal(item.severity, item.editContext.original.values.severity);
  }
});

test("Editor uses raw nulls, validates comparison, and degrades to read-only display for old servers", async () => {
  const fields = PACKAGE_EDIT_FIELDS.slice(0, -1);
  const missing = JSON.parse(wire());
  delete missing.editContext;
  const { service, calls } = fixture([
    wire({ metadata: null, modified: fields }),
    wire({
      original: "null",
      severityAvailable: false,
      revision: null,
      fields: [],
      modified: null,
      reason: "originalUnavailable",
    }),
    wire({ status: "discarded", fields: [], reason: "discarded" }),
    JSON.stringify(missing),
    new Response(null, { status: 400 }),
    JSON.stringify(missing),
    new Response(null, { status: 403 }),
  ]);
  const cleared = await service.packageEditContext(ID);
  assert.equal(cleared.title, SOURCE.fileName);
  assert.ok(fields.every((field) => cleared.editContext.current[field] === null));
  assert.equal(
    (await service.packageEditContext(ID)).editContext.original.severityAvailable,
    false
  );
  assert.equal((await service.packageEditContext(ID)).editContext.readOnlyReason, "discarded");
  assert.equal((await service.packageEditContext(ID, { forDisplay: true })).editContext, null);
  assert.equal((await service.packageEditContext(ID, { forDisplay: true })).editContext, null);
  await assert.rejects(service.packageEditContext(ID, { forDisplay: true }), { status: 403 });
  assert.equal(calls.length, 7);
  assert.equal(calls[5].url, "/api/v1/packages/opaque%20Package%2Fid");
  for (const invalid of [
    wire({ modified: ["severity"] }),
    wire({ fields: ["severity", "severity"] }),
    wire({ fields: ["actor"] }),
    wire({ revision: "invalid" }),
    wire({ status: "discarded" }),
    wire().replace("metadataAndSeverity", "everything"),
    wire().replace("/synthetic/harbour.zip", "https://user:pass@example.com/private"),
    wire().replace(ID, "another package"),
  ]) {
    await assert.rejects(fixture([invalid]).service.packageEditContext(ID), /invalid|different/);
  }
});

test("Sparse edit excludes unchanged legacy fields and rejects prohibited text and non-uint64 drafts", async () => {
  const { service, calls } = fixture([
    wire({ metadata: { ...META, type: "\tlegacy" }, modified: ["metaData.type"] }),
    wire({ fields: ["metaData.title", "severity"], category: "ENC" }),
  ]);
  const general = await service.packageEditContext(ID);
  assert.equal(
    serializePackageEdit(general, { "metaData.type": "\tlegacy", "metaData.title": null }),
    `{"expectedRevision":"${OPEN}","metaData":{"title":null}}`
  );
  for (const value of ["  ", "\ud800", "A\u0000B", "🚢".repeat(257)]) {
    await assert.rejects(
      service.savePackageEdit(general, { "metaData.title": value }),
      /valid changed/
    );
  }
  for (const value of [null, 1, "-1", "1e0", "1.0", "18446744073709551616"]) {
    await assert.rejects(service.savePackageEdit(general, { severity: value }), /valid changed/);
  }
  await assert.rejects(service.savePackageEdit(general, {}), /valid changed/);
  const imported = await service.packageEditContext(ID);
  await assert.rejects(
    service.savePackageEdit(imported, { "metaData.title": null }),
    /valid changed/
  );
  await assert.rejects(
    service.savePackageEdit(imported, { "metaData.type": "other" }),
    /valid changed/
  );
  assert.equal(calls.length, 2);
});

test("An invalid receipt cannot overwrite omitted values and a 409 preserves the structured reason", async () => {
  const { service, calls } = fixture([
    wire(),
    wire({
      metadata: { ...META, title: "Edited", type: "Wrong" },
      revision: SAVED,
      modified: ["metaData.title", "metaData.type"],
    }),
    new Response('{"reason":"staleRevision","status":409}', {
      status: 409,
      headers: { "Content-Type": "application/problem+json" },
    }),
  ]);
  const item = await service.packageEditContext(ID);
  await assert.rejects(
    service.savePackageEdit(item, { "metaData.title": "Edited" }),
    /invalid Package edit receipt/
  );
  await assert.rejects(service.savePackageEdit(item, { "metaData.title": "Edited" }), {
    status: 409,
    reason: "staleRevision",
  });
  assert.deepEqual(
    calls.map(({ method }) => method),
    ["GET", "PATCH", "PATCH"]
  );
});
