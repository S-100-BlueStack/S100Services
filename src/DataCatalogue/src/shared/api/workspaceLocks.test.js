import assert from "node:assert/strict";
import test from "node:test";
import { createCatalogueClient } from "./catalogueClient.js";
import { createCatalogueService } from "./catalogueService.js";

const workspaceId = "01ab2345-6789-4abc-9678-123456789abc";
const scope = { pipelineId: "work stream", workspaceId: workspaceId.toUpperCase() };
const path = `/api/v1/pipelines/work%20stream/workspaces/${workspaceId}/lock`;
const lock = {
  pipelineId: scope.pipelineId,
  workspaceId,
  owner: null,
  isOwnedByCurrentUser: false,
};
const acknowledgement = { id: scope.pipelineId, workspaces: [{ id: workspaceId, owner: "b2" }] };

function fixture(responses) {
  const calls = [];
  const client = createCatalogueClient({
    baseUrl: "/api",
    credentials: "include",
    async fetchImpl(url, options) {
      calls.push({ url, ...options });
      const value = responses.shift();
      return value instanceof Response ? value : Response.json(value);
    },
  });
  return { service: createCatalogueService(client).workspaceLocks, calls };
}

test("lock routes use credentials, explicit claim preconditions and no client actor", async () => {
  const { service, calls } = fixture([lock, acknowledgement, acknowledgement, acknowledgement]);
  const { signal } = new AbortController();
  assert.deepEqual(await service.read(scope, { signal }), {
    owner: null,
    isOwnedByCurrentUser: false,
  });
  assert.equal(await service.claim(scope, null), undefined);
  await service.claim(scope, "b234");
  await service.release(scope);
  assert.deepEqual(
    calls.map(({ url, method, body, credentials }) => [url, method, body, credentials]),
    [
      [path, "GET", undefined, "include"],
      [path, "POST", '{"expectedOwner":null}', "include"],
      [path, "POST", '{"expectedOwner":"b234"}', "include"],
      [path, "DELETE", undefined, "include"],
    ]
  );
  assert.equal(calls[0].signal, signal);
  assert.ok(calls.slice(1).every((call) => call.signal === undefined));
  await assert.rejects(service.claim(scope), /explicit null/);
  await assert.rejects(service.claim(scope, "B234"), /explicit null/);
  await assert.rejects(service.read({ ...scope, workspaceId: "unknown" }), /identity/);
  assert.equal(calls.length, 4);
});

test("rejects malformed or misrouted locks instead of accepting them as unlocked", async () => {
  const values = [
    null,
    [],
    { ...lock, pipelineId: scope.pipelineId.toUpperCase() },
    { ...lock, workspaceId: "11ab2345-6789-4abc-9678-123456789abc" },
    { ...lock, workspaceId: workspaceId.replaceAll("-", "") },
    { ...lock, owner: undefined },
    { ...lock, owner: "B123" },
    { ...lock, owner: "b１２３" },
    { ...lock, owner: "b123\n" },
    { ...lock, owner: "b1234567890123456" },
    { ...lock, isOwnedByCurrentUser: undefined },
    { ...lock, isOwnedByCurrentUser: "false" },
    { ...lock, isOwnedByCurrentUser: true },
  ];
  const { service } = fixture([
    ...values,
    { ...lock, workspaceId: scope.workspaceId, owner: "b123", isOwnedByCurrentUser: true },
  ]);
  for (let i = 0; i < values.length; i++) {
    await assert.rejects(service.read(scope), { kind: "contract" });
  }
  assert.deepEqual(await service.read(scope), { owner: "b123", isOwnedByCurrentUser: true });
});

test("requires scoped acknowledgement identity and preserves API conflict status", async () => {
  const { service } = fixture([
    { ...acknowledgement, id: "another" },
    { ...acknowledgement, workspaces: [] },
    Response.json({ title: "Conflict" }, { status: 409 }),
  ]);
  await assert.rejects(service.claim(scope, null), { kind: "contract" });
  await assert.rejects(service.release(scope), { kind: "contract" });
  await assert.rejects(service.claim(scope, "b1"), { status: 409 });
});

test("profile checks scope, actor and bounded image data", async () => {
  const valid = {
    actor: "b123",
    displayName: "Example <Owner>",
    photoMediaType: "image/png",
    photoBase64: "iVBORw0KGgo=",
  };
  const { service, calls } = fixture([
    new Response(null, { status: 204 }),
    valid,
    { ...valid, actor: "b124" },
    { ...valid, photoMediaType: "image/svg+xml" },
    { ...valid, photoBase64: "https://example.invalid/photo" },
    { ...valid, photoBase64: "QUJDRA==" },
  ]);
  assert.equal(await service.profile(scope, "b123"), null);
  assert.deepEqual(await service.profile(scope, "b123"), {
    displayName: "Example <Owner>",
    photoSrc: "data:image/png;base64,iVBORw0KGgo=",
  });
  for (let i = 0; i < 4; i++) {
    await assert.rejects(service.profile(scope, "b123"), /invalid actor profile/);
  }
  assert.ok(
    calls.every(
      ({ url, method, body }) => url === `${path}/profile` && method === "GET" && body === undefined
    )
  );
});
