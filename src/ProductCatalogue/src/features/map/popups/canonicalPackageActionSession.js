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
const guid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const activeMutations = new Set();
const primaryOperations = ["accept", "export", "validate", "catalogueDataset", "send"];

function readSnapshot(detail, packageId, datasetName, members) {
  if (
    !guid.test(packageId) ||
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
  for (const member of members) {
    const matches = detail.products.filter(
      (p) => p.productId === member.productId && p.datasetName === member.datasetName
    );
    if (
      !guid.test(member.productId) ||
      matches.length !== 1 ||
      !Object.hasOwn(matches[0], "currentCandidate")
    )
      return null;
    const candidate = matches[0].currentCandidate;
    if (candidate != null) {
      if (
        !guid.test(candidate.candidateId) ||
        candidate.packageId !== packageId ||
        candidate.productId !== member.productId ||
        !Array.isArray(candidate.deliveries)
      )
        return null;
      const active = candidate.deliveries.filter((d) => d.state !== "Absent");
      if (
        active.length > 1 ||
        active.some(
          (d) =>
            !guid.test(d.deliveryId) ||
            d.candidateId !== candidate.candidateId ||
            !["Reserved", "Uncertain", "Delivered"].includes(d.state) ||
            ![null, "Accepted", "Rejected"].includes(d.decision)
        )
      )
        return null;
      transfers.push(...active);
    }
    identities.push([member.productId, candidate?.candidateId ?? null, candidate?.status ?? null]);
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

/** Owns mutation eligibility for one open canonical package popup, not job observation. */
export function createCanonicalPackageActionSession({
  sourceId,
  datasetName,
  identityKey,
  packageId,
  getMembers,
  isCurrent,
  onChange,
  refreshDetail = requestPopupSourceStatusRefresh,
  request = apiRequest,
  notify = { error: noticeError, info: noticeInfo, success: noticeSuccess },
}) {
  let snapshot = null;
  let disposed = false;
  let busy = false;
  let pending = null;
  const current = () => !disposed && isCurrent();
  const publish = () => {
    if (current()) onChange?.();
  };
  function invalidate() {
    snapshot = null;
    publish();
  }
  async function refresh({ force = false } = {}) {
    if (!current() || (busy && !force)) return false;
    if (pending) return pending;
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
        snapshot = result?.success
          ? readSnapshot(result.packageDetail, packageId, datasetName, getMembers())
          : null;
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
      dispatched = true;
      const result = await request(`packages/${encodeURIComponent(datasetName)}/${route}`, {
        method,
        timeoutMs: 15000,
      });
      if (!current()) return false;
      if (
        !result.success ||
        result.status !== expectedStatus ||
        (expectedStatus === 202 && !guid.test(result.data?.jobId))
      ) {
        notify.error?.(
          "Package action not confirmed",
          getApiResultErrorMessage(result, "Refresh the package before trying again.")
        );
        return false;
      }
      if (expectedStatus === 202) notify.info?.("Package job accepted", datasetName);
      else notify.success?.("Package action completed", datasetName);
      return true;
    } catch {
      if (current())
        notify.error?.("Package action not confirmed", "Refresh the package before trying again.");
      return false;
    } finally {
      if (dispatched) {
        snapshot = null;
        if (current()) await refresh({ force: true });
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
    invalidate,
    destroy() {
      disposed = true;
      snapshot = null;
    },
    jobIssue: () => null,
  };
}
