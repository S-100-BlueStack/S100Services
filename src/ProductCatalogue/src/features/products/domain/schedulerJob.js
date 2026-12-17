const types = new Map([
  ["ExportDataset", ["ExportCandidate", "Export"]],
  ["ValidateDataset", ["ValidateDataset", "Validation"]],
  ["PublishDataset", ["SendToIcEnc", "Publication"]],
  ["CatalogueDataset", ["CatalogueDataset", "Catalogue update"]],
  ["ExportBathymetricSurface", ["ExportCandidate", "Export"]],
  ["PublishBathymetricSurface", ["SendToIcEnc", "Publication"]],
]);
const states = new Map([
  ["Pending", "queued"],
  ["Running", "in progress"],
  ["Succeeded", "job completed"],
  ["Failed", "job failed"],
  ["Cancelled", "cancelled"],
  ["Superseded", "no longer current"],
]);

export const unavailable = "Job status unavailable";

export function validId(id) {
  return (
    typeof id === "string" &&
    /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(id) &&
    /[1-9a-f]/i.test(id)
  );
}

export function sameName(a, b) {
  return (
    typeof a === "string" &&
    typeof b === "string" &&
    a.trim() !== "" &&
    a.toUpperCase() === b.toUpperCase()
  );
}

export function field(value, key) {
  return value?.[key] ?? value?.[key[0].toUpperCase() + key.slice(1)] ?? null;
}

export function jobMessage(job) {
  const type = types.get(job?.jobType);
  const suffix = states.get(job?.status);
  return type && suffix ? `${type[1]} ${suffix}` : unavailable;
}

const observations = new Set(["Busy", "RecentlyObserved", "NotRecentlyObserved"]);

const failureDetails = new Map([
  ["ExecutionNotImplemented", "not supported by worker"],
  ["LeaseExpired", "worker lease expired"],
  ["ResultRejected", "result rejected by API"],
]);

// Only public observations and known failure codes may add detail. Never expose raw diagnostics.
export function jobIssueMessage(job) {
  const operation = types.get(job.jobType)?.[1];
  const status = job.status === "Failed" ? "failed" : states.get(job.status);
  if (!operation || !status) return unavailable;
  const member = job.packageId && job.productSpecification ? `${job.productSpecification} ` : "";
  if (job.status === "Pending") {
    if (job.longPending !== true) return "";
    const detail =
      job.capabilityObservation === "NotRecentlyObserved" ? ": no recent claim observed" : "";
    return `${member}${operation} waiting 5+ min${detail}`;
  }
  if (job.status === "Running") {
    return job.leaseExpired === true ? `${member}${operation}: execution lease expired` : "";
  }
  const reason = job.status === "Failed" ? failureDetails.get(job.lastFailure) : null;
  return `${member}${operation} ${status}${reason ? `: ${reason}` : ""}`;
}

function validTarget(job) {
  const { jobType, datasetName, productSpecification, revisionId, packageId, packageName } = job;
  const named = (value) => typeof value === "string" && value.trim() === value && value !== "";
  if (revisionId != null && !validId(revisionId)) return false;
  if (
    jobType.endsWith("BathymetricSurface") ||
    (jobType === "CatalogueDataset" && packageId == null)
  ) {
    return (
      named(datasetName) &&
      productSpecification === "S-102" &&
      packageId == null &&
      packageName == null &&
      (jobType === "ExportBathymetricSurface"
        ? revisionId == null || revisionId === job.jobId
        : validId(revisionId))
    );
  }
  if (!named(packageName)) return false;
  if (datasetName == null) {
    // Export admission creates the snapshot job before a Package exists. Its job ID
    // is not proof of Package ownership; keep the API's nullable PackageId intact.
    if (productSpecification != null || revisionId != null) return false;
    if (jobType === "ExportDataset") return packageId == null || validId(packageId);
    // Publication and catalogue application require an exact existing Package.
    return ["PublishDataset", "CatalogueDataset"].includes(jobType) && validId(packageId);
  }
  if (!validId(packageId)) return false;
  return (
    ["ExportDataset", "ValidateDataset"].includes(jobType) &&
    named(datasetName) &&
    ["S-101", "S-57"].includes(productSpecification) &&
    validId(revisionId) &&
    (productSpecification !== "S-101" || sameName(datasetName, packageName))
  );
}

function ambiguous(value) {
  return Object.keys(value ?? {}).some((key) => {
    const pascal = key[0]?.toUpperCase() + key.slice(1);
    return key !== pascal && Object.hasOwn(value, pascal) && value[key] !== value[pascal];
  });
}

function validCanonicalTarget(job) {
  const { jobType, datasetName, productSpecification, candidateId, packageId, packageName } = job;
  const named = (value) => typeof value === "string" && value.trim() === value && value !== "";
  if (!validId(packageId) || !named(packageName) || !named(datasetName)) return false;
  if (candidateId == null) {
    return (
      productSpecification == null &&
      sameName(datasetName, packageName) &&
      ["ExportDataset", "PublishDataset", "CatalogueDataset"].includes(jobType)
    );
  }
  return (
    validId(candidateId) &&
    ["ExportDataset", "ValidateDataset"].includes(jobType) &&
    ["S-101", "S-57"].includes(productSpecification) &&
    (productSpecification !== "S-101" || sameName(datasetName, packageName)) &&
    (jobType !== "ValidateDataset" || productSpecification === "S-101")
  );
}

