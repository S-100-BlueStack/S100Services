import assert from "node:assert/strict";
import test from "node:test";
import { createCatalogueClient } from "./catalogueClient.js";
import { createCatalogueService } from "./catalogueService.js";
import { PACKAGE_EDIT_FIELDS } from "../domain/packageMetadata.js";
import { serializePackageEdit } from "./packageEditor.js";

const ID = "opaque Package/id";
const TIME = "2026-12-01T10:00:00.1234567+00:00";
const OPEN = "A".repeat(64);
const SAVED = "B".repeat(64);
const META = { title: "Harbour", type: " Survey ", source: "Office", refId: "REF-01" };
const SOURCE = { fileName: "harbour.zip", absoluteUri: "/synthetic/harbour.zip" };

function wire({
  current = "9007199254740993",
  original = "9007199254740993",
  metadata = META,
  revision = OPEN,
  fields,
  modified = [],
  category = "GeneralSubmission",
  reason = null,
  status = "notAssigned",
  pipelineBindings = [],
  severityAvailable = true,
  descriptions = null,
  originalDescriptions = null,
  originalAvailable = true,
  contractVersion = 2,
  scope = category === "GeneralSubmission"
    ? "metadataSeverityAndDescriptions"
    : "metadataAndSeverity",
  descriptionReason = reason ?? (category === "GeneralSubmission" ? null : "importedCategory"),
} = {}) {
  const values = {
    id: ID,
    category,
    ...SOURCE,
    metaData: metadata === null ? null : { shortId: "GS-042", ...metadata },
    lastUpdatedUtc: TIME,
    hasPipeline: pipelineBindings.length > 0,
    pipelineBindings,
    assignmentStatus: status,
    severity: "$CURRENT",
    descriptions,
    editContext: {
      contractVersion,
      descriptionEdit: { readOnlyReason: descriptionReason },
      original: originalAvailable
        ? {
            metaData: META,
            ...SOURCE,
            createdAtUtc: TIME,
            severity: "$ORIGINAL",
            severityAvailable,
            ...(scope === "metadataSeverityAndDescriptions"
              ? { descriptionSnapshot: { entries: originalDescriptions } }
              : {}),
          }
        : null,
      editRevision: revision,
      editableFields:
        fields ??
        (reason
          ? []
          : [...PACKAGE_EDIT_FIELDS, ...(descriptionReason === null ? ["descriptions"] : [])]),
      modifiedFields: modified,
      readOnlyReason: reason,
      comparisonScope: scope,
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
      [
        "/api/v1/packages/opaque%20Package%2Fid?includeEditContext=true&contractVersion=2",
        "GET",
        "include",
      ],
      ["/api/v1/packages/opaque%20Package%2Fid?contractVersion=2", "PATCH", "include"],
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
    wire({ revision: "a".repeat(64) }),
    wire({ revision: "G".repeat(64) }),
    wire({ status: "discarded" }),
    wire({ scope: "everything" }),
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

test("Version 2 acknowledges category policy and conditional original snapshots", async () => {
  for (const category of [
    "NoticeToMariners",
    "MarineAggregateExtraction",
    "WorkZone",
    "ENC",
    "Landdata",
    "CoastAndRock",
  ]) {
    const { service } = fixture([
      wire({
        category,
        fields: ["metaData.title", "severity"],
        descriptions: [{ language: null, description: "<p>Read only</p>" }],
      }),
    ]);
    const item = await service.packageEditContext(ID);
    assert.deepEqual(item.editContext.editableFields, ["metaData.title", "severity"]);
    assert.equal(item.editContext.descriptionReadOnlyReason, "importedCategory");
    assert.equal(Object.hasOwn(item.editContext.original, "descriptions"), false);
  }
  for (const entries of [null, []]) {
    const { service } = fixture([
      wire({
        descriptions: entries,
        status: "assigned",
        pipelineBindings: [{ id: "fixture-binding", pipelineId: "fixture-workstream" }],
      }),
    ]);
    assert.deepEqual(
      (await service.packageEditContext(ID)).editContext.currentDescriptions,
      entries
    );
  }
  const malformed = [{ language: null, description: null }];
  const oversized = [{ language: "", description: "x".repeat(9000) }];
  const { service } = fixture([
    wire({
      descriptions: malformed,
      scope: "metadataAndSeverity",
      descriptionReason: "descriptionDataUnavailable",
    }),
    wire({
      descriptions: oversized,
      descriptionReason: "descriptionLimitExceeded",
      modified: ["descriptions"],
    }),
    wire({
      originalAvailable: false,
      revision: null,
      modified: null,
      reason: "originalUnavailable",
    }),
    wire({
      status: "discarded",
      reason: "discarded",
      descriptions: oversized,
      modified: ["descriptions"],
    }),
    wire({ category: "Other", reason: "unsupportedCategory" }),
  ]);
  const invalidRetained = await service.packageEditContext(ID);
  assert.equal(invalidRetained.editContext.currentDescriptions, undefined);
  assert.deepEqual(invalidRetained.editContext.editableFields, PACKAGE_EDIT_FIELDS);
  assert.match(
    serializePackageEdit(invalidRetained, { "metaData.title": "Still editable" }),
    /Still editable/
  );
  const legacy = await service.packageEditContext(ID);
  assert.deepEqual(legacy.editContext.currentDescriptions, oversized);
  assert.deepEqual(legacy.editContext.modifiedFields, ["descriptions"]);
  assert.deepEqual(legacy.editContext.editableFields, PACKAGE_EDIT_FIELDS);
  const unavailable = await service.packageEditContext(ID);
  assert.equal(unavailable.editContext.original, null);
  assert.equal(unavailable.editContext.modifiedFields, null);
  assert.equal(unavailable.editContext.comparisonScope, "metadataSeverityAndDescriptions");
  assert.deepEqual((await service.packageEditContext(ID)).editContext.editableFields, []);
  assert.equal(
    (await service.packageEditContext(ID)).editContext.descriptionReadOnlyReason,
    "unsupportedCategory"
  );
});

test("Strict edit version and description permissions fail closed", async () => {
  const valid = () => JSON.parse(wire({ current: "0", original: "0" }));
  const cases = [
    (item) => {
      delete item.editContext.contractVersion;
    },
    (item) => {
      item.editContext.contractVersion = 1;
    },
    (item) => {
      item.editContext.contractVersion = "2";
    },
    (item) => {
      item.editContext.contractVersion = 3;
    },
    (item) => {
      delete item.editContext.original.descriptionSnapshot.entries;
    },
    (item) => {
      delete item.editContext.descriptionEdit.readOnlyReason;
    },
    (item) => {
      item.editContext.descriptionEdit.readOnlyReason = "importedCategory";
    },
    (item) => {
      item.editContext.descriptionEdit.readOnlyReason = "descriptionLimitExceeded";
    },
    (item) => {
      item.editContext.editableFields.reverse();
    },
    (item) => {
      item.editContext.modifiedFields = ["descriptions"];
    },
    (item) => {
      item.descriptions = [{ description: "Missing language" }];
    },
    (item) => {
      item.descriptions = Array(17).fill({ language: null, description: "x" });
    },
  ];
  for (const change of cases) {
    const payload = valid();
    change(payload);
    const { service, calls } = fixture([JSON.stringify(payload), JSON.stringify(payload)]);
    await assert.rejects(service.packageEditContext(ID), /invalid Package edit context/);
    const display = await service.packageEditContext(ID, { forDisplay: true });
    assert.equal(display.editContext, null);
    assert.equal(display.id, ID);
    assert.equal(calls.length, 2);
    assert.ok(calls.every(({ url }) => url.endsWith("includeEditContext=true&contractVersion=2")));
  }
});

test("Combined descriptions edit sends sparse index commands and validates exact resulting evidence", async () => {
  const stored = { language: "", description: " <p>A &amp; B</p>\r\n" };
  const creation = [{ language: "en", description: "<b>Original</b>" }];
  const descriptions = [stored, stored];
  const commands = [
    { currentIndex: 1, language: null },
    { originalIndex: 0 },
    {
      language: "da",
      text: "  <b>&amp;</b>\r\n🚢\t ",
    },
  ];
  const expected = [
    { ...stored, language: null },
    creation[0],
    { language: "da", description: "  &lt;b&gt;&amp;amp;&lt;/b&gt;\r\n🚢\t " },
  ];
  const base = wire({ descriptions, originalDescriptions: creation, modified: ["descriptions"] });
  const result = (entries, options) =>
    wire({
      descriptions: entries,
      originalDescriptions: creation,
      metadata: { ...META, title: "Edited" },
      current: "18446744073709551615",
      revision: SAVED,
      modified: ["metaData.title", "severity", "descriptions"],
      ...options,
    });
  const { service, calls } = fixture([
    base,
    result(expected),
    result([...expected].reverse()),
    result(expected, { originalDescriptions: [{ ...creation[0], language: "da" }] }),
    result(expected, { revision: OPEN }),
    result(expected, { contractVersion: 1 }),
  ]);
  const item = await service.packageEditContext(ID);
  const draft = {
    "metaData.title": "Edited",
    severity: "18446744073709551615",
    descriptions: commands,
  };
  assert.deepEqual(item.editContext.currentDescriptions, descriptions);
  assert.deepEqual(
    (await service.savePackageEdit(item, draft)).editContext.currentDescriptions,
    expected
  );
  assert.equal(
    calls[1].body,
    `{"expectedRevision":"${OPEN}","metaData":{"title":"Edited"},"descriptions":${JSON.stringify(commands)},"severity":18446744073709551615}`
  );
  for (let i = 0; i < 4; i++) {
    await assert.rejects(service.savePackageEdit(item, draft), /invalid Package edit/);
  }
  assert.equal(calls.length, 6);
});

test("Description drafts retain no-op null and duplicate values and reject oversized request bodies", async () => {
  const stored = { language: null, description: "<p> A </p>" };
  const { service, calls } = fixture([
    wire(),
    wire({ metadata: { ...META, title: "Scalar" }, revision: SAVED, modified: ["metaData.title"] }),
    wire({ descriptions: [stored, stored], originalDescriptions: [stored, stored] }),
    wire({
      descriptions: [],
      originalDescriptions: [stored, stored],
      revision: SAVED,
      modified: ["descriptions"],
    }),
  ]);
  const empty = await service.packageEditContext(ID);
  const scalar = await service.savePackageEdit(empty, {
    "metaData.title": "Scalar",
    descriptions: [],
  });
  assert.equal(scalar.editContext.currentDescriptions, null);
  assert.equal(Object.hasOwn(JSON.parse(calls[1].body), "descriptions"), false);
  const duplicates = await service.packageEditContext(ID);
  assert.throws(
    () =>
      serializePackageEdit(duplicates, {
        descriptions: [{ currentIndex: 1 }, { currentIndex: 0 }],
      }),
    /valid changed/
  );
  assert.throws(
    () =>
      serializePackageEdit(duplicates, {
        descriptions: Array.from({ length: 16 }, () => ({
          language: null,
          text: "🚢".repeat(2048),
        })),
      }),
    /valid changed/
  );
  assert.deepEqual(
    (await service.savePackageEdit(duplicates, { descriptions: [] })).editContext
      .currentDescriptions,
    []
  );
  assert.deepEqual(JSON.parse(calls[3].body).descriptions, []);
});

test("Impossible description bytes contradict editing permission while legacy comparison and scalar edits remain available", async () => {
  const oversized = [{ language: null, description: "🚢".repeat(3000) }];
  const atBound = [{ language: null, description: "a".repeat(8156) }];
  const modified = ["descriptions"];
  const { service } = fixture([
    wire({ descriptions: oversized, modified }),
    wire({ originalDescriptions: oversized, modified }),
    wire({ descriptions: atBound, modified }),
    wire({ descriptions: oversized, descriptionReason: "descriptionLimitExceeded", modified }),
    wire({
      originalDescriptions: oversized,
      descriptionReason: "descriptionLimitExceeded",
      modified,
    }),
    wire({
      descriptions: oversized,
      descriptionReason: "descriptionLimitExceeded",
      fields: [...PACKAGE_EDIT_FIELDS, "descriptions"],
      modified,
    }),
    wire({
      descriptions: [{ language: null, description: "<".repeat(2000) }],
      descriptionReason: "descriptionLimitExceeded",
      modified,
    }),
  ]);

  await assert.rejects(service.packageEditContext(ID), /invalid Package edit context/);
  await assert.rejects(service.packageEditContext(ID), /invalid Package edit context/);
  assert.ok(
    (await service.packageEditContext(ID)).editContext.editableFields.includes("descriptions")
  );
  for (const key of ["current", "original"]) {
    const item = await service.packageEditContext(ID);
    assert.equal(item.editContext.descriptionReadOnlyReason, "descriptionLimitExceeded");
    assert.equal(item.editContext.comparisonScope, "metadataSeverityAndDescriptions");
    assert.deepEqual(item.editContext.modifiedFields, modified);
    assert.deepEqual(item.editContext.editableFields, PACKAGE_EDIT_FIELDS);
    assert.deepEqual(
      key === "current"
        ? item.editContext.currentDescriptions
        : item.editContext.original.descriptions,
      oversized
    );
    assert.equal(
      serializePackageEdit(item, {
        "metaData.title": "Editable",
        severity: "18446744073709551615",
      }),
      `{"expectedRevision":"${OPEN}","metaData":{"title":"Editable"},"severity":18446744073709551615}`
    );
  }
  await assert.rejects(service.packageEditContext(ID), /invalid Package edit context/);
  const serverBound = await service.packageEditContext(ID);
  assert.equal(serverBound.editContext.descriptionReadOnlyReason, "descriptionLimitExceeded");
  assert.deepEqual(serverBound.editContext.editableFields, PACKAGE_EDIT_FIELDS);
});
