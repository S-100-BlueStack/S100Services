import { workspaceSelectionKey } from "./pipelineVisibility.js";

const POLL_DELAY = 30_000;
const PROFILE_CACHE_LIMIT = 32;
const PROFILE_TTL = 5 * 60_000;
const PROFILE_RETRY_DELAY = 90_000;

function errorMessage(error, action) {
  switch (error?.status) {
    case 400:
      return `The Workspace lock ${action} was invalid.`;
    case 401:
      return "Sign in to use Workspace locks.";
    case 403:
      return "You do not have access to this Workspace lock.";
    case 404:
      return "This Workspace is no longer available.";
    default:
      return "";
  }
}

function mutationNotice(error) {
  if (error?.status === 409) {
    return "Ownership changed. Review the current owner before trying again.";
  }
  return (
    errorMessage(error, "change") ||
    "The change could not be confirmed. The current owner does not prove whether the change completed."
  );
}

export function createWorkspaceLockController({
  service,
  schedule = setTimeout,
  unschedule = clearTimeout,
  now = Date.now,
}) {
  const listeners = new Set();
  const writes = new Set();
  const profiles = new Map();
  let selected = null;
  let active = null;
  let enabled = true;

  function state(session) {
    return {
      lock: session.lock,
      profile: session.profile,
      confirmation: session.confirmation,
      busy: writes.has(session.key),
      checking: !session.lock && !session.readError,
      readError: session.readError,
      notice: session.notice,
    };
  }

  function publish(session, snapshot) {
    for (const listener of listeners) listener(session.key, snapshot);
  }

  function stopTimer(session) {
    if (session.timer !== null) unschedule(session.timer);
    session.timer = null;
  }

  function stopRead(session) {
    const read = session.read;
    session.read = null;
    read?.abort();
  }

  function stopProfile(session) {
    const request = session.profileRequest;
    session.profileRequest = null;
    request?.abort();
    session.profile = null;
  }

  function syncSelection() {
    const scope = enabled ? selected : null;
    const key = scope ? workspaceSelectionKey(scope) : null;
    if (active?.key === key) return;
    if (active) {
      const previous = active;
      active = null;
      stopTimer(previous);
      stopRead(previous);
      stopProfile(previous);
      publish(previous, null);
    }
    if (!scope) return;
    active = {
      key,
      scope,
      timer: null,
      read: null,
      profileRequest: null,
      profile: null,
      lock: null,
      confirmation: null,
      readError: "",
      notice: "",
    };
    if (writes.has(key)) publish(active, state(active));
    else void readLock(active);
  }

  function scheduleRead(session) {
    if (session !== active || writes.has(session.key)) return;
    session.timer = schedule(() => {
      session.timer = null;
      void readLock(session);
    }, POLL_DELAY);
  }

  async function loadProfile(session, owner) {
    if (!owner || session.profileRequest) return;
    const key = JSON.stringify([session.key, owner]);
    const cached = profiles.get(key);
    if (cached?.expires > now()) {
      if (session.profile !== cached.profile) {
        session.profile = cached.profile;
        publish(session, state(session));
      }
      return;
    }

    const request = new AbortController();
    session.profileRequest = request;
    let profile = null;
    try {
      profile = await service.profile(session.scope, owner, { signal: request.signal });
    } catch {
      // The lock is already authoritative. Retain the B-number while AD is unavailable.
    }
    if (session !== active || session.profileRequest !== request || session.lock?.owner !== owner) {
      return;
    }
    session.profileRequest = null;
    profiles.delete(key);
    profiles.set(key, { profile, expires: now() + (profile ? PROFILE_TTL : PROFILE_RETRY_DELAY) });
    if (profiles.size > PROFILE_CACHE_LIMIT) profiles.delete(profiles.keys().next().value);
    session.profile = profile;
    publish(session, state(session));
  }

  async function readLock(session) {
    if (session !== active || session.read || writes.has(session.key)) return;
    stopTimer(session);
    const request = new AbortController();
    session.read = request;
    session.readError = "";
    publish(session, state(session));
    try {
      const lock = await service.read(session.scope, { signal: request.signal });
      if (session !== active || session.read !== request) return;
      if (
        lock.owner !== session.lock?.owner ||
        lock.isOwnedByCurrentUser !== session.lock?.isOwnedByCurrentUser
      ) {
        stopProfile(session);
        session.confirmation = null;
      }
      session.lock = lock;
      publish(session, state(session));
      void loadProfile(session, lock.owner);
    } catch (error) {
      if (session !== active || session.read !== request) return;
      stopProfile(session);
      session.lock = null;
      session.confirmation = null;
      session.readError =
        errorMessage(error, "read") || "Workspace ownership could not be verified.";
      publish(session, state(session));
    } finally {
      if (session.read === request) {
        session.read = null;
        scheduleRead(session);
      }
    }
  }

  async function changeLock(session, lock) {
    stopTimer(session);
    stopRead(session);
    stopProfile(session);
    // Keep the write registered across popup closes and map resets. Aborting
    // a client request would not establish whether the backend applied it.
    writes.add(session.key);
    session.lock = null;
    session.confirmation = null;
    session.notice = "";
    publish(session, state(session));
    let notice = "";
    try {
      if (lock.isOwnedByCurrentUser) await service.release(session.scope);
      else await service.claim(session.scope, lock.owner);
    } catch (error) {
      notice = mutationNotice(error);
    } finally {
      writes.delete(session.key);
      if (active?.key === session.key) {
        active.notice = notice;
        void readLock(active);
      }
    }
  }

  return {
    setSelection(scope) {
      selected = scope;
      syncSelection();
    },
    setEnabled(value) {
      enabled = value;
      syncSelection();
    },
    getState(key) {
      return active?.key === key ? state(active) : null;
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    act(key) {
      const session = active;
      if (session?.key !== key || !session.lock || session.confirmation || writes.has(key)) return;
      const lock = session.lock;
      if (lock.owner !== null && !lock.isOwnedByCurrentUser) {
        session.confirmation = { owner: lock.owner };
        publish(session, state(session));
      } else {
        void changeLock(session, lock);
      }
    },
    confirm(key, confirmation) {
      const session = active;
      if (
        session?.key !== key ||
        !confirmation ||
        session.confirmation !== confirmation ||
        session.lock?.owner !== confirmation.owner ||
        session.lock?.isOwnedByCurrentUser ||
        writes.has(key)
      ) {
        return;
      }
      void changeLock(session, session.lock);
    },
    cancel(key, confirmation) {
      if (active?.key !== key || !confirmation || active.confirmation !== confirmation) return;
      active.confirmation = null;
      publish(active, state(active));
    },
    retry(key) {
      if (active?.key === key && active.readError) void readLock(active);
    },
    refresh() {
      if (active) void readLock(active);
    },
  };
}
