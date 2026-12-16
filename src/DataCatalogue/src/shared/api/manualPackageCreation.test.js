import assert from "node:assert/strict";
import test from "node:test";
import { createCatalogueClient, parseExactJson } from "./catalogueClient.js";
import { createCatalogueService } from "./catalogueService.js";
import { createManualPackageService } from "./manualPackageCreation.js";
import { createPackageCreationSession } from "../../features/packageCreator/createPackageCreationSession.js";
import { createPackageRequest } from "../../features/packageCreator/createPackageRequest.js";
import { createPackageGeometrySource } from "../../features/map/packages/createPackageGeometrySource.js";
import { createPackageGeometryOverlay } from "../../features/map/packages/createPackageGeometryOverlay.js";

const id = "0123456789abcdefgh";
const aoi = {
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
const request = {
  category: "GeneralSubmission",
  absoluteUri: "urn:example:source",
  esriJSON: JSON.stringify(aoi),
  metaData: { refId: 'case "42"', title: 'Line 1\n"},"severity":0' },
};
const item = {
  id,
  category: "GeneralSubmission",
  absoluteUri: "example:source",
  metaData: { shortId: "GS-001-26", refId: 'case "42"' },
  hasPipeline: true,
  assignmentStatus: "assigned",
  pipelineBindings: [{ id: `${id}::S101`, pipelineId: "S101" }],
};

function response(status, body, headers = {}) {
  return new Response(body, {
    status,
    headers: { "Content-Type": "application/json", ...headers },
  });
}

function fixture(reply, options = {}) {
  const calls = [];
  const client = createCatalogueClient({
    baseUrl: "https://example.invalid/api",
    credentials: "include",
    fetchImpl(url, init) {
      calls.push({ url, ...init });
      return reply(calls.at(-1));
    },
  });
  const catalogue = createCatalogueService(client);
  return {
    service: createManualPackageService({ client, catalogue, ...options }),
    catalogue,
    calls,
  };
}

for (const [priority, severity, expected] of [
  ["", undefined, "18446744073709551615"],
  ["custom", "18446744073709551615", "18446744073709551615"],
  ["custom", "9007199254740993", "9007199254740993"],
  ["highest", "0", "0"],
]) {
  test(`creation confirms HTTP 201 and round-trips exact Severity ${severity ?? "(omitted)"}`, async () => {
    const { service, calls } = fixture(() =>
      response(201, `{"severity":${expected},${JSON.stringify(item).slice(1)}`)
    );
    const payload = createPackageRequest(
      {
        category: request.category,
        absoluteUri: request.absoluteUri,
        ...request.metaData,
        priority,
        ...(priority === "custom" ? { severity } : {}),
      },
      [{ id: request.category }],
      aoi
    );
    const result = await service.create(payload);
    assert.equal(result.status, "confirmed");
    assert.equal(result.item.severity, expected);
    assert.deepEqual(result.item.pipelineIds, ["S101"]);
    assert.equal(result.item.sourceReadback, "example:source");
    assert.equal(calls.length, 1);
    const [{ url, method, credentials, redirect, headers, body }] = calls;
    assert.equal(url, "https://example.invalid/api/v1/packages");
    assert.equal(method, "POST");
    assert.equal(credentials, "include");
    assert.equal(redirect, "error");
    assert.equal(headers["Content-Type"], "application/json");
    if (severity !== undefined) assert.ok(body.endsWith(`,"severity":${severity}}`));
    const expectedRequest =
      severity === undefined ? request : { ...request, severity: severity === "0" ? 0 : severity };
    assert.deepEqual(parseExactJson(body), expectedRequest);
    assert.deepEqual(parseExactJson(body).metaData, request.metaData);
    assert.deepEqual(JSON.parse(JSON.parse(body).esriJSON), aoi);
  });
}

test("explicit rejections expose status and safe ProblemDetails for the draft", async () => {
  for (const status of [400, 401, 403, 404, 409]) {
    const { service, calls } = fixture(() =>
      response(status, JSON.stringify({ title: "Problem", detail: String(status) }))
    );
    assert.deepEqual(await service.create(request), {
      status: "rejected",
      message: `Problem ${status}`,
    });
    assert.equal(calls.length, 1);
  }
});

test("structured validation reaches the session only after a definite rejection", async () => {
  const problem = {
    title: "Invalid Package",
    detail: "Correct the draft.",
    errors: {
      AbsoluteUri: ["Check the source."],
      "$.descriptions[0].description": ["Check <description>."],
      "Descriptions[0].Language": ["Check language."],
      "MetaData.Title": ["Check title."],
      "detailedGeometry.surfaces": ["Check the surfaces."],
      "Descriptions[1].Language": ["Unsupported second entry."],
      "unknown.absoluteUri": ["Other issue."],
      "": ["General issue."],
    },
  };
  for (const code of [400, 500]) {
    const { service, calls } = fixture(() => response(code, JSON.stringify(problem)));
    const session = createPackageCreationSession({
      service,
      onCatalogueChange() {},
      onState() {},
    });
    await session.submit(request);
    const result = session.snapshot();
    if (code === 400) {
      assert.deepEqual(result, {
        status: "rejected",
        message:
          "Invalid Package Correct the draft. Unsupported second entry. Other issue. General issue.",
        fieldErrors: {
          absoluteUri: ["Check the source."],
          description: ["Check <description>."],
          language: ["Check language."],
          title: ["Check title."],
          geometry: ["Check the surfaces."],
        },
      });
    } else {
      assert.equal(result.status, "unknown");
      assert.equal(Object.hasOwn(result, "fieldErrors"), false);
    }
    assert.deepEqual(
      calls.map(({ method }) => method),
      ["POST"]
    );
    session.destroy();
  }
});

test("5xx, network errors, non-201 and mismatched receipt are never confirmed or retried", async () => {
  const body = JSON.stringify({ ...item, severity: 0 });
  for (const reply of [
    () => response(500, body),
    () => {
      throw new TypeError("connection lost");
    },
    () => response(200, body),
    () => response(201, body, { Location: "/api/v1/packages/999999999999999999" }),
    () => response(201, body.replace("GeneralSubmission", "Other")),
  ]) {
    const { service, calls } = fixture(reply);
    assert.equal((await service.create({ ...request, severity: "0" })).status, "unknown");
    assert.equal(calls.length, 1);
  }
});

test("conflicting valid 201 identities cannot be reconciled or trigger another POST", async () => {
  const locationId = "999999999999999999";
  // Even a partial receipt identifies a different candidate when its ID is valid.
  for (const receipt of [
    { ...item, severity: 0 },
    { id },
    { ...item, category: "Other", severity: 0 },
  ]) {
    const { service, calls } = fixture(({ method, url }) => {
      if (method === "POST") {
        return response(201, JSON.stringify(receipt), {
          Location: `/api/v1/packages/${locationId}`,
        });
      }
      // A direct read could confirm a plausible but unrelated Package at either ID.
      return response(200, JSON.stringify({ ...item, id: url.split("/").at(-1), severity: 0 }));
    });
    const session = createPackageCreationSession({
      service,
      onCatalogueChange() {},
      onState() {},
    });
    const exact = { ...request, severity: "0" };

    await session.submit(exact);
    const unknown = session.snapshot();
    assert.equal(unknown.status, "unknown");
    await session.reconcile();
    await session.submit(exact);
    assert.equal(session.snapshot(), unknown);
    assert.equal(unknown.knownId, null);
    assert.match(unknown.message, /conflicting Package identities/);
    assert.deepEqual(
      calls.map(({ method }) => method),
      ["POST"]
    );
    session.destroy();
  }
});

test("partial 201 retains ID and reconciliation uses a direct GET only", async () => {
  for (const [body, headers] of [
    ["{", { Location: `/api/v1/packages/${id}` }],
    [JSON.stringify({ ...item, pipelineBindings: null, severity: 0 }), {}],
  ]) {
    const { service, calls } = fixture(({ method, url }) => {
      if (method === "POST") return response(201, body, headers);
      assert.equal(url, `https://example.invalid/api/v1/packages/${id}`);
      return response(200, JSON.stringify({ ...item, severity: 0 }));
    });
    const exact = { ...request, severity: "0" };
    const unknown = await service.create(exact);
    assert.equal(unknown.status, "unknown");
    assert.equal(unknown.knownId, id);
    assert.equal((await service.reconcile(id, exact)).sourceReadback, "example:source");
    assert.deepEqual(
      calls.map(({ method }) => method),
      ["POST", "GET"]
    );
  }
});

test("request deadline aborts the client without assigning a definitive failure", async () => {
  const { service, calls } = fixture(
    ({ signal }) =>
      new Promise((_, reject) => {
        signal.addEventListener("abort", () => reject(signal.reason), { once: true });
      }),
    { timeoutMs: 5 }
  );
  // Keep Node alive while its unref'ed AbortSignal timeout elapses.
  const hold = setTimeout(() => {}, 1000);
  try {
    assert.deepEqual(await service.create(request), {
      status: "unknown",
      knownId: null,
      message: "The request timed out.",
    });
    assert.equal(calls.length, 1);
  } finally {
    clearTimeout(hold);
  }
});

test("stored AOI read is scoped to canonical ID; failed preview retries only GET", async () => {
  let reads = 0;
  const { service, catalogue, calls } = fixture(({ method, url }) => {
    if (method === "POST") return response(201, JSON.stringify({ ...item, severity: 0 }));
    assert.equal(url, `https://example.invalid/api/v1/packages/${id}/geometry`);
    if (++reads === 1) return response(500, "{}");
    return response(200, JSON.stringify({ aoi, detailedGeometry: null }));
  });
  const overlay = createPackageGeometryOverlay({
    source: createPackageGeometrySource({ catalogue }),
    renderer: {
      prepare(geometry) {
        assert.deepEqual(geometry.aoi, aoi);
        return { graphics: ["stored"], detailCount: 0 };
      },
      replace() {},
      stop() {},
      clear() {},
      destroy() {},
    },
  });
  const result = await service.create({ ...request, severity: "0" });
  assert.equal(result.status, "confirmed");
  assert.equal((await overlay.setPackage(result.item.id)).status, "error");
  assert.equal((await overlay.setPackage(result.item.id, { reload: true })).status, "ready");
  assert.deepEqual(
    calls.map(({ method }) => method),
    ["POST", "GET", "GET"]
  );
  overlay.destroy();
});

test("one POST carries drawn coverage and each populated Esri geometry group", async () => {
  const points = {
    points: [
      [13, 56],
      [12, 55],
      [13, 56],
    ],
    spatialReference: aoi.spatialReference,
  };
  const curves = {
    paths: [
      [
        [12, 55],
        [13, 55],
      ],
      [
        [12, 56],
        [12.5, 56],
      ],
    ],
    spatialReference: aoi.spatialReference,
  };
  const cases = [
    { groups: null, priority: "", token: undefined },
    { groups: { points }, priority: "", token: undefined },
    { groups: { curves }, priority: "highest", token: "0" },
    { groups: { surfaces: aoi }, priority: "", token: undefined },
    {
      groups: { points, curves, surfaces: aoi },
      priority: "custom",
      token: "9007199254740993",
    },
  ];
  const { service, calls } = fixture(() => response(400, '{"title":"Fixture rejection"}'));
  const session = createPackageCreationSession({ service, onCatalogueChange() {}, onState() {} });
  for (const [index, { groups, priority, token }] of cases.entries()) {
    const payload = createPackageRequest(
      {
        category: request.category,
        absoluteUri: request.absoluteUri,
        priority,
        severity: token,
      },
      [{ id: request.category }],
      aoi,
      groups
    );
    await session.submit(payload);
    assert.equal(session.snapshot().status, "rejected");
    assert.equal(calls.length, index + 1);
    const { method, body } = calls.at(-1);
    assert.equal(method, "POST");
    if (token) assert.ok(body.endsWith(`,"severity":${token}}`));
    const wire = parseExactJson(body);
    assert.equal(wire.esriJSON, JSON.stringify(aoi));
    assert.equal(Object.hasOwn(wire, "importFromArchive"), false);
    assert.equal(Object.hasOwn(wire, "calculateSimplifiedAoiIfMissing"), false);
    if (!groups) assert.equal(Object.hasOwn(wire, "detailedGeometry"), false);
    else {
      const expected = { aoi: wire.esriJSON };
      for (const [name, group] of Object.entries(groups)) expected[name] = JSON.stringify(group);
      assert.deepEqual(wire.detailedGeometry, expected);
    }
  }
  assert.throws(
    () =>
      createPackageRequest(
        { category: request.category, absoluteUri: request.absoluteUri },
        [{ id: request.category }],
        aoi,
        { points: { points: [] } }
      ),
    /invalid AOI \(Detailed\)/
  );
  assert.equal(calls.length, cases.length);
});

test("the calculated request keeps the boolean flag and omits top-level coverage on the wire", async () => {
  const { service, calls } = fixture(() => response(400, '{"title":"Fixture rejection"}'));
  const session = createPackageCreationSession({ service, onCatalogueChange() {}, onState() {} });
  const curves = {
    paths: [
      [
        [12, 55],
        [13, 55],
      ],
    ],
    spatialReference: aoi.spatialReference,
  };
  const payload = createPackageRequest(
    {
      absoluteUri: request.absoluteUri,
      calculateSimplifiedAoiIfMissing: true,
      priority: "custom",
      severity: "9007199254740993",
    },
    [{ id: request.category }],
    null,
    { aoi, curves }
  );
  await session.submit(payload);
  const [{ method, body }] = calls;
  assert.equal(method, "POST");
  assert.ok(body.endsWith(',"severity":9007199254740993}'));
  const wire = JSON.parse(body);
  assert.equal(wire.calculateSimplifiedAoiIfMissing, true);
  assert.equal(Object.hasOwn(wire, "esriJSON"), false);
  assert.deepEqual(wire.detailedGeometry, {
    aoi: JSON.stringify(aoi),
    curves: JSON.stringify(curves),
  });
  assert.equal(calls.length, 1);
});

test("selected references must be acknowledged in exact order on creation and recovery", async () => {
  const ids = ["target-A", "target-B"];
  for (const received of [undefined, null, [], [...ids].reverse(), [ids[0], ids[0]]]) {
    const { service, calls } = fixture(() =>
      response(
        201,
        JSON.stringify({
          ...item,
          severity: "18446744073709551615",
          referencedPackageIds: received,
        })
      )
    );
    const result = await service.create({ ...request, referencedPackageIds: ids });
    assert.equal(result.status, "unknown");
    assert.equal(result.knownId, id);
    assert.deepEqual(JSON.parse(calls[0].body).referencedPackageIds, ids);
  }
  const { service } = fixture(() =>
    response(
      201,
      JSON.stringify({ ...item, severity: "18446744073709551615", referencedPackageIds: ids })
    )
  );
  assert.equal(
    (await service.create({ ...request, referencedPackageIds: ids })).status,
    "confirmed"
  );
  await assert.rejects(
    service.reconcile(id, { ...request, referencedPackageIds: [...ids].reverse() })
  );
});
