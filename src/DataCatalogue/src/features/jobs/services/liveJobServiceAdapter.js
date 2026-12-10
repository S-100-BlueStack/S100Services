import {
  hasConsistentCompilationEvent,
  sameJobStatusEvidence,
} from "../../../shared/api/jobStatusEvidence.js";
import { createPackageMetadataGuard } from "../../../shared/domain/packageMetadataProjection.js";
import { collectPages } from "../../../shared/api/catalogueService.js";
import { workspaceGeometryContextKey } from "../../../shared/api/workspaceGeometry.js";
import { packageWorkspaceKey } from "../domain/packageScopeFilter.js";
import { compareLiveJobs } from "../domain/compareLiveJobs.js";
import { loadLivePackageMetadata } from "./loadLivePackageMetadata.js";
import { scopedJobId } from "../domain/scopedJobId.js";

export function createLiveJobServiceAdapter({
  catalogue,
  ensureWorkspaces = null,
  readWorkspaceCatalogue = null,
}) {
  // Null means the catalogue has not loaded; [] means a verified empty catalogue.
  let scopes = null;
  const metadataGuard = createPackageMetadataGuard();
  let pendingOverview = null;
  let loadGeneration = 0;
  const pendingGeometryMatches = new Set();

  function setWorkspaces(workspaces, { overview = null } = {}) {
    if (!Array.isArray(workspaces)) throw new Error("Workspaces must be an array.");
    const unique = new Map();
    for (const workspace of workspaces) {
      if (!workspace?.pipelineId || !workspace?.workspaceId)
        throw new Error("Workspace selection contains an invalid identity.");
      unique.set(packageWorkspaceKey(workspace), structuredClone(workspace));
    }
    if (overview !== null && !(overview instanceof Map))
      throw new Error("Workspace overview must be a scoped Map.");
    scopes = [...unique.values()];
    pendingOverview = overview;
    loadGeneration++;
  }

  return {
    source: "live",
    invalidateGeometryMembership: (id) => pendingGeometryMatches.add(id),
    setWorkspaces,
    invalidateMetadata: (item) => metadataGuard.confirm(item),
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
            const entry = overview?.get(packageWorkspaceKey(workspace));
            if (overview && !entry)
              throw new Error("Workspace overview does not include the current Workspace.");
            if (
              entry &&
              workspaceGeometryContextKey(entry.workspace) !==
                workspaceGeometryContextKey(workspace)
            ) {
              throw new Error("Workspace overview identity changed. Reload the catalogue.");
            }
            const members = await readMembers(workspace, signal, entry?.packages);
            for (const member of members) memberships.push({ workspace, member });
          }
        })
      );
      signal?.throwIfAborted();
      for (const [id, bindings] of await scopedBindings) {
        signal?.throwIfAborted();
        const scope = new Set(selected.map(packageWorkspaceKey));
        const authoritative = new Set(
          bindings
            .flatMap(({ workspaces }) => workspaces.map(packageWorkspaceKey))
            .filter((item) => scope.has(item))
        );
        const projected = new Set(
          memberships
            .filter(({ member }) => member.packageId === id)
            .map(({ workspace }) => packageWorkspaceKey(workspace))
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
      const loaded = memberships.map(({ member, workspace }) =>
        createJob(packages.get(member.packageId), workspace, member)
      );
      loaded.sort(compareLiveJobs);
      if (scopes === initialScopes && currentLoad === loadGeneration) {
        scopes = selected;
        for (const id of recheck) pendingGeometryMatches.delete(id);
      }
      return workspaceCatalogue ? { jobs: loaded, workspaceCatalogue } : { jobs: loaded };
    },
    async updateJobStatus(job, status) {
      const { changed, ...jobStatus } = await catalogue.updateJobStatus(
        job,
        status,
        job.jobStatus.revision,
        { signal: AbortSignal.timeout(30_000) }
      );
      if (
        changed !== (job.status !== status) ||
        (changed
          ? !hasConsistentCompilationEvent(job.jobStatus, jobStatus, true)
          : !sameJobStatusEvidence(job.jobStatus, jobStatus))
      ) {
        throw new Error("API returned inconsistent Compilation status evidence.");
      }
      return { jobStatus, changed };
    },
    async updateJobQc(job, action, reason) {
      const { changed, ...jobStatus } = await catalogue.updateJobQc(job, action, reason, {
        signal: AbortSignal.timeout(30_000),
      });
      return { jobStatus, changed };
    },
    async readWorkspaceJobs(context, currentJobs, { signal } = {}) {
      const key = packageWorkspaceKey(context);
      const workspace = scopes?.find((scope) => packageWorkspaceKey(scope) === key);
      if (!workspace) throw new Error("Workspace catalogue changed. Refresh Packages.");
      const members = await readMembers(workspace, signal);
      const known = new Map(currentJobs.map((job) => [job.packageId, job]));
      const packages = await loadLivePackageMetadata(
        catalogue,
        members.filter(({ packageId }) => !known.has(packageId)).map(({ packageId }) => packageId),
        { signal, metadataGuard }
      );
      signal?.throwIfAborted();
      return members.map((member) => {
        const job = known.get(member.packageId);
        return job
          ? applyMembership(job, member)
          : createJob(packages.get(member.packageId), workspace, member);
      });
    },
  };

  function readMembers({ pipelineId, workspaceId }, signal, initialPage = null) {
    return collectPages(
      (options) => catalogue.workspacePackages(pipelineId, workspaceId, options),
      { signal, initialPage, consistentPageSize: true }
    );
  }
}

function createJob(item, workspace, member) {
  const { pipelineId, workspaceId } = workspace;
  const context = { packageId: item.id, pipelineId, workspaceId };
  return applyMembership(
    {
      ...item,
      ...context,
      id: scopedJobId(context),
      source: "live",
      packageTitle: item.title ?? null,
      summary: `${workspace.pipelineName} / ${workspace.name}`,
      pipelineName: workspace.pipelineName,
      workspaceName: workspace.name,
      priority: null,
      deadline: null,
      geometry: null,
      relatedAoiIds: [],
    },
    member
  );
}

function applyMembership(job, member) {
  const shortId = member.shortId ?? job.shortId;
  return {
    ...job,
    shortId,
    title: `${shortId || job.name} · ${job.packageTitle ?? job.id}`,
    status: member.jobStatus.status,
    jobStatus: member.jobStatus,
  };
}
