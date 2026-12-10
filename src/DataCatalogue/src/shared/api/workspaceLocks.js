import { normalizeActorProfile } from "./actorProfile.js";
import { CatalogueApiError } from "./catalogueClient.js";

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const B_NUMBER = /^b[0-9]{1,15}$/;

function isOwner(value) {
  return typeof value === "string" && B_NUMBER.test(value);
}

function canonicalWorkspaceId(value) {
  if (typeof value !== "string" || !GUID.test(value)) return null;
  return value.toLowerCase();
}

function lockPath({ pipelineId, workspaceId }) {
  if (
    typeof pipelineId !== "string" ||
    !pipelineId.trim() ||
    pipelineId === "." ||
    pipelineId === ".." ||
    !canonicalWorkspaceId(workspaceId)
  ) {
    throw new Error("Invalid Workspace lock identity.");
  }
  return `/v1/pipelines/${encodeURIComponent(pipelineId)}/workspaces/${canonicalWorkspaceId(workspaceId)}/lock`;
}

function invalidResponse(message) {
  return new CatalogueApiError(message, { kind: "contract" });
}

function normalizeLock(value, scope) {
  if (
    value?.pipelineId !== scope.pipelineId ||
    canonicalWorkspaceId(value.workspaceId) !== canonicalWorkspaceId(scope.workspaceId) ||
    !Object.hasOwn(value, "owner") ||
    (value.owner !== null && !isOwner(value.owner)) ||
    !Object.hasOwn(value, "isOwnedByCurrentUser") ||
    typeof value.isOwnedByCurrentUser !== "boolean" ||
    (value.owner === null && value.isOwnedByCurrentUser)
  ) {
    throw invalidResponse("API returned an invalid Workspace lock.");
  }
  return { owner: value.owner, isOwnedByCurrentUser: value.isOwnedByCurrentUser };
}

export function createWorkspaceLockService(client) {
  async function mutate(scope, options) {
    const value = await client.request(lockPath(scope), options);
    // PipelineResponse acknowledges the target. Ownership comes from a separate GET.
    if (
      value?.id !== scope.pipelineId ||
      !Array.isArray(value.workspaces) ||
      !value.workspaces.some(
        (workspace) =>
          canonicalWorkspaceId(workspace?.id) === canonicalWorkspaceId(scope.workspaceId)
      )
    ) {
      throw invalidResponse("API did not acknowledge the requested Workspace.");
    }
  }

  return {
    async read(scope, { signal } = {}) {
      return normalizeLock(await client.request(lockPath(scope), { signal }), scope);
    },
    async profile(scope, owner, { signal } = {}) {
      if (!isOwner(owner)) throw new Error("Invalid Workspace profile owner.");
      const value = await client.request(`${lockPath(scope)}/profile`, { signal });
      return normalizeActorProfile(value, owner);
    },
    async claim(scope, expectedOwner) {
      if (expectedOwner !== null && !isOwner(expectedOwner)) {
        throw new Error("A Workspace claim requires a valid expected owner or explicit null.");
      }
      await mutate(scope, { method: "POST", body: { expectedOwner } });
    },
    async release(scope) {
      await mutate(scope, { method: "DELETE" });
    },
  };
}
