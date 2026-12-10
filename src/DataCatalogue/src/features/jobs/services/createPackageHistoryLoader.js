import { getJobStatusLabel } from "../domain/jobStatus.js";
import { severityLabel } from "../../../shared/domain/severity.js";
import { isDirectoryActor } from "../../../shared/api/actorProfile.js";
import {
  historyActorLabel,
  historyTimeLabel,
  historyUtcKey,
} from "../../../shared/domain/historyPresentation.js";

const EDIT_EVENT_TYPES = new Set(["metadataUpdated", "severityUpdated", "descriptionsUpdated"]);

const TITLES = Object.freeze({
  packageCreated: "Package created",
  metadataUpdated: "Metadata updated",
  descriptionsUpdated: "Descriptions updated",
  severityUpdated: "Severity recorded",
  detailedGeometryAdded: "Detailed geometry added",
  geometryReplaced: "Package geometry replaced",
  pipelineAssigned: "Workstream assigned",
  pipelineUnassigned: "Workstream unassigned",
  bindingCommentAdded: "Binding comment added",
  packageDiscarded: "Package discarded",
  packageReopened: "Package reopened",
});

const QC_TITLES = {
  approve: "QC approved",
  undoApproval: "QC approval undone",
  reject: "QC rejected",
  compilationChanged: "QC approval cleared",
};
const QC_LABELS = { approved: "Approved", pending: "Pending QC", notReady: "Not ready" };

function describeQcChange(change) {
  const before = getJobStatusLabel(change.compilationBefore);
  const after = getJobStatusLabel(change.compilationAfter);
  const compilation = before === after ? after : `${before} → ${after}`;
  return `Compilation: ${compilation} · QC: ${QC_LABELS[change.qcBefore]} → ${QC_LABELS[change.qcAfter]}`;
}

function presentEvent(event) {
  const statusChange = event.jobStatusChange;
  const qcChange = event.jobQcChange;
  const contextChange = qcChange ?? statusChange;
  const workstream = event.pipelineName ?? event.pipelineId;
  return {
    id: event.id,
    dateTime: event.occurredAtUtc,
    timeLabel: historyTimeLabel(event.occurredAtUtc),
    title: qcChange
      ? QC_TITLES[qcChange.action]
      : statusChange
        ? `Compilation: ${getJobStatusLabel(statusChange.before)} → ${getJobStatusLabel(statusChange.after)}`
        : event.eventType === "severityUpdated" && event.changes
          ? "Severity updated"
          : TITLES[event.eventType],
    ...(qcChange && { qcOutcome: describeQcChange(qcChange), qcReason: qcChange.reason }),
    editOperationId: event.editOperationId,
    eventType: event.eventType,
    changes: event.changes,
    descriptionChange: event.descriptionChange,
    geometryChange: event.geometryChange,
    actor: historyActorLabel(event.actor),
    actorIdentity: event.actor,
    ...(event.commentText ? { commentText: event.commentText } : {}),
    context: contextChange
      ? `Workstream: ${workstream} · Workspace: ${contextChange.workspaceName ?? contextChange.workspaceId}`
      : event.pipelineId
        ? `Workstream: ${workstream}`
        : event.severity !== null
          ? severityLabel(event.severity)
          : null,
  };
}

function relateEditEvents(entries) {
  const operations = new Map();
  for (const entry of entries) {
    if (!entry.editOperationId) continue;
    const peers = operations.get(entry.editOperationId) ?? [];
    peers.push(entry);
    operations.set(entry.editOperationId, peers);
  }

  return entries.map((entry) => {
    const peers = operations.get(entry.editOperationId);
    if (!peers) return entry;
    const types = new Set(peers.map((peer) => peer.eventType));
    const ids = new Set(peers.map((peer) => peer.id.toLowerCase()));
    const instant = historyUtcKey(entry.dateTime);
    // Compare the wire time at its recorded precision, including fractional seconds.
    const related =
      peers.length >= 2 &&
      peers.length <= EDIT_EVENT_TYPES.size &&
      types.size === peers.length &&
      ids.size === peers.length &&
      Boolean(entry.actorIdentity) &&
      peers.every(
        (peer) =>
          EDIT_EVENT_TYPES.has(peer.eventType) &&
          peer.actorIdentity === entry.actorIdentity &&
          historyUtcKey(peer.dateTime) === instant
      );
    return { ...entry, related };
  });
}

function initialState(packageId = null, available = false) {
  return {
    packageId,
    available,
    entries: [],
    nextBefore: null,
    isLoading: false,
    hasLoaded: false,
    error: null,
  };
}