// Whitelist public status fields for both the wire DTO and its persisted representation.
function readSchedulerRecord(value, canonical) {
  if (ambiguous(value)) return null;
  const read = (key) => field(value, key);
  const jobType = read("jobType");
  const status = read("state");
  const operationType = types.get(jobType)?.[0];
  if (
    !operationType ||
    !states.has(status) ||
    (canonical && (status === "Superseded" || read("revisionId") != null)) ||
    (read("operationType") != null && read("operationType") !== operationType) ||
    (read("status") != null && read("status") !== status)
  )
    return null;
  const job = { jobType, operationType, status, state: status };
  for (const key of [
    "jobId",
    "operationId",
    "datasetName",
    "productSpecification",
    "packageName",
    "packageId",
    canonical ? "candidateId" : "revisionId",
    "createdAtUtc",
    "availableAtUtc",
    "finishedAtUtc",
    "attempt",
    "maxAttempts",
    "cancellationRequested",
    "lastFailure",
    "correlationId",
  ]) {
    job[key] = read(key);
    if (job[key] != null && !["string", "boolean", "number"].includes(typeof job[key])) return null;
  }
  if (
    !validId(job.jobId) ||
    !validId(job.operationId) ||
    !(canonical ? validCanonicalTarget(job) : validTarget(job))
  )
    return null;
  for (const key of ["longPending", "leaseExpired"]) {
    const flag = read(key);
    job[key] = typeof flag === "boolean" ? flag : null;
  }
  const observation = read("capabilityObservation");
  job.capabilityObservation = !canonical && observations.has(observation) ? observation : null;
  return { ...job, createdAt: job.createdAtUtc, code: job.lastFailure, label: jobMessage(job) };
}

export function schedulerRecord(value) {
  return readSchedulerRecord(value, false);
}

// Persistent Packages do not use revisionId or the legacy unbound snapshot identity.
export function canonicalSchedulerRecord(value) {
  return readSchedulerRecord(value, true);
}

export function matchesCanonicalMember(job, members) {
  return (
    job.candidateId == null ||
    members.some(
      (member) =>
        member.candidateId === job.candidateId &&
        member.productSpecification === job.productSpecification &&
        sameName(member.datasetName, job.datasetName)
    )
  );
}

export function sameJob(previous, next) {
  // ScheduledBathymetricWorkflow binds the export revision to the job ID at receipt.
  const bindsExport =
    previous.jobType === "ExportBathymetricSurface" &&
    previous.revisionId == null &&
    next?.revisionId === previous.jobId;
  return (
    (bindsExport || previous.revisionId === next?.revisionId) &&
    previous.candidateId === next?.candidateId &&
    [
      "jobId",
      "operationId",
      "jobType",
      "packageId",
      "packageName",
      "datasetName",
      "productSpecification",
    ].every((key) => previous[key] === next?.[key])
  );
}

export function matchesOwner(job, owner) {
  if (!job) return false;
  if (owner.packageId) {
    if (job.packageId !== owner.packageId || !sameName(job.packageName, owner.packageName))
      return false;
    if (!job.datasetName) return true;
    const key = job.productSpecification === "S-101" ? "s101" : "s57";
    return (
      sameName(job.datasetName, owner.members[key]) &&
      (!owner.revisions?.[key] || owner.revisions[key] === job.revisionId)
    );
  }
  return (
    !job.packageId &&
    job.productSpecification === "S-102" &&
    sameName(job.datasetName, owner.datasetName) &&
    (!owner.exportId ||
      owner.exportId === job.revisionId ||
      (job.jobType === "ExportBathymetricSurface" && owner.exportId === job.jobId))
  );
}

// A source snapshot is observable before receipt creates a Package. It grants no Package ownership.
export function matchesSourceSnapshot(job, owner) {
  return (
    job?.jobType === "ExportDataset" &&
    sameName(job.packageName, owner.packageName) &&
    job.packageId == null &&
    job.datasetName == null &&
    job.productSpecification == null &&
    job.revisionId == null
  );
}

export function publicationId(result, owner) {
  const read = (key) => field(result?.data, key);
  if (
    ambiguous(result?.data) ||
    !result?.success ||
    result.status !== 202 ||
    !validId(read("jobId"))
  )
    return null;
  const type = owner.packageId ? "PublishDataset" : "PublishBathymetricSurface";
  if (read("jobType") != null && read("jobType") !== type) return null;
  const matches = owner.packageId
    ? read("packageId") === owner.packageId &&
      sameName(read("packageName"), owner.packageName) &&
      read("datasetName") == null &&
      read("productSpecification") == null
    : sameName(read("datasetName"), owner.datasetName) &&
      read("productSpecification") === "S-102" &&
      read("packageId") == null &&
      read("packageName") == null;
  if (read("revisionId") != null && read("revisionId") !== owner.exportId) return null;
  return matches ? read("jobId") : null;
}
