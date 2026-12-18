import { createSessionJobs } from "./sessionJobs.js";
import { validId } from "../../products/domain/schedulerJob.js";
import { apiRequest } from "../../../shared/api/apiClient.js";
import { getApiResultErrorMessage } from "../../../shared/api/apiResult.js";
import { noticeError, noticeInfo, noticeSuccess } from "../../notices/services/noticeService.js";
import { requestPopupSourceStatusRefresh } from "./popupRefreshBridge.js";

const commands = Object.freeze({
  pause: ["Hold", "PUT", "hold", 204],
  resume: ["Release", "DELETE", "hold", 204],
  discard: ["Discard", "PUT", "discard", 204],
  export: ["Export", "POST", "export", 202],
  validate: ["Validate", "POST", "validate", 202],
  send: ["Publish", "POST", "publish", 202],
  catalogueDataset: ["CatalogueDataset", "POST", "catalogue", 202],
  accept: ["Acknowledge", "PUT", "acknowledge", 204],
});
const activeMutations = new Set();
const jobTypes = {
  export: "ExportDataset",
  validate: "ValidateDataset",
  send: "PublishDataset",
  catalogueDataset: "CatalogueDataset",
};
const primaryOperations = ["accept", "export", "validate", "catalogueDataset", "send"];

function readSnapshot(detail, packageId, datasetName, members) {
  if (
    !validId(packageId) ||
    detail?.packageId !== packageId ||
    detail.packageName !== datasetName ||
    typeof detail.held !== "boolean" ||
    !Array.isArray(detail.availableActions) ||
    !Array.isArray(detail.products) ||
    !members.length ||
    detail.products.length !== members.length
  )
    return null;
  const transfers = [];
  const identities = [];
  const jobMembers = [];
  const artifactMembers = [];
  const seenCandidates = new Set();
  const seenSpecifications = new Set();
  for (const member of members) {
    const matches = detail.products.filter(
      (p) => p.productId === member.productId && p.datasetName === member.datasetName
    );
    if (
      !validId(member.productId) ||
      matches.length !== 1 ||
      !["S-101", "S-57"].includes(matches[0].productSpecification) ||
      seenSpecifications.has(matches[0].productSpecification) ||
      (matches[0].productSpecification === "S-101") !== (member.datasetName === datasetName) ||
      !Object.hasOwn(matches[0], "currentCandidate")
    )
      return null;
    seenSpecifications.add(matches[0].productSpecification);
    const candidate = matches[0].currentCandidate;
    if (candidate != null) {
      if (
        !validId(candidate.candidateId) ||
        seenCandidates.has(candidate.candidateId) ||
        candidate.packageId !== packageId ||
        candidate.productId !== member.productId ||
        !Array.isArray(candidate.deliveries)
      )
        return null;
      seenCandidates.add(candidate.candidateId);
      const active = candidate.deliveries.filter((d) => d.state !== "Absent");
      if (
        active.length > 1 ||
        active.some(
          (d) =>
            !validId(d.deliveryId) ||
            d.candidateId !== candidate.candidateId ||
            !["Reserved", "Uncertain", "Delivered"].includes(d.state) ||
            ![null, "Accepted", "Rejected"].includes(d.decision)
        )
      )
        return null;
      transfers.push(...active);
    }
    artifactMembers.push({
      productId: member.productId,
      datasetName: member.datasetName,
      productSpecification: matches[0].productSpecification,
      candidateId: candidate?.candidateId ?? null,
      status: candidate?.status ?? null,
      validationPassed: candidate?.validationPassed ?? null,
    });
    identities.push([member.productId, candidate?.candidateId ?? null, candidate?.status ?? null]);
    jobMembers.push({
      datasetName: member.datasetName,
      productSpecification: matches[0].productSpecification,
      candidateId: candidate?.candidateId ?? null,
    });
  }
  const eligibility = Object.fromEntries(
    Object.entries(commands).map(([operation, [action]]) => [
      operation,
      detail.availableActions.includes(action),
    ])
  );
  // The same backend enum also permits a manual delivery notice. Only the bodyless rejection closure is implemented here.
  eligibility.accept &&=
    transfers.some((d) => d.state === "Delivered" && d.decision === "Rejected") &&
    transfers.every((d) => d.state === "Delivered" && d.decision !== null);
  return {
    jobMembers,
    artifactMembers,
    held: detail.held,
    eligibility,
    key: JSON.stringify([
      packageId,
      detail.status,
      detail.held,
      identities,
      transfers,
      eligibility,
    ]),
  };
}

