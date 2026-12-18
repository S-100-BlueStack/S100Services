import {
  canonicalSchedulerRecord,
  matchesCanonicalMember,
  jobIssueMessage,
  jobMessage,
  matchesOwner,
  matchesSourceSnapshot,
  sameName,
  sameJob,
  schedulerRecord,
  unavailable,
} from "../domain/schedulerJob.js";

const interval = 15_000;
const maxTracked = 8;
// Only mounted consumers share transport. The last release drops every ID and aborts the read.
const channels = new WeakMap();

export function observeScheduler({ request, owner, current, onUpdate }) {
  // A canonical popup owns its own detail reconciliation callback. Never share it
  // with a legacy session or a different popup generation.
  if (owner.canonical)
    return createChannel(request, owner, () => {}).subscribe({ current, onUpdate });
  if (!channels.has(request)) channels.set(request, new Map());
  const pool = channels.get(request);
  const key = JSON.stringify(owner);
  if (!pool.has(key))
    pool.set(
      key,
      createChannel(request, owner, () => pool.delete(key))
    );
  return pool.get(key).subscribe({ current, onUpdate });
}

function createChannel(request, owner, remove) {
  const listeners = new Set();
  const known = new Map();
  // Discovery identity must survive a failed detail read without becoming reconciled authority.
  const unreconciled = new Map();
  const abort = new AbortController();
  const query = new URLSearchParams({
    active: "true",
    ...(owner.packageName
      ? { packageName: owner.packageName }
      : { datasetName: owner.datasetName, productSpecification: "S-102" }),
  });
  const publication = owner.packageName ? "PublishDataset" : "PublishBathymetricSurface";
  let timer;
  let pending;
  let failures = 0;
  let version = 0;
  let accepted = null;
  const admissions = new Map();
  const documentRef = globalThis.document;
  let lastTerminal = "";
  let lastIssue = "";
  let state = { message: "", issue: "", blocked: true };

  function release(listener) {
    if (!listeners.delete(listener) || listeners.size) return;
    clearTimeout(timer);
    remove();
    abort.abort();
    if (owner.canonical) documentRef?.removeEventListener?.("visibilitychange", visible);
  }

  function live() {
    for (const listener of listeners) if (!listener.current()) release(listener);
    return listeners.size > 0;
  }

  function publish(next, reconcile = false) {
    if (!live()) return;
    if (
      !reconcile &&
      !next.terminal &&
      next.message === state.message &&
      next.issue === state.issue &&
      next.blocked === state.blocked
    )
      return;
    state = next;
    let first = true;
    for (const listener of [...listeners]) {
      if (!listeners.has(listener) || !listener.current()) continue;
      listener.onUpdate(state, reconcile, first);
      first = false;
    }
  }

  async function get(path) {
    const response = await request(path, {
      method: "GET",
      signal: abort.signal,
      timeoutMs: interval,
      cache: "no-store",
    });
    if (!response?.success || response.status !== 200) throw new Error(unavailable);
    return response.data;
  }

  function matchesObservation(job) {
    return matchesSourceSnapshot(job, owner) || matchesOwner(job, owner);
  }

  async function read(id) {
    const job = schedulerRecord(await get(`jobs/${encodeURIComponent(id)}`));
    const previous = known.get(id);
    if (
      !matchesObservation(job) ||
      job.jobId !== id ||
      (previous && !sameJob(previous, job)) ||
      (id === accepted && job.jobType !== publication)
    ) {
      throw new Error(unavailable);
    }
    return job;
  }

  function activeAuthorityKey() {
    const targets = [...known.values()].map(({ jobId, status, cancellationRequested }) => [
      jobId,
      status,
      cancellationRequested === true,
    ]);
    // Admission already invalidated authority for this exact queued job. Its first
    // Pending read must not cause another identical action refresh.
    if (accepted && !known.has(accepted)) targets.push([accepted, "Pending", false]);
    return JSON.stringify(targets.sort(([a], [b]) => a.localeCompare(b)));
  }

  async function pollCanonical(epoch) {
    const active = new Map();
    const terminal = [];
    let invalid = false;
    const valid = () => epoch === version && live();
    const isActive = (job) => ["Pending", "Running"].includes(job.status);
    function inspect(row, id) {
      const job = canonicalSchedulerRecord(row);
      const previous = job && (known.get(job.jobId) ?? unreconciled.get(job.jobId)?.job);
      if (
        !job ||
        (id && job.jobId !== id) ||
        job.packageId !== owner.packageId ||
        !sameName(job.packageName, owner.packageName) ||
        (previous && !sameJob(previous, job))
      )
        return null;
      const admission = admissions.get(job.jobId);
      if (
        admission &&
        (job.jobType !== admission.type ||
          (admission.type === "ValidateDataset"
            ? !matchesCanonicalMember(job, admission.members) ||
              job.candidateId == null ||
              job.productSpecification !== "S-101"
            : job.candidateId != null))
      )
        return null;
      return job;
    }
    // Read admitted IDs even if a short job never appears in the active result.
    const inspected = new Set();
    for (const id of admissions.keys()) {
      if (!valid()) return;
      if (known.has(id)) continue;
      inspected.add(id);
      try {
        const job = inspect(await get(`jobs/${encodeURIComponent(id)}`), id);
        if (!job) invalid = true;
        else if (isActive(job)) active.set(id, job);
        else terminal.push(job);
      } catch {
        invalid = true;
      }
    }
    if (!valid()) return;
    try {
      const rows = await get(`jobs?${query}`);
      if (!Array.isArray(rows) || rows.length > 250) throw new Error(unavailable);
      const seen = new Set();
      for (const row of rows) {
        const id = row?.jobId ?? row?.JobId;
        if (seen.has(id)) {
          invalid = true;
          continue;
        }
        seen.add(id);
        const job = inspect(row);
        if (!job || !isActive(job)) {
          invalid = true;
          continue;
        }
        if (inspected.has(id)) {
          const exact = active.get(id) ?? terminal.find((entry) => entry.jobId === id);
          if (exact && !sameJob(exact, job)) invalid = true;
        } else {
          active.set(id, job);
        }
      }
    } catch {
      invalid = true;
    }
    for (const id of new Set([...known.keys(), ...unreconciled.keys()])) {
      if (!valid()) return;
      if (inspected.has(id) || active.has(id)) continue;
      try {
        const job = inspect(await get(`jobs/${encodeURIComponent(id)}`), id);
        if (!job) invalid = true;
        else if (isActive(job)) active.set(id, job);
        else terminal.push(job);
      } catch {
        invalid = true;
      }
    }
    if (!valid()) return;
    const changed = (id, job) => {
      const previous = known.get(id);
      return (
        !previous ||
        previous.status !== job.status ||
        previous.cancellationRequested !== job.cancellationRequested
      );
    };
    const changes = [...active].filter(([id, job]) => changed(id, job));
    const authorityChanged = terminal.length > 0 || changes.length > 0;
    // The command already requests fresh detail after admission. The first
    // Pending read of that exact ID is not independent authority evidence.
    const admissionOnly =
      !invalid &&
      !failures &&
      !terminal.length &&
      changes.length > 0 &&
      [...known.keys()].every((id) => active.has(id)) &&
      changes.every(
        ([id, job]) => !known.has(id) && admissions.has(id) && job.status === "Pending"
      );
    // Retain identities before awaiting detail, but do not advance known status until verified.
    const tracked = new Set([
      ...known.keys(),
      ...unreconciled.keys(),
      ...active.keys(),
      ...admissions.keys(),
    ]);
    for (const job of terminal) tracked.delete(job.jobId);
    if (tracked.size > 250) throw new Error(unavailable);
    for (const [id, job] of active) {
      if (!known.has(id) && !unreconciled.has(id) && unreconciled.size < 250) {
        unreconciled.set(id, {
          job,
          memberVerified: matchesCanonicalMember(job, owner.members() ?? []),
        });
      }
    }
    // All other changes require detail that starts after the observed evidence.
    const members =
      authorityChanged || (active.size > 0 && !owner.members()) || (failures > 0 && !invalid)
        ? await owner.reconcile({ admissionOnly, terminal: terminal.length > 0 })
        : owner.members();
    if (!valid()) return;
    if (!members && (authorityChanged || active.size)) throw new Error(unavailable);
    for (const [id, job] of active) {
      if (!matchesCanonicalMember(job, members ?? [])) {
        active.delete(id);
        known.delete(id);
        unreconciled.delete(id);
        invalid = true;
      }
    }
    // Keep an unread ID for recovery, but never render its stale warning.
    for (const [id, job] of active) {
      known.set(id, job);
      unreconciled.delete(id);
    }
    const verifiedTerminal = [];
    for (const job of terminal) {
      const id = job.jobId;
      // A member discovered during a failed detail read may only finish visibly
      // if its target was verified by a snapshot or admission.
      if (
        known.has(id) ||
        admissions.has(id) ||
        unreconciled.get(id)?.memberVerified ||
        matchesCanonicalMember(job, members ?? [])
      ) {
        verifiedTerminal.push(job);
      } else {
        invalid = true;
      }
      known.delete(id);
      unreconciled.delete(id);
      admissions.delete(id);
    }
    if (verifiedTerminal.length) {
      lastIssue = [
        ...new Set(
          verifiedTerminal.filter((job) => job.status !== "Succeeded").map(jobIssueMessage)
        ),
      ].join(" · ");
    } else if (active.size) {
      lastIssue = "";
    }
    failures = invalid ? failures + 1 : 0;
    const activeIssues = new Set([...active.values()].map(jobIssueMessage).filter(Boolean));
    publish({
      message: invalid
        ? ""
        : [
            ...new Set(
              [...active.values()].map((job) =>
                [job.productSpecification, jobMessage(job)].filter(Boolean).join(" ")
              )
            ),
          ].join(" · "),
      issue: invalid ? unavailable : [lastIssue, ...activeIssues].filter(Boolean).join(" · "),
      blocked: false,
      terminal: verifiedTerminal.map(jobMessage).join(" · "),
    });
  }

  async function poll(epoch) {
    const previousAuthority = activeAuthorityKey();
    const active = new Map();
    const terminal = [];
    let invalid = false;
    // A confirmed admission always follows its exact ID, even when discovery lags.
    if (!accepted) {
      const rows = await get(`jobs?${query}`);
      if (!Array.isArray(rows) || rows.length > 100) throw new Error(unavailable);
      const seen = new Set();
      for (const row of rows) {
        const job = schedulerRecord(row);
        if (!job || !["Pending", "Running"].includes(job.status) || seen.has(job.jobId)) {
          invalid = true;
          continue;
        }
        seen.add(job.jobId);
        // Name-scoped discovery can include jobs for an earlier Package generation.
        // Never ignore a conflicting identity for an already tracked job.
        if (
          sameName(job.packageName, owner.packageName) &&
          job.packageId != null &&
          job.packageId !== owner.packageId &&
          !known.has(job.jobId)
        )
          continue;
        if (
          !matchesObservation(job) ||
          (known.has(job.jobId) && !sameJob(known.get(job.jobId), job))
        ) {
          invalid = true;
          continue;
        }
        active.set(job.jobId, job);
      }
    }
    const ids = accepted ? [accepted] : [...known.keys()].filter((id) => !active.has(id));
    for (const id of ids) {
      if (epoch !== version || !live()) return;
      let job;
      try {
        job = await read(id);
      } catch {
        invalid = true;
        continue;
      }
      if (["Pending", "Running"].includes(job.status)) active.set(id, job);
      else terminal.push(job);
    }
    if (!live() || epoch !== version) return;
    for (const job of terminal) {
      known.delete(job.jobId);
      if (accepted === job.jobId) accepted = null;
    }
    for (const [id, job] of active) {
      if (known.size >= maxTracked && !known.has(id)) invalid = true;
      else known.set(id, job);
    }
    const jobs = [...known.values()];
    const finished = [...new Set(terminal.map(jobMessage))].join(" · ");
    if (finished) {
      lastTerminal = finished;
      lastIssue = [
        ...new Set(terminal.filter(({ status }) => status !== "Succeeded").map(jobIssueMessage)),
      ].join(" · ");
    } else if (active.size) {
      // Show only current exceptional feedback, not history. Member and Package
      // statuses remain authoritative for the underlying operation.
      lastIssue = "";
    }
    // Exact-ID follow can leave other known jobs unread. Only this poll can attest to a delay.
    const activeIssues = new Set([...active.values()].map(jobIssueMessage).filter(Boolean));
    const messages = [...new Set([...terminal, ...jobs].map(jobMessage))];
    const wasUnavailable = failures > 0;
    failures = invalid ? failures + 1 : 0;
    publish(
      {
        message: invalid ? unavailable : messages.join(" · ") || lastTerminal,
        issue: invalid ? unavailable : [lastIssue, ...activeIssues].filter(Boolean).join(" · "),
        blocked: invalid || jobs.some((job) => job.jobType === publication),
        terminal: finished,
      },
      terminal.length > 0 ||
        wasUnavailable !== invalid ||
        activeAuthorityKey() !== previousAuthority
    );
  }

  function run() {
    if (pending || !live()) return pending;
    clearTimeout(timer);
    const epoch = version;
    const started = Date.now();
    if (owner.canonical && documentRef?.hidden) {
      timer = setTimeout(run, interval);
      return;
    }
    pending = (owner.canonical ? pollCanonical(epoch) : poll(epoch))
      .catch(() => {
        if (epoch !== version || !live()) return;
        failures++;
        publish(
          { message: owner.canonical ? "" : unavailable, issue: unavailable, blocked: true },
          !owner.canonical && failures === 1
        );
      })
      .finally(() => {
        pending = null;
        if (!live()) return;
        if (epoch !== version) return run();
        nextRead = started + interval * 2 ** Math.min(failures, 2);
        if (owner.packageName) timer = setTimeout(run, interval * 2 ** Math.min(failures, 2));
      });
    return pending;
  }

  // Standalone popups already own a 15-second action clock. Share its ticks.
  let nextRead = 0;
  function visible() {
    if (!documentRef?.hidden) void run();
  }

  function subscribe(listener) {
    listeners.add(listener);
    if (owner.canonical && listeners.size === 1)
      documentRef?.addEventListener?.("visibilitychange", visible);
    const ready = listeners.size === 1 ? run() : pending;
    return {
      ready,
      get state() {
        return state;
      },
      tick() {
        if (Date.now() >= nextRead) return run();
      },
      follow(id, admission) {
        if (!listeners.has(listener) || !listener.current()) return;
        version++;
        failures = 0;
        if (owner.canonical) {
          admissions.set(id, admission);
          lastIssue = "";
          publish({ message: "", issue: "", blocked: false });
          return run();
        }
        lastTerminal = id ? "" : unavailable;
        lastIssue = lastTerminal;
        if (id) accepted = id;
        // The admission changes server eligibility for every mounted consumer,
        // not just the session that sent the command. Each re-reads its own authority.
        publish(
          { message: id ? "Publication queued" : unavailable, issue: lastIssue, blocked: true },
          true
        );
        return run();
      },
      destroy: () => release(listener),
    };
  }
  return { subscribe };
}