// Selection is supplied by the Details owner. Only this loader owns request
// generation, continuation and history state; it never publishes Job/map state.
export function createPackageHistoryLoader({ read, readProfile, onChange = () => {} } = {}) {
  let state = initialState();
  let generation = 0;
  let pending = null;
  let alive = true;
  let failedBefore = null;
  let profileRequest = null;
  const profiles = new Map();

  function publish(patch) {
    state = { ...state, ...patch };
    onChange(state);
  }

  const actorKey = (entry) =>
    isDirectoryActor(entry.actorIdentity) ? entry.actorIdentity.toUpperCase() : null;

  function withProfile(entry) {
    const profile = profiles.get(actorKey(entry));
    return profile ? { ...entry, profile } : entry;
  }

  // A separate best-effort read must never hold up the history page, mark it
  // failed, or publish an older selection. Limit parallel profile requests.
  async function enrich(owner, packageId) {
    if (!alive || owner !== generation || typeof readProfile !== "function") return;
    const unique = new Map();
    for (const entry of state.entries) {
      const key = actorKey(entry);
      if (key && !profiles.has(key) && !unique.has(key)) unique.set(key, entry);
    }
    if (!unique.size) return;
    const request = new AbortController();
    profileRequest = request;
    const queue = [...unique];
    let index = 0;
    const isCurrent = () => alive && owner === generation && !request.signal.aborted;
    async function worker() {
      while (isCurrent() && index < queue.length) {
        const [key, entry] = queue[index++];
        let profile = null;
        try {
          profile = await readProfile(packageId, entry.id, {
            actor: entry.actorIdentity,
            signal: request.signal,
          });
        } catch {
          // Enrichment is optional, including older API deployments and AD outages.
        }
        if (!isCurrent()) return;
        profiles.set(key, profile);
        if (profile) {
          publish({
            entries: state.entries.map((item) =>
              actorKey(item) === key ? withProfile(item) : item
            ),
          });
        }
      }
    }
    await Promise.all(Array.from({ length: Math.min(4, queue.length) }, worker));
    if (profileRequest === request) profileRequest = null;
  }

  async function load(before = null) {
    if (!alive || !state.packageId || pending || typeof read !== "function") return;
    const packageId = state.packageId;
    const owner = ++generation;
    profileRequest?.abort();
    profileRequest = null;
    // Explicit Refresh permits retrying failed/expired directory reads.
    if (!before) profiles.clear();
    const request = new AbortController();
    pending = request;
    failedBefore = before;
    publish({ isLoading: true });
    try {
      const result = await read(packageId, { before, signal: request.signal });
      if (!alive || owner !== generation || request.signal.aborted) return;
      const entries = result.items.map(presentEvent);
      const previous = before ? state.entries : [];
      const ids = new Set(previous.map((entry) => entry.id.toLowerCase()));
      for (const entry of entries) {
        if (ids.has(entry.id.toLowerCase()))
          throw new Error("Package history changed during paging. Reload history.");
        ids.add(entry.id.toLowerCase());
      }
      if (before && result.nextBefore?.toLowerCase() === before.toLowerCase()) {
        throw new Error("Package history continuation did not advance. Reload history.");
      }
      if (
        previous.length &&
        entries.length &&
        historyUtcKey(entries[0].dateTime) > historyUtcKey(previous.at(-1).dateTime)
      ) {
        throw new Error("Package history changed during paging. Reload history.");
      }
      pending = null;
      publish({
        entries: relateEditEvents([...previous, ...entries]).map(withProfile),
        nextBefore: result.nextBefore,
        isLoading: false,
        hasLoaded: true,
        error: null,
      });
      void enrich(owner, packageId);
    } catch (error) {
      if (!alive || owner !== generation || request.signal.aborted) return;
      pending = null;
      publish({
        isLoading: false,
        error: error?.message || "Package history could not be loaded.",
      });
      void enrich(owner, packageId);
    }
  }

  function select(packageId) {
    if (!alive || state.packageId === packageId) return;
    generation++;
    pending?.abort();
    pending = null;
    profileRequest?.abort();
    profileRequest = null;
    profiles.clear();
    failedBefore = null;
    state = initialState(packageId, typeof read === "function");
    if (packageId && typeof read === "function") void load();
    else if (packageId) publish({ error: "Package history is unavailable." });
  }

  return {
    getSnapshot: () => state,
    select,
    refresh: () => load(),
    invalidate() {
      generation++;
      pending?.abort();
      pending = null;
      return load();
    },
    loadOlder: () => state.nextBefore && load(state.nextBefore),
    retry: () => load(failedBefore),
    destroy() {
      alive = false;
      generation++;
      pending?.abort();
      pending = null;
      profileRequest?.abort();
      profileRequest = null;
      profiles.clear();
      state = initialState();
    },
  };
}