/** Owns mutation eligibility and detail reconciliation for one open canonical package popup. */
export function createCanonicalPackageActionSession({
  sourceId,
  datasetName,
  identityKey,
  packageId,
  getMembers,
  isCurrent,
  onChange,
  onArtifactDetail,
  onSourceMembers,
  refreshDetail = requestPopupSourceStatusRefresh,
  request = apiRequest,
  notify = { error: noticeError, info: noticeInfo, success: noticeSuccess },
}) {
  let snapshot = null;
  let disposed = false;
  let busy = false;
  let pending = null;
  let queued = null;
  let refreshArtifacts = false;
  let deferredCompletion = null;
  const current = () => !disposed && isCurrent();
  const publish = () => {
    if (current()) onChange?.();
  };
  const jobs = createSessionJobs({ request, current, publish });
  const owner = {
    canonical: true,
    sourceId,
    packageId,
    packageName: datasetName,
    members: () => snapshot?.jobMembers,
    async reconcile({ admissionOnly, terminal }) {
      if (admissionOnly) {
        const admittedDetail = queued ?? pending;
        if (admittedDetail) await admittedDetail;
        if (snapshot) return snapshot.jobMembers;
      }
      if (terminal) refreshArtifacts = true;
      return (await refresh({ force: true })) ? snapshot?.jobMembers : null;
    },
  };
  function invalidate() {
    snapshot = null;
    onArtifactDetail?.(null);
    publish();
  }
  async function refresh({ force = false } = {}) {
    if (!current() || (busy && !force)) return false;
    if (queued) return queued;
    if (pending) {
      if (!force) return pending;
      // A force signal belongs after the already-started read, never to its preimage.
      queued = pending.then(() => {
        queued = null;
        return refresh({ force: true });
      });
      return queued;
    }
    const terminalRefresh = refreshArtifacts;
    refreshArtifacts = false;
    const operation = (async () => {
      try {
        let results = await refreshDetail({
          sourceId,
          datasetName,
          ...(force ? { force: true } : {}),
        });
        if (!current()) return false;
        let result =
          results.length === 1 && results[0].status === "fulfilled" ? results[0].value : null;
        if (result?.reason === "cooldown" && !force && !snapshot) {
          results = await refreshDetail({ sourceId, datasetName, force: true });
          if (!current()) return false;
          result =
            results.length === 1 && results[0].status === "fulfilled" ? results[0].value : null;
        }
        if (result?.reason === "cooldown" && !force) return Boolean(snapshot);
        // During a map reload the coordinator can skip detail entirely. A skipped
        // read revokes command authority but supplies no new candidate evidence.
        if (
          !result?.success &&
          [
            "refresh-in-progress",
            "source-unavailable",
            "superseded",
            "inactive-or-loading",
          ].includes(result?.reason)
        ) {
          snapshot = null;
          if (terminalRefresh) refreshArtifacts = true;
          onSourceMembers?.(getMembers());
          // A skipped preflight must fail immediately. Only retry the read, never the command.
          if (result.completion && deferredCompletion !== result.completion) {
            const completion = result.completion;
            deferredCompletion = completion;
            void completion.then(() => {
              if (!current() || deferredCompletion !== completion) return;
              deferredCompletion = null;
              void refresh({ force: true });
            });
          }
          publish();
          return false;
        }
        snapshot = result?.success
          ? readSnapshot(result.packageDetail, packageId, datasetName, getMembers())
          : null;
        onArtifactDetail?.(snapshot?.artifactMembers ?? null, { refresh: terminalRefresh });
        if (snapshot) jobs.attach(owner);
        publish();
        return Boolean(snapshot);
      } catch {
        invalidate();
        return false;
      }
    })();
    pending = operation;
    try {
      return await operation;
    } finally {
      if (pending === operation) pending = null;
    }
  }
  function projection() {
    if (!current() || !snapshot) return null;
    return {
      canonical: true,
      verified: true,
      liveVerified: true,
      identityKey,
      paused: snapshot.held,
      snapshotKey: snapshot.key,
      availableOperations: Object.keys(snapshot.eligibility).filter(
        (op) => snapshot.eligibility[op]
      ),
      primaryAction: primaryOperations.find((op) => snapshot.eligibility[op]) ?? "send",
      actionEligibility: Object.fromEntries(
        Object.entries(snapshot.eligibility).map(([op, allowed]) => [
          op,
          allowed && !busy && !activeMutations.has(packageId),
        ])
      ),
    };
  }
  async function invoke(operation, expectedKey = snapshot?.key) {
    if (
      !current() ||
      busy ||
      activeMutations.has(packageId) ||
      !Object.hasOwn(commands, operation) ||
      !snapshot?.eligibility[operation] ||
      expectedKey !== snapshot.key
    )
      return false;
    busy = true;
    activeMutations.add(packageId);
    let dispatched = false;

    publish();
    try {
      // A read already in flight must settle before the command's fresh eligibility check.
      if (pending) await pending;
      if (
        !(await refresh({ force: true })) ||
        !current() ||
        snapshot?.key !== expectedKey ||
        !snapshot.eligibility[operation]
      ) {
        if (current())
          notify.info?.("Package changed", "Review the current package before trying again.");
        return false;
      }
      const [, method, route, expectedStatus] = commands[operation];
      const members = snapshot.jobMembers;
      dispatched = true;
      const result = await request(`packages/${encodeURIComponent(datasetName)}/${route}`, {
        method,
        timeoutMs: 15000,
      });
      if (!current()) return false;
      if (
        !result.success ||
        result.status !== expectedStatus ||
        (expectedStatus === 202 && !validId(result.data?.jobId))
      ) {
        notify.error?.(
          "Package action not confirmed",
          getApiResultErrorMessage(result, "Refresh the package before trying again.")
        );
        return false;
      }
      if (expectedStatus === 202) {
        jobs.follow(result, { type: jobTypes[operation], members });
        notify.info?.("Package job accepted", datasetName);
      } else notify.success?.("Package action completed", datasetName);
      return true;
    } catch {
      if (current())
        notify.error?.("Package action not confirmed", "Refresh the package before trying again.");
      return false;
    } finally {
      if (dispatched) {
        snapshot = null;
        onArtifactDetail?.(null);
        publish();
        if (current()) {
          await refresh({ force: true });
        }
      }
      activeMutations.delete(packageId);
      busy = false;
      publish();
    }
  }
  return {
    refresh,
    projection,
    invoke,
    sourcePublished() {
      // Map summaries cannot authorize actions or replace verified candidate detail.
      snapshot = null;
      const members = getMembers();
      onSourceMembers?.(members);
      if (!pending && !queued && !busy) void refresh({ force: true });
    },
    invalidate,
    destroy() {
      disposed = true;
      jobs.stop();
      snapshot = null;
    },
    jobIssue: jobs.issue,
    jobProgress: jobs.message,
  };
}
