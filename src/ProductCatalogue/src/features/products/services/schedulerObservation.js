import {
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
  let lastTerminal = "";
  let lastIssue = "";
  let state = { message: "", issue: "", blocked: true };

  function release(listener) {
    if (!listeners.delete(listener) || listeners.size) return;
    clearTimeout(timer);
    remove();
    abort.abort();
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
    pending = poll(epoch)
      .catch(() => {
        if (epoch !== version || !live()) return;
        failures++;
        publish({ message: unavailable, issue: unavailable, blocked: true }, failures === 1);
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
  function subscribe(listener) {
    listeners.add(listener);
    const ready = listeners.size === 1 ? run() : pending;
    return {
      ready,
      get state() {
        return state;
      },
      tick() {
        if (Date.now() >= nextRead) return run();
      },
      follow(id) {
        if (!listeners.has(listener) || !listener.current()) return;
        version++;
        failures = 0;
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
