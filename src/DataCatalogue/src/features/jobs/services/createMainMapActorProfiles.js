import { isDirectoryActor } from "../../../shared/api/actorProfile.js";
import { isNonemptyGuid } from "../../../shared/api/jobStatusEvidence.js";

const CONCURRENCY = 4;
const CACHE_LIMIT = 256;
const PENDING_READ_LIMIT = 16;
const PROFILE_TTL = 30 * 60_000;
const FAILURE_TTL = 2 * 60_000;

function eventReference(packageId, eventId, actor) {
  return {
    packageId,
    eventId,
    actor,
    account: actor.toUpperCase(),
    key: JSON.stringify([packageId, eventId.toLowerCase(), actor.toUpperCase()]),
  };
}

function cacheValue(cache, key, value) {
  cache.delete(key);
  if (cache.size >= CACHE_LIMIT) cache.delete(cache.keys().next().value);
  cache.set(key, value);
}

// The reader is the existing validated Package History profile adapter. Keep
// its evidence and transport in one Main Map lifetime, shared by all consumers.
export function createMainMapActorProfiles(readProfile, { now = Date.now } = {}) {
  const profiles = new Map();
  const failures = new Map();
  const requests = new Map();
  const subscribers = new Set();
  const displayed = new WeakMap();
  const attempted = new WeakMap();
  let compilers = [];
  let scheduled = false;
  let alive = true;

  function getCachedProfile(actor) {
    if (!isDirectoryActor(actor)) return undefined;
    const account = actor.toUpperCase();
    const cached = profiles.get(account);
    if (cached?.expires > now()) return cached;
    profiles.delete(account);
    return undefined;
  }

  function failedRecently(key) {
    if (failures.get(key) > now()) return true;
    failures.delete(key);
    return false;
  }

  function schedule() {
    if (!alive || scheduled) return;
    scheduled = true;
    queueMicrotask(() => {
      scheduled = false;
      if (alive) drain();
    });
  }

  function read(packageId, eventId, { actor, signal, retry = false } = {}) {
    if (
      !alive ||
      signal?.aborted ||
      !packageId ||
      !eventId ||
      typeof eventId !== "string" ||
      !isDirectoryActor(actor)
    ) {
      return Promise.resolve(null);
    }
    const profile = getCachedProfile(actor)?.profile;
    if (profile) return Promise.resolve(profile);

    const reference = eventReference(packageId, eventId, actor);
    if (subscribers.size >= PENDING_READ_LIMIT) return Promise.resolve(null);
    return new Promise((resolve) => {
      const subscriber = {
        reference,
        retry,
        finish(profile) {
          subscribers.delete(subscriber);
          signal?.removeEventListener("abort", cancel);
          resolve(profile);
        },
      };
      function cancel() {
        subscriber.finish(null);
        schedule();
      }
      subscribers.add(subscriber);
      signal?.addEventListener("abort", cancel, { once: true });
      schedule();
    });
  }

  function stillNeeded(reference) {
    // An on-demand view can join a running lookup for the same account. For
    // automatic work alone, the originating event must still be represented.
    return (
      [...subscribers].some(({ reference: other }) => other.account === reference.account) ||
      compilers.some((row) => row.reference?.key === reference.key && row.isVisible())
    );
  }

  async function load(reference, controller) {
    const { packageId, eventId, actor, account, key } = reference;
    let profile = null;
    let aborted = false;
    try {
      profile = await readProfile(packageId, eventId, { actor, signal: controller.signal });
    } catch (error) {
      aborted = error?.name === "AbortError";
    }

    requests.delete(account);
    if (alive && !controller.signal.aborted && stillNeeded(reference)) {
      if (profile) {
        cacheValue(profiles, account, { profile, expires: now() + PROFILE_TTL });
      } else {
        const expires = now() + FAILURE_TTL;
        if (!aborted) cacheValue(failures, key, expires);
        for (const row of compilers) {
          if (row.reference?.key === key) attempted.set(row, aborted ? Infinity : expires);
        }
      }
      for (const subscriber of subscribers) {
        if (
          subscriber.reference.key === key ||
          (profile && subscriber.reference.account === account)
        ) {
          subscriber.finish(profile ?? null);
        }
      }
    }
    schedule();
  }

  function start(reference) {
    if (requests.size >= CONCURRENCY || requests.has(reference.account)) return;
    const controller = new AbortController();
    requests.set(reference.account, { reference, controller });
    void load(reference, controller);
  }

  function drain() {
    for (const { reference, controller } of requests.values()) {
      // Keep the slot reserved until the transport settles, even after abort.
      if (!stillNeeded(reference)) controller.abort();
    }

    for (const subscriber of subscribers) {
      const { reference, retry } = subscriber;
      const profile = getCachedProfile(reference.actor)?.profile;
      if (profile || (!retry && failedRecently(reference.key))) subscriber.finish(profile ?? null);
      else start(reference);
    }

    for (const row of compilers) {
      if (!row.isVisible()) continue;
      const cached = getCachedProfile(row.actor);
      const previous = displayed.get(row);
      if (cached) {
        if (previous !== cached) {
          displayed.set(row, cached);
          row.showProfile(cached.profile);
        }
        continue;
      }
      // A profile may have been evicted while this row still legitimately displays it.
      if (previous?.expires > now()) continue;
      if (previous) {
        displayed.delete(row);
        row.showProfile(null);
      }
      if (row.reference && !(attempted.get(row) > now()) && !failedRecently(row.reference.key)) {
        // Scan rendered rows for the next eligible reference. Off-page and
        // retired contexts never accumulate in a background request queue.
        start(row.reference);
      }
    }
  }

  return {
    getProfile: (actor) => getCachedProfile(actor)?.profile,
    read,
    setVisibleCompilers(rows) {
      compilers = rows.filter((row) => isDirectoryActor(row.actor));
      for (const row of compilers) {
        row.reference =
          row.packageId && isNonemptyGuid(row.eventId)
            ? eventReference(row.packageId, row.eventId, row.actor)
            : null;
      }
      schedule();
    },
    destroy() {
      alive = false;
      compilers = [];
      for (const subscriber of subscribers) subscriber.finish(null);
      for (const { controller } of requests.values()) controller.abort();
      profiles.clear();
      failures.clear();
    },
  };
}
