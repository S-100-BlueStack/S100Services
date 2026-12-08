import {
  createPackageMetadataGuard,
  mergeJobPackageMetadata,
} from "../../../shared/domain/packageMetadataProjection.js";
import { collectPages } from "../../../shared/api/catalogueService.js";
import { workspaceGeometryContextKey } from "../../../shared/api/workspaceGeometry.js";
import { compareSeverity } from "../../../shared/domain/severity.js";
import { loadLivePackageMetadata } from "./loadLivePackageMetadata.js";
import { createScopedJobStatusAdapter, scopedJobId } from "../mock/scopedJobStatusAdapter.js";

export function createLiveJobServiceAdapter({
  catalogue,
  statuses = createScopedJobStatusAdapter(),
  ensureWorkspaces = null,
  readWorkspaceCatalogue = null,
}) {
  // Null means the catalogue has not loaded; [] means a verified empty catalogue.
  let scopes = null;
  const metadataGuard = createPackageMetadataGuard();
  let jobs = new Map();
  let pendingOverview = null;
  let loadGeneration = 0;
  const pendingGeometryMatches = new Set();

  function setWorkspaces(workspaces, { overview = null } = {}) {
    if (!Array.isArray(workspaces)) throw new Error("Workspaces must be an array.");
    const unique = new Map();
    for (const workspace of workspaces) {
      if (!workspace?.pipelineId || !workspace?.workspaceId)
        throw new Error("Workspace selection contains an invalid identity.");
      unique.set(
        JSON.stringify([workspace.pipelineId, workspace.workspaceId]),
        structuredClone(workspace)
      );
    }
    if (overview !== null && !(overview instanceof Map))
      throw new Error("Workspace overview must be a scoped Map.");
    scopes = [...unique.values()];
    pendingOverview = overview;
    loadGeneration++;
    jobs = new Map();
  }

  return {
    source: "live",
    invalidateGeometryMembership: (id) => pendingGeometryMatches.add(id),
    setWorkspaces,
    invalidateMetadata(item) {
      metadataGuard.confirm(item);
      for (const [id, job] of jobs) {
        if (job.packageId === item.id) jobs.set(id, mergeJobPackageMetadata(job, item));
      }
    },
    // Compatible with the original Workspace-scoped adapter callers.
    setScope(value) {
      setWorkspaces(value ? [value] : []);
    },
    async loadJobs({ signal, freshWorkspaceCatalogue = false } = {}) {
      // A direct Creator route defers Main Map startup. A dirty first return can
      // use its authoritative fresh Overview without issuing a prerequisite Overview.
      if (scopes === null && !(freshWorkspaceCatalogue && readWorkspaceCatalogue)) {
        if (typeof ensureWorkspaces !== "function") {
          throw new Error(
            "Workspace catalogue has not loaded. Retry Packages when it is available."
          );
        }
        const prerequisite = await ensureWorkspaces();
        signal?.throwIfAborted();
        if (!prerequisite?.ok) {
          throw prerequisite?.error ?? new Error("Workspace catalogue could not be loaded.");
        }
        if (scopes === null) {
          throw new Error("Workspace catalogue did not provide an authoritative Package scope.");
        }
      }
      const initialScopes = scopes;
      // A completed startup request can predate the binding write.
      const initialOverview = freshWorkspaceCatalogue ? null : pendingOverview;
      pendingOverview = null;
      const currentLoad = ++loadGeneration;
      // Startup shares the catalogue already loaded for the map. Later Main Map reads
      // fetch a new catalogue, including Workspaces outside the current display scope.
      const workspaceCatalogue =
        !initialOverview && readWorkspaceCatalogue
          ? await readWorkspaceCatalogue({ signal })
          : null;
      signal?.throwIfAborted();
      const selected = workspaceCatalogue?.workspaces ?? initialScopes;
      const overview = workspaceCatalogue?.overview ?? initialOverview;
      const memberships = [];
      const recheck = [...pendingGeometryMatches];
      const scopedBindings = recheck.length
        ? Promise.all(recheck.map(async (id) => [id, await catalogue.bindings(id, { signal })]))
        : Promise.resolve([]);
      // Paging can outlive a binding check that fails. Observe both paths and
      // publish neither until the affected memberships agree.
      void scopedBindings.catch(() => {});
      let scopeIndex = 0;
      // Only missing/overflowing memberships need legacy reads; bound those requests.
      await Promise.all(
        Array.from({ length: Math.min(4, selected.length) }, async () => {
          while (scopeIndex < selected.length) {
            signal?.throwIfAborted();
            const workspace = selected[scopeIndex++];
            const entry = overview?.get(
              JSON.stringify([workspace.pipelineId, workspace.workspaceId])
            );
            if (overview && !entry)
              throw new Error("Workspace overview does not include the current Workspace.");
            if (
              entry &&
              workspaceGeometryContextKey(entry.workspace) !==
                workspaceGeometryContextKey(workspace)
            ) {
              throw new Error("Workspace overview identity changed. Reload the catalogue.");
            }
            const members = await collectPages(
              (options) =>
                catalogue.workspacePackages(workspace.pipelineId, workspace.workspaceId, options),
              { signal, initialPage: entry?.packages ?? null }
            );
            for (const member of members) memberships.push({ workspace, member });
          }
        })
      );
      signal?.throwIfAborted();
      for (const [id, bindings] of await scopedBindings) {
        signal?.throwIfAborted();
        const key = ({ pipelineId, workspaceId }) => JSON.stringify([pipelineId, workspaceId]);
        const scope = new Set(selected.map(key));
        const authoritative = new Set(
          bindings
            .flatMap(({ workspaces }) => workspaces.map(key))
            .filter((item) => scope.has(item))
        );
        const projected = new Set(
          memberships
            .filter(({ member }) => member.packageId === id)
            .map(({ workspace }) => key(workspace))
        );
        if (
          projected.size !== authoritative.size ||
          [...authoritative].some((item) => !projected.has(item))
        ) {
          throw new Error(
            "Workspace membership has not caught up with the saved Package geometry. Refresh Packages to verify it."
          );
        }
      }
      const packageIds = memberships.map(({ member }) => member.packageId);
      const packages = await loadLivePackageMetadata(catalogue, packageIds, {
        signal,
        metadataGuard,
      });
      signal?.throwIfAborted();
      const loaded = memberships.map(({ member, workspace }) => {
        const item = packages.get(member.packageId);
        const context = {
          packageId: item.id,
          pipelineId: workspace.pipelineId,
          workspaceId: workspace.workspaceId,
        };
        return {
          ...item,
          ...context,
          id: scopedJobId(context),
          source: "live",
          shortId: member.shortId ?? item.shortId,
          packageTitle: item.title ?? null,
          title: `${member.shortId || item.name} · ${item.title}`,
          summary: `${workspace.pipelineName} / ${workspace.name}`,
          pipelineName: workspace.pipelineName,
          workspaceName: workspace.name,
          status: statuses.get(context),
          statusSource: "mock",
          priority: null,
          deadline: null,
          geometry: null,
          relatedAoiIds: [],
        };
      });
      loaded.sort((a, b) => compareSeverity(a.severity, b.severity) || a.id.localeCompare(b.id));
      if (scopes === initialScopes && currentLoad === loadGeneration) {
        if (scopes === null) scopes = selected;
        jobs = new Map(loaded.map((job) => [job.id, job]));
        for (const id of recheck) pendingGeometryMatches.delete(id);
      }
      return workspaceCatalogue ? { jobs: loaded, workspaceCatalogue } : { jobs: loaded };
    },
    async updateJobStatus(id, status) {
      const job = jobs.get(id);
      if (!job)
        throw new Error(
          "Package is no longer in the loaded Workspace catalogue. Refresh Packages before updating status."
        );
      const next = { ...job, status: statuses.set(job, status) };
      jobs.set(id, next);
      return { job: next, createdJobs: [], statusSource: "mock" };
    },
    resetStatuses() {
      statuses.reset();
      jobs = new Map([...jobs].map(([id, job]) => [id, { ...job, status: statuses.get(job) }]));
    },
  };
}
